using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>Where rows of one connection can be copied to (WP-42): the open workspaces of every other connected connection.</summary>
public static class CopyTargets
{
    /// <summary>In the order of the connections and their workspaces; the source's own connection is left out (decision of the user).</summary>
    public static IReadOnlyList<CopyTarget> Targets(ConnectionHub hub, ActiveConnection source, AppSettings settings) =>
    [
        .. hub.Open
            .Where(scope => !ReferenceEquals(scope.Active, source) && scope.Active.IsConnected && scope.Active.Schema is not null && scope.Profile is not null)
            .SelectMany(scope => scope.Workspaces.Open.Select(workspace => Target(scope, workspace.Id, workspace.Name, settings))),
    ];

    private static CopyTarget Target(ConnectionScope scope, Guid workspaceId, string workspaceName, AppSettings settings)
    {
        var atStart = scope.Active.Schema!;
        return new CopyTarget(
            scope.Id, workspaceId, $"{ConnectionKindInfo.Short(scope.Profile!)} · {ConnectionLabel.Of(scope.Profile!, settings)} · {workspaceName}",
            () => scope.Workspaces.IsWritable(workspaceId), () => scope.Active.Schema ?? atStart, ct => scope.Workspaces.GetDataAsync(workspaceId, ct),
            scope.Active)
        {
            StateNow = () => (scope.Active.Schema, scope.Workspaces.SessionTagOf(workspaceId), scope.Workspaces.ActionsOf(workspaceId).LastOrDefault()?.Id),
        };
    }

    /// <summary>Why rows of <paramref name="table"/> cannot be copied to another connection (a view, none open); null if they can.</summary>
    public static string? Unavailable(ConnectionHub hub, ActiveConnection source, AppSettings settings, TableDetails? table) =>
        table?.Table.Kind != TableKind.Table ? GridText.GridMenu_CopyToConnectionView
        : Targets(hub, source, settings).Count == 0 ? GridText.GridMenu_CopyToConnectionNone
        : null;

    /// <summary>
    /// The copy of rows of <paramref name="table"/> read on <paramref name="workspaceId"/>'s session into a workspace of another
    /// connection (WP-42): from the cell menu, or from rows marked in a record diagram (WP-60). Null without a schema.
    /// </summary>
    /// <param name="pending">Of these rows, how many have changes in a tab that are not written yet: the copy reads the database's.</param>
    public static SubgraphCopyDraft? Draft(
        ConnectionHub hub, ActiveConnection source, AppSettings settings, WorkspaceManager workspaces, Guid workspaceId, TableDetails table,
        IReadOnlyList<RowKey> keys, int pending = 0)
    {
        if (source.Schema is not { } schema || source.Profile is not { } profile)
        {
            return null;
        }

        return new SubgraphCopyDraft(
            ConnectionLabel.Of(profile, settings), schema.Owner, RelationGraph.Of(schema), table, keys,
            ct => workspaces.GetDataAsync(workspaceId, ct),
            async (other, ct) => schema.Find(other) is { } summary ? await schema.GetDetailsAsync(summary, ct) : null,
            Targets(hub, source, settings))
        {
            SourceWorkspaceId = workspaceId,
            MasksValues = profile.MasksValues,
            PendingRows = pending,
        };
    }

    /// <summary>How many of the rows have changes not written yet in one of the workspace's tabs.</summary>
    public static int PendingOf(WorkspaceTabs? workspace, TableRef table, IEnumerable<RowKey> keys)
    {
        var tabs = workspace?.TableTabs.Where(t => t.Table.Ref == table).Select(t => t.Changes).OfType<ChangeTracker>().ToList() ?? [];
        return keys.Count(key => tabs.Any(t => t.Find(key) is { HasPending: true }));
    }
}
