using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>What a workspace holds, in words: for the questions before leaving it, in the shell and – with a crashed page – natively.</summary>
public static class LeaveText
{
    /// <summary>
    /// Pending and written changes of the grid and the statements run beside them – those went unsaid, next to a pending change
    /// or as a mere "open transaction" (E2E of R14) –, or only an open transaction.
    /// </summary>
    public static string Counts(EditSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var changes = summary switch
        {
            { Pending: > 0, Flushed: > 0 } => TextFormat.Format(ShellText.Leave_PendingAndWritten, summary.Pending, summary.Flushed),
            { Pending: > 0 } => TextFormat.Format(ShellText.Changes_Pending, summary.Pending),
            { Flushed: > 0 } => TextFormat.Format(ShellText.Changes_Written, summary.Flushed),
            _ => null,
        };
        var statements = summary.Actions.Count(a => a.Kind != WriteActionKind.Grid) is > 0 and var count
            ? TextFormat.Plural(count, ShellText.Leave_StatementsOne, ShellText.Leave_StatementsOther)
            : null;
        return (changes, statements) switch
        {
            (null, null) => ShellText.Leave_OpenTransaction,
            (null, _) => statements,
            (_, null) => changes,
            _ => changes + ", " + statements,
        };
    }

    /// <summary>A workspace of the leave dialog: its changes, or the work it waits for.</summary>
    /// <param name="running">A write, commit, statement or DDL runs on its session.</param>
    public static string Of(EditSummary summary, bool running)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return !summary.HasWork ? running ? ShellText.Leave_Running : ShellText.Leave_NothingLeft
            : running ? Counts(summary) + ", " + ShellText.Leave_Running
            : Counts(summary);
    }

    /// <summary>What is dropped of a workspace.</summary>
    public static string Of(LostWorkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var parts = new List<string>();
        if (item.Summary.Pending > 0 || item.Summary.Flushed > 0)
        {
            parts.Add(Counts(item.Summary));
        }

        if (item.Drafts > 0)
        {
            parts.Add(TextFormat.Plural(item.Drafts, ShellText.Dialogs_DropDraftsOne, ShellText.Dialogs_DropDraftsOther));
        }

        return parts.Count > 0 ? string.Join(", ", parts) : ShellText.Leave_OpenTransaction;
    }
}
