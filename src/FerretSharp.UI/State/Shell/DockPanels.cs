using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// The panels of the dock on the right (WP-92, ADR 0052): their order in the dock's bar and where they show. The dock is the
/// window's – its panel stays open when another tab is activated; a tab without that panel shows none, and the bar keeps the
/// choice for the next tab that has it.
/// </summary>
public static class DockPanels
{
    /// <summary>
    /// The buttons of the dock's bar, top to bottom: the agents' calls (WP-99) only while the MCP server is on, or while their
    /// panel is open (it says the server is off and stays reachable to close).
    /// </summary>
    public static IReadOnlyList<DockPanel> InBar(bool agentServer, DockPanel open) => agentServer || open == DockPanel.Agents
        ? [DockPanel.Inspector, DockPanel.Form, DockPanel.Changes, DockPanel.Workspaces, DockPanel.Agents, DockPanel.Help]
        : [DockPanel.Inspector, DockPanel.Form, DockPanel.Changes, DockPanel.Workspaces, DockPanel.Help];

    /// <summary>The panel shows beside <paramref name="tab"/>; form and inspector need a grid of the tab.</summary>
    public static bool ShowsIn(DockPanel panel, WorkspaceTab? tab) => Unavailable(panel, tab) is null;

    /// <summary>Why the panel shows nothing beside the active tab (a tooltip of the bar); null if it shows.</summary>
    public static string? Unavailable(DockPanel panel, WorkspaceTab? tab) => panel switch
    {
        DockPanel.Inspector => tab is TableTab { Mode: TabMode.Data } ? null : ShellText.Dock_InspectorUnavailable,
        // A SQL or LINQ tab only beside a query's rows (E2E WP-92: an empty new SQL tab showed the form chosen and nothing).
        DockPanel.Form => tab is TableTab { Mode: TabMode.Data } or SqlTab { ShownRun: { Info.IsQuery: true, Error: null } } or LinqTab { LastRun: not null }
            ? null
            : ShellText.Dock_FormUnavailable,
        _ => null,
    };

    /// <summary>The shortcut that opens or closes the panel, for its tooltip.</summary>
    public static ShortcutAction ActionOf(DockPanel panel) => panel switch
    {
        DockPanel.Inspector => ShortcutAction.ToggleInspector,
        DockPanel.Form => ShortcutAction.ToggleForm,
        DockPanel.Changes => ShortcutAction.ToggleChanges,
        DockPanel.Workspaces => ShortcutAction.ToggleWorkspaces,
        DockPanel.Agents => ShortcutAction.ToggleAgents,
        _ => ShortcutAction.ScriptHelp,
    };

    public static string LabelOf(DockPanel panel) => panel switch
    {
        DockPanel.Inspector => ShellText.Dock_Inspector,
        DockPanel.Form => ShellText.Dock_Form,
        DockPanel.Changes => ShellText.Changes_Title,
        DockPanel.Workspaces => ShellText.WorkspaceOverview_Title,
        DockPanel.Agents => ShellText.Agents_Title,
        _ => ShellText.Dock_Help,
    };
}
