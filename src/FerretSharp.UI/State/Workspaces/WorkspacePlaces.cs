using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>One place in the workspace bar: an open workspace and the connection it belongs to.</summary>
public sealed record WorkspacePlace(ConnectionScope Connection, Workspace Workspace);

/// <summary>
/// What stands where in the workspace bar of a window – one rule for the bar, Ctrl+1 … 9 and the keys the workspace overview
/// names (WP-121): the workspaces of the shown connection, or with <see cref="AppSettings.ConnectionsInBar"/> those of every
/// open connection of the window, one after the other.
/// </summary>
public static class WorkspacePlaces
{
    /// <summary>
    /// The bar shows the window's connections side by side. With a single one open it stays the bar of its workspaces
    /// (decision of the user 2026-12-24).
    /// </summary>
    public static bool ShowsConnections(ShellWindow window, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);
        return settings.ConnectionsInBar && window.Open.Count > 1;
    }

    /// <summary>
    /// The connections in the bar, in the order they were opened – never by last use: the chips would jump under the mouse.
    /// </summary>
    public static IReadOnlyList<ConnectionScope> Connections(ShellWindow window, AppSettings settings) =>
        ShowsConnections(window, settings) ? window.Open : window.Shown.Active.IsConnected ? [window.Shown] : [];

    /// <summary>The connection's workspaces in the bar; none while it connects or after that failed.</summary>
    public static IReadOnlyList<Workspace> WorkspacesOf(ConnectionScope connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Active.IsConnected ? connection.Workspaces.Open : [];
    }

    /// <summary>The places from left to right; the first is Ctrl+1. Also those of a group folded up for lack of room.</summary>
    public static IReadOnlyList<WorkspacePlace> Of(ShellWindow window, AppSettings settings) =>
        [.. Connections(window, settings).SelectMany(c => WorkspacesOf(c).Select(w => new WorkspacePlace(c, w)))];
}
