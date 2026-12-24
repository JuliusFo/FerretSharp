using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// An export being written in the background (A13, WP-54) – or the values of a column read for the clipboard (WP-57): what
/// it is, the rows so far, and how to cancel it.
/// </summary>
public sealed class BackgroundRead
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private readonly Action _cancelled;
    private bool _ended;
    private DateTimeOffset? _cancelledAt;

    internal BackgroundRead(string label, long? total, string title, Guid? workspaceId, Action? resetSession, TimeProvider time, Action cancelled, string? path = null)
    {
        Path = path;
        ResetSession = resetSession;
        Label = label;
        Total = total;
        Title = title;
        WorkspaceId = workspaceId;
        _time = time;
        _cancelled = cancelled;
    }

    /// <summary>
    /// The workspace whose session reads the rows (all rows of a query); null if nothing is read (the rows loaded). The read
    /// holds the session until it ends: commit and writes of the workspace say so instead of waiting (review 3.44.0, A2).
    /// </summary>
    public Guid? WorkspaceId { get; }

    /// <summary>
    /// Gives up the session the rows are read on if that is not the workspace's (a time travel or watched tab, review WP-101,
    /// 4): a cancel it does not answer is ended by this, without a question – the session holds nothing. Null: the workspace's
    /// session reads (<see cref="WorkspaceId"/>).
    /// </summary>
    public Action? ResetSession { get; }

    /// <summary>The file being written; null for a read into the clipboard.</summary>
    public string? Path { get; }

    /// <summary>What the status bar shows: the file's name (without folder), or the column whose values are copied.</summary>
    public string Label { get; }

    /// <summary>The status bar's tooltip.</summary>
    public string Title { get; }

    /// <summary>Rows expected, if known beforehand (the selected rows, a counted filter).</summary>
    public long? Total { get; }

    public long Rows { get; internal set; }

    public CancellationToken Token => _cts.Token;

    private readonly TaskCompletionSource _hasEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Ends with the read.</summary>
    internal Task Ended => _hasEnded.Task;

    /// <summary>When the read was cancelled (by the user or a limit); null while it runs uncancelled.</summary>
    public DateTimeOffset? CancelledAt
    {
        get
        {
            lock (_lock)
            {
                return _cancelledAt;
            }
        }
    }

    /// <summary>
    /// Cancels the export – from the status bar (the UI thread) or a limit (a timer's thread). The token's registrations run
    /// here: the session hands the cancel to ODP.NET on a pool thread itself (review 3.40.0, A3). A cancel that arrives after
    /// the export ended (the status bar had not drawn again yet) does nothing.
    /// </summary>
    public void Cancel()
    {
        lock (_lock)
        {
            if (_ended || _cancelledAt is not null)
            {
                return;
            }

            _cancelledAt = _time.GetUtcNow();
            _cts.Cancel();
        }

        _cancelled();
    }

    internal void End()
    {
        lock (_lock)
        {
            _ended = true;
            _cts.Dispose();
        }

        _hasEnded.TrySetResult();
    }
}

/// <summary>
/// The exports running (A13, WP-54): the status bar shows each with its rows and a cancel button, whichever tab or connection
/// is shown – an export goes on when the user moves elsewhere. Used from the UI thread only.
/// </summary>
/// <param name="time">When a cancel counts as unanswered (<see cref="StuckIn"/>); the system's clock if null.</param>
public sealed class BackgroundReads(TimeProvider? time = null)
{
    private readonly List<BackgroundRead> _running = [];
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The clock of <see cref="StuckIn"/>, for a timer that waits for it (the status bar).</summary>
    internal TimeProvider Time => _time;

    /// <summary>An export started, made progress, was cancelled (also from a timer's thread) or ended.</summary>
    public event Action? Changed;

    /// <summary>
    /// How long until a cancelled read of a workspace's session counts as hanging (zero or less: it does); null if it is not
    /// cancelled or reads no session. Over a silent VPN the cancel never arrives and the session's gate lets the read go only
    /// when the session closes (WP-101): the status bar then offers to disconnect the workspace's session.
    /// </summary>
    public TimeSpan? StuckIn(BackgroundRead read) =>
        (read.WorkspaceId is not null || read.ResetSession is not null) && read.CancelledAt is { } at
            ? at + SessionWaits.CancelGrace - _time.GetUtcNow()
            : null;

    public IReadOnlyList<BackgroundRead> Running => _running;

    private readonly List<BackgroundRead> _writes = [];

    /// <summary>
    /// Writes that run on without a dialog (a redo) and can be cancelled in the status bar like an export. No reads: what refuses a
    /// write, asks before quitting or keeps a connection in its window knows the write itself.
    /// </summary>
    public IReadOnlyList<BackgroundRead> Writes => _writes;

    /// <summary>Shows a write in the status bar until it is disposed.</summary>
    public (CancellationToken Token, IDisposable Shown) StartWrite(string label)
    {
        var write = new BackgroundRead(label, null, label, null, null, _time, () => Changed?.Invoke());
        _writes.Add(write);
        Changed?.Invoke();
        return (write.Token, new Ending(() =>
        {
            _writes.Remove(write);
            write.End();
            Changed?.Invoke();
        }));
    }

    private sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>
    /// A running export that reads through the workspace's session: a write there would wait for it; null if none. One of a time
    /// travel or watched tab reads on a session of its own and is not in the way (deep review 3.83.0 copy-export-restore, A25).
    /// </summary>
    public BackgroundRead? ReadingIn(Guid workspaceId) => _running.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.ResetSession is null);

    /// <summary>A running export of a tab of the workspace, whichever session it reads on: it ends with the connection, or if the workspace goes; null if none.</summary>
    public BackgroundRead? ReadingFor(Guid workspaceId) => _running.FirstOrDefault(e => e.WorkspaceId == workspaceId);

    /// <summary>An export writes this file already.</summary>
    public bool IsWriting(string path) => _running.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <param name="path">The file being written; null for a read into the clipboard.</param>
    /// <param name="label">The file's name (without folder), or what else is read.</param>
    /// <param name="title">The tooltip; null for an export to the file <paramref name="label"/>.</param>
    /// <param name="workspaceId">The workspace whose session reads the rows; null if none is read.</param>
    /// <param name="resetSession">Gives up the session that reads if it is not the workspace's (<see cref="BackgroundRead.ResetSession"/>).</param>
    public BackgroundRead Start(string label, long? total, string? title = null, Guid? workspaceId = null, Action? resetSession = null, string? path = null)
    {
        var export = new BackgroundRead(label, total, title ?? TextFormat.Format(ShellText.Status_ExportTitle, label), workspaceId, resetSession, _time,
            () => Changed?.Invoke(), path);
        _running.Add(export);
        Changed?.Invoke();
        return export;
    }

    public void Report(BackgroundRead export, long rows)
    {
        if (_running.Contains(export) && rows != export.Rows)
        {
            export.Rows = rows;
            Changed?.Invoke();
        }
    }

    public void End(BackgroundRead export)
    {
        if (_running.Remove(export))
        {
            export.End();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Cancels these exports – the ones the user was asked about, no other started since – and waits until they ended – each removes its temporary file –, at most <paramref name="max"/>: a
    /// read over a silent VPN may not return on a cancel (quitting, review 3.44.0, A5).
    /// </summary>
    public static async Task CancelAsync(IReadOnlyList<BackgroundRead> exports, TimeSpan max)
    {
        ArgumentNullException.ThrowIfNull(exports);
        foreach (var export in exports)
        {
            export.Cancel();
        }

        try
        {
            await Task.WhenAll(exports.Select(e => e.Ended)).WaitAsync(max);
        }
        catch (TimeoutException)
        {
            // what still runs ends with the app
        }
    }
}
