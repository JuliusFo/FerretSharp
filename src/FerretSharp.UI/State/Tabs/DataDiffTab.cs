using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components;
using FerretSharp.UI.Resources;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.State;

/// <summary>What the data diff (WP-44) found for one table: its rows, an error to show, or that it is being read.</summary>
/// <param name="Diff">The differing rows; null while reading or after an error.</param>
/// <param name="Error">Why the table could not be compared (explained where the user can act, <see cref="DataDiffErrors"/>).</param>
/// <param name="Failure">The database error behind <paramref name="Error"/>, for "Details"; null for a refusal.</param>
public sealed record DataDiffResult(DataDiffEntry Entry, TableDiff? Diff, string? Error, DatabaseException? Failure = null, bool Reading = false)
{
    /// <summary>When the table was compared: each has its own time, a comparison of one table says nothing of the others.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>
    /// The new rows that bring back deleted ones of a table compared by ROWID: written they have another ROWID, nothing in the
    /// table tells they are here again, nor does the table's tab once it was closed (deep review 3.83.0 copy-export-restore, A18). A new comparison starts without.
    /// </summary>
    internal IReadOnlyList<RowChange> Bringing { get; init; } = [];

    /// <summary>The rows at the start point that are here again; not written yet, the table's tab knows them.</summary>
    internal IReadOnlySet<RowKey> BroughtBack => Bringing.Where(c => c.IsThere).Select(c => c.BringsBack).OfType<RowKey>().ToHashSet();

    public static DataDiffResult Pending(DataDiffEntry entry) => new(entry, null, null, Reading: true);

    /// <summary>The result belongs to the entry as it is now: the same table compared with the same filter.</summary>
    internal bool IsOf(DataDiffEntry entry) =>
        Entry.Table == entry.Table && Entry.Filters.Count == entry.Filters.Count && Entry.Filters.Zip(entry.Filters).All(p => p.First.SameAs(p.Second));
}

/// <summary>
/// The tab of a workspace's data diff (WP-44): the tables of its start point (<see cref="Workspace.DataDiff"/>) with what the
/// last comparison found – only in memory, also values of Prod. One per workspace.
/// </summary>
public sealed class DataDiffTab(Guid workspaceId) : WorkspaceTab(workspaceId, "diff-")
{
    public override string Caption => ShellText.DataDiff_Title;

    internal override MarkupString Icon => Icons.DataDiff;

    public override void StopWork() => Cancel();

    private readonly Dictionary<TableRef, DataDiffResult> _results = [];
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _restoring;
    private TaskCompletionSource? _restoreEnded;

    /// <summary>
    /// Ticked rows are being read to set them back (WP-78): whole LOBs over the VPN can take a while, <see cref="Cancel"/> ends it
    /// (review of WP-78).
    /// </summary>
    public bool Restoring => _restoring is not null;

    /// <summary>Setting rows back starts; null if a comparison or another one runs.</summary>
    internal CancellationToken? BeginRestore()
    {
        if (_running is not null || _restoring is not null)
        {
            return null;
        }

        _restoring = new CancellationTokenSource();
        _restoreEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _restoring.Token;
    }

    internal void EndRestore()
    {
        _restoring?.Dispose();
        _restoring = null;
        _restoreEnded?.TrySetResult();
    }

    /// <summary>Ends when the running restore ended; done if none runs.</summary>
    internal Task RestoreEnded => _restoring is null ? Task.CompletedTask : _restoreEnded!.Task;

    /// <summary>The start point the results belong to; a new start point drops them.</summary>
    public long? ResultsScn { get; private set; }

    /// <summary>The table whose rows are shown.</summary>
    public TableRef? Selected { get; set; }

    /// <summary>A comparison is running (<see cref="Cancel"/> ends it).</summary>
    public bool Running => _running is not null;

    public DataDiffResult? ResultOf(TableRef table) => _results.GetValueOrDefault(table);

    /// <summary>
    /// What was found for an entry of the start point; null if its table was compared with another filter: the rows of the whole
    /// table stood under "1 filter" (deep review 3.83.0 copy-export-restore, A23).
    /// </summary>
    public DataDiffResult? ResultOf(DataDiffEntry entry) => ResultOf(entry.Table) is { } result && result.IsOf(entry) ? result : null;

    /// <summary>Rows of <paramref name="diff"/> were brought back (<see cref="DataDiffResult.BroughtBack"/>), if it is still the table's result.</summary>
    internal void NoteBroughtBack(TableDiff diff, IEnumerable<RowChange> changes)
    {
        if (ResultOf(diff.Table.Table.Ref) is { } result && ReferenceEquals(result.Diff, diff))
        {
            _results[diff.Table.Table.Ref] = result with { Bringing = [.. result.Bringing, .. changes] };
        }
    }

    /// <summary>A comparison or a read of rows to set back runs: the connection stays in its window meanwhile (ADR 0065).</summary>
    internal bool IsBusy => Running || Restoring;

    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs) => TabState.OfDataDiff(new DataDiffTabState());

    /// <summary>A comparison of <paramref name="scn"/> starts; results of another start point go. Null if one is running already.</summary>
    internal CancellationToken? Begin(long scn)
    {
        if (_running is not null || _restoring is not null)
        {
            return null;
        }

        if (ResultsScn != scn)
        {
            _results.Clear();
            ResultsScn = scn;
        }

        _running = new CancellationTokenSource();
        return _running.Token;
    }

    /// <summary>Keeps what a comparison of <paramref name="scn"/> found; dropped if the start point changed meanwhile (review of WP-44).</summary>
    internal void Set(DataDiffResult result, long scn)
    {
        if (ResultsScn == scn)
        {
            _results[result.Entry.Table] = result;
        }
    }

    internal void End()
    {
        _running?.Dispose();
        _running = null;
    }

    /// <summary>
    /// Cancel was asked while a comparison or a read of rows ran: the view offers to give up the read session, for a read the
    /// silent VPN keeps from ending (review 3.70.0, A1).
    /// </summary>
    public bool Cancelling => (_running?.IsCancellationRequested ?? false) || (_restoring?.IsCancellationRequested ?? false);

    /// <summary>Ends a running comparison and a running read of rows to set back.</summary>
    public void Cancel()
    {
        _running?.Cancel();
        _restoring?.Cancel();
    }

    /// <summary>The start point was discarded or set anew: nothing found so far belongs to it.</summary>
    internal void Clear()
    {
        _results.Clear();
        ResultsScn = null;
    }

    internal void Forget(TableRef table) => _results.Remove(table);

    /// <summary>What the table holds now is not known any more: compare again.</summary>
    internal void ForgetAll() => _results.Clear();
}
