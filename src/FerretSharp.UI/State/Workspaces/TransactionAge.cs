using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// How old a workspace's open write transaction is, as the status bar, the change overview, the workspace chips and the
/// connection switcher show it (WP-39: chips and switcher; before, the status bar and the overview had a copy each).
/// </summary>
public static class TransactionAge
{
    /// <summary>An open write transaction older than this is shown as a warning: it holds row locks.</summary>
    public static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    /// <summary>The age of the write transaction; null without one (none, or the read-only snapshot of a locked workspace).</summary>
    public static TimeSpan? Of(TransactionInfo? transaction, DateTimeOffset now) =>
        transaction is { Mode: TransactionMode.ReadWrite, StartedAt: { } started } ? now - started : null;

    /// <summary>The oldest write transaction among <paramref name="transactions"/> (the workspaces of one connection); null without one.</summary>
    public static TimeSpan? Oldest(IEnumerable<TransactionInfo?> transactions, DateTimeOffset now) =>
        transactions.Select(t => Of(t, now)).Max();

    /// <summary>"&lt; 1 min", "12 min".</summary>
    public static string Text(TimeSpan age) => age.TotalMinutes < 1 ? ShellText.TransactionAge_UnderMinute : TextFormat.Format(ShellText.TransactionAge_Minutes, (int)age.TotalMinutes);

    public static bool IsLong(TimeSpan? age) => age > Long;

    /// <summary>"Tx since 12 min · 3 pending · 2 written"; without a write transaction only the counts.</summary>
    public static string Counts(EditSummary summary, DateTimeOffset now) => Of(summary.Transaction, now) is { } age
        ? TextFormat.Format(ShellText.Status_TransactionAge, Text(age), summary.Pending, summary.Flushed)
        : TextFormat.Format(ShellText.Changes_PendingWritten, summary.Pending, summary.Flushed);

    /// <summary>
    /// <see cref="Counts"/> and, as in the status bar, the uncommitted actions – a statement of the SQL editor writes without
    /// pending or written rows of a grid, and "0 pending · 0 written" alone would read as nothing to commit (E2E WP-39).
    /// </summary>
    public static string Line(EditSummary summary, DateTimeOffset now) => summary.Actions.Count > 0
        ? $"{Counts(summary, now)} · {TextFormat.Plural(summary.Actions.Count, ShellText.Status_ActionsUncommittedOne, ShellText.Status_ActionsUncommittedOther)}"
        : Counts(summary, now);
}
