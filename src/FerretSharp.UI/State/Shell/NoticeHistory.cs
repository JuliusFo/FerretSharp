using FerretSharp.Core.Connections;

namespace FerretSharp.UI.State;

/// <summary>How much a notice matters: only warnings and errors count as unread (WP-110).</summary>
public enum NoticeLevel
{
    /// <summary>Something was done, or an action was refused right where the user asked for it.</summary>
    Info,

    Warning,
    Error,
}

/// <summary>The connection a notice is about (WP-110); none for one of the whole app (settings, connection list).</summary>
public readonly record struct NoticeSource(Guid? ConnectionId)
{
    /// <summary>A notice of the whole app, whatever connection is shown.</summary>
    public static NoticeSource App => default;

    /// <summary>The connection a call went to; null without one.</summary>
    public static NoticeSource? Of(ActiveConnection? connection) => connection?.Profile is { } profile ? new(profile.Id) : null;
}

/// <summary>A notice as the history keeps it (WP-110). On a connection that masks values without them, unlike the toast.</summary>
public sealed class NoticeEntry
{
    internal NoticeEntry(string text, IReadOnlyList<string> warnings, NoticeLevel level, ConnectionProfile? connection) =>
        (Text, Warnings, Level, Connection) = (text, warnings, level, connection);

    public string Text { get; }

    public IReadOnlyList<string> Warnings { get; }

    public NoticeLevel Level { get; }

    /// <summary>The connection as it was then, for its name and environment; null for a notice of the whole app.</summary>
    public ConnectionProfile? Connection { get; }

    public DateTimeOffset At { get; internal set; }

    /// <summary>How often it came in a row.</summary>
    public int Count { get; internal set; } = 1;

    public IReadOnlyList<NoticeLink> Links { get; internal set; } = [];

    /// <summary>A warning or an error nobody has seen in the list yet.</summary>
    public bool IsUnread { get; internal set; }

    internal bool Repeats(NoticeEntry other) =>
        Text == other.Text && Level == other.Level && Connection?.Id == other.Connection?.Id && Warnings.SequenceEqual(other.Warnings);
}

/// <summary>
/// The last notices of the whole app (WP-110): the toasts of every window, connections lost or not opened, and errors that
/// opened the error dialog by themselves. In memory only, gone with the app. On a connection that masks values
/// (<see cref="ConnectionProfile.MasksValues"/>) it keeps what the log keeps: of a database error only its codes, no values.
/// </summary>
/// <remarks>Used on the UI thread only, like <see cref="AppWork"/>, which holds it.</remarks>
public sealed class NoticeHistory
{
    /// <summary>How many it keeps.</summary>
    public const int Limit = 50;

    private readonly List<NoticeEntry> _entries = [];

    /// <summary>An entry came or was seen; every window shows the count.</summary>
    public event Action? Changed;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<NoticeEntry> Entries => _entries;

    /// <summary>Warnings and errors not seen in the list yet.</summary>
    public int Unread => _entries.Count(e => e.IsUnread);

    /// <summary>Whether an error is among the unread ones (the mark is red then).</summary>
    public bool HasUnreadError => _entries.Any(e => e is { IsUnread: true, Level: NoticeLevel.Error });

    /// <param name="connection">
    /// The connection it is about. Without one the values are left out too: nobody can say the text is not about Prod.
    /// </param>
    /// <param name="error">Whose message is part of the text or the warnings: replaced by its Oracle codes where values are masked.</param>
    /// <param name="masked">Kept instead of text and warnings where values are masked: they name a value.</param>
    /// <param name="maskValues">
    /// The values come from a connection that masks them, whatever this one does: a copy of rows of Prod that failed in another one
    /// (deep review 3.84.0 write path, A18).
    /// </param>
    public void Add(Notice notice, NoticeLevel level, ConnectionProfile? connection, Exception? error = null, string? masked = null, bool maskValues = false)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var (text, warnings) = !maskValues && connection is { MasksValues: false }
            ? (notice.Text, notice.Warnings)
            : masked is not null
                ? (masked, [])
                : error is not null
                    ? (LoggedErrors.WithoutValues(notice.Text, error), notice.Warnings.Select(w => LoggedErrors.WithoutValues(w, error)).ToList())
                    : (notice.Text, notice.Warnings);
        var entry = new NoticeEntry(text, warnings, level, connection);
        if (_entries is [var last, ..] && last.Repeats(entry))
        {
            entry = last;
            entry.Count++;
        }
        else
        {
            _entries.Insert(0, entry);
        }

        entry.At = notice.At;
        entry.Links = notice.Links;
        entry.IsUnread = level != NoticeLevel.Info;
        if (_entries.Count > Limit)
        {
            // What nobody has seen yet goes last: many "copied" notices would push out why a connection was lost at night.
            // The new one itself stays even then.
            var seen = _entries.FindLastIndex(e => !e.IsUnread);
            _entries.RemoveAt(seen > 0 ? seen : _entries.Count - 1);
        }

        Changed?.Invoke();
    }

    /// <summary>The list was opened: everything in it is seen.</summary>
    public void MarkRead()
    {
        if (Unread == 0)
        {
            return;
        }

        foreach (var entry in _entries)
        {
            entry.IsUnread = false;
        }

        Changed?.Invoke();
    }
}
