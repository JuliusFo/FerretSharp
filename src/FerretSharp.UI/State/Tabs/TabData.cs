using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>
/// Where a table tab reads (WP-78): a tab of now on its workspace's session (it sees the workspace's own changes), a time
/// travel tab on the connection's read session with each table <c>AS OF SCN</c> – never on the workspace's session, whose
/// transaction it must neither see nor wait behind; a watched tab (WP-109) on the connection's watch session, the committed state
/// as it is now. Everything that reads for a tab (grid, footer, export, copy, form, LOB,
/// FK counts) asks here.
/// </summary>
public static class TabData
{
    public static Task<IDataAccess> GetAsync(TableTab tab, WorkspaceManager workspaces, ActiveConnection active, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(active);
        return tab.TimeTravel is { } at ? Task.FromResult(active.Reads.AsOf(at.Scn))
            : tab.Watch is not null ? Task.FromResult(active.WatchReads.Current) // a watched tab: the committed state (WP-109)
            : workspaces.GetDataAsync(tab.WorkspaceId, cancellationToken);
    }

    /// <summary>
    /// Gives up the session a time travel or watched tab reads on (review WP-101, 4): a read in the background there that hangs
    /// is ended by this, not by disconnecting the workspace's session – that would cost the transaction and leave the hang.
    /// Null for a tab of now (it reads on the workspace's session).
    /// </summary>
    public static Action? ResetOf(TableTab tab, ActiveConnection active)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(active);
        return tab.TimeTravel is not null ? active.Reads.Reset : tab.Watch is not null ? active.WatchReads.Reset : null;
    }

    /// <summary>The same as a delegate for those that take the data access of a workspace (<c>WorkspaceManager.GetDataAsync</c>).</summary>
    public static Func<Guid, CancellationToken, Task<IDataAccess>> Of(TableTab tab, WorkspaceManager workspaces, ActiveConnection active) =>
        (_, cancellationToken) => GetAsync(tab, workspaces, active, cancellationToken);
}
