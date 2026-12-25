using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// Rows read in the background become pending changes of a table's tab in a workspace – an agent's proposal and restoring
    /// rows of a data diff took the same steps, each its own way (review 3.76.0 structure, A20): read, at most
    /// <paramref name="limit"/>; check again, the read took a while (the workspace may have been locked or started writing);
    /// the table's tab in that workspace; its tracker, for the same columns; apply; the grid lays the changes over its rows.
    /// </summary>
    /// <param name="limit">How long the read may take; null: as long as the user lets it.</param>
    /// <param name="read">Reads the rows, cancelled by the token once <paramref name="limit"/> is over; shows itself where it runs.</param>
    /// <param name="cancelled">The read was cancelled – true if by <paramref name="limit"/>.</param>
    /// <param name="explained">Tells the user about a failed read in the caller's words; false leaves it to the usual notice.</param>
    /// <param name="refusal">Why the rows read cannot become pending now; null if they can.</param>
    /// <param name="refuse">Tells the user why nothing became pending.</param>
    /// <param name="openTab">The table's tab in the workspace, opened if needed; null if there is none (nothing to say).</param>
    /// <param name="details">The structure the rows were read with: a tab tracking other columns refuses.</param>
    /// <param name="apply">Makes the rows pending; a <see cref="RefusedException"/> of the tracker is told through <paramref name="refuse"/>.</param>
    /// <returns>What was read and what <paramref name="apply"/> returned; null if nothing became pending.</returns>
    private async Task<(TRead Read, TResult Result)?> ImportPendingAsync<TRead, TResult>(
        Guid workspaceId,
        TimeSpan? limit,
        Func<CancellationToken, Task<DbResult<TRead>>> read,
        Action<bool> cancelled,
        Func<DbResult<TRead>, bool> explained,
        Func<TRead, string?> refusal,
        Action<string> refuse,
        Func<TRead, TableTab?> openTab,
        Func<TRead, TableDetails> details,
        Func<ChangeTracker, TRead, TResult> apply)
        where TRead : class
    {
        using var timeLimit = limit is { } span ? new CancellationTokenSource(span, _time) : null;
        var result = await read(timeLimit?.Token ?? CancellationToken.None);
        if (result.Cancelled)
        {
            cancelled(timeLimit?.IsCancellationRequested == true);
            return null;
        }

        if (explained(result) || !shell.ShowFailure(result) || result.Value is not { } rows)
        {
            return null;
        }

        if (refusal(rows) is { } why)
        {
            refuse(why);
            return null;
        }

        if (openTab(rows) is not { } tab)
        {
            return null;
        }

        // The grid reads anew below: a value being typed in it would be gone. Asking takes a moment, so the workspace is checked again.
        if ((await TypingInAsync(PageOf(tab)) ? TextFormat.Format(ShellText.Pending_ValueTyped, tab.Caption) : refusal(rows)) is { } since)
        {
            refuse(since);
            return null;
        }

        if (openTab(rows) is not { } still)
        {
            return null;
        }

        tab = still; // closed while its window was asked: opened again

        if (tab.TrackerFor(details(rows), Editing.GateOf(workspaceId)) is not { } tracker)
        {
            refuse(ShellText.Restore_StructureChanged);
            return null;
        }

        TResult applied;
        try
        {
            applied = apply(tracker, rows);
        }
        catch (RefusedException ex)
        {
            refuse(ex.Message); // the workspace started writing (WriteGate, A6)
            return null;
        }

        shell.RequestTabCommand(tab, TabCommand.Reload); // the grid lays the pending changes over its rows, new ones on top
        return (rows, applied);
    }

    /// <summary>The page that shows the tab – its own window, or the window of its connection –, to ask whether a value is being typed there.</summary>
    private Func<Task<bool>>? PageOf(TableTab tab)
    {
        var scope = ScopeOf(tab.WorkspaceId);
        return tab.Satellite is { } satellite ? satellite.Typing
            : hub.WindowOf(scope) is var home && home.Current == scope && scope.Workspaces.Active?.Id == tab.WorkspaceId
                && shell.FindWorkspace(tab.WorkspaceId)?.ActiveTab == tab ? home.Typing
            : null;
    }
}
