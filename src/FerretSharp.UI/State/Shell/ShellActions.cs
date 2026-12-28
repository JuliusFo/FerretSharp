using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>What decides whether a global action can run now; the shell fills it from its state.</summary>
/// <param name="InExplorer">The explorer with the tabs is shown (not settings, a comparison, the connections).</param>
/// <param name="Connected">The shown connection is connected.</param>
/// <param name="ActiveTab">The active tab of the shown connection's active workspace.</param>
/// <param name="Writable">The active workspace may write (not read-only, or unlocked).</param>
/// <param name="LinkedProject">The shown connection has a C# project (LINQ console).</param>
/// <param name="CanGoBack">An FK jump to go back from (<see cref="ShellState.BackTarget"/>).</param>
/// <param name="CanGoForward">A tab to go forward to (<see cref="ShellState.ForwardTarget"/>).</param>
/// <param name="PreviousConnection">The connection shown before is still open.</param>
/// <param name="WorkspacePlaces">How many workspaces stand in the bar (Ctrl+1 … 9, <see cref="State.WorkspacePlaces"/>) – with the open connections side by side also those of others than the shown one.</param>
public sealed record ShellActionContext(
    bool InExplorer,
    bool Connected,
    WorkspaceTab? ActiveTab,
    bool Writable,
    bool LinkedProject,
    bool CanGoBack,
    bool CanGoForward,
    bool PreviousConnection,
    int WorkspacePlaces = 0,
    bool CanReopenClosedTab = false);

/// <summary>
/// The global actions (WP-38): when each can run – one rule for their shortcuts and the command palette, which greys out what
/// would do nothing now and says why – and what it does, side by side in one table (review 3.76.0 structure, A18).
/// </summary>
public static class ShellActions
{
    /// <summary>
    /// The actions of the command palette, in the order of the settings page: the global ones without the palette's own.
    /// Those of the grid and the form need the focus there and are left out, and so are the nine switches to a workspace by
    /// its place (WP-39): the bar and the workspace overview show the workspaces by name.
    /// </summary>
    public static IReadOnlyList<ShortcutDefinition> InPalette =>
        [.. ShortcutMap.Definitions.Where(d => d.Scope == ShortcutScope.Global
            && d.Action is not (ShortcutAction.QuickOpen or ShortcutAction.CommandPalette)
            && ShortcutMap.WorkspacePosition(d.Action) is null)];

    /// <summary>One global action: why it cannot run now (null if it can), and running it once it can.</summary>
    /// <param name="Run">The shell's wiring, the context it was allowed in, and whether a grid cell of the visible tab is being edited.</param>
    private sealed record Command(Func<ShellActionContext, string?> Unavailable, Action<ShellController, ShellActionContext, bool> Run);

    /// <summary>A command on the active tab, which its rule makes sure of (<see cref="WithTab"/>).</summary>
    private static Command OnTab(Func<ShellActionContext, string?> unavailable, Action<ShellController, WorkspaceTab, bool> run) =>
        new(unavailable, (shell, context, cellEditing) => run(shell, context.ActiveTab!, cellEditing));

    /// <summary>A command the active tab carries out itself, if it handles <paramref name="handled"/> (<see cref="WorkspaceTab.Handles"/>).</summary>
    private static Command ForTab(TabCommand command, TabCommand handled, string notHere) => new(
        context => WithTab(context) ?? (context.ActiveTab?.Handles(handled) == true ? null : notHere),
        (shell, _, _) => shell.State.RequestTabCommand(command));

    private static Command InExplorerOnly(Action<ShellState> run) => new(InExplorer, (shell, _, _) => run(shell.State));

    private static readonly Dictionary<ShortcutAction, Command> Commands = Build();

    private static Dictionary<ShortcutAction, Command> Build()
    {
        var commands = new Dictionary<ShortcutAction, Command>
        {
            [ShortcutAction.Flush] = new(Writable, (shell, _, _) => shell.Run(() => shell.Lifecycle.FlushAsync(shell.State.ActiveWorkspace!))),
            [ShortcutAction.Commit] = new(Writable, (shell, _, _) => shell.Run(() => shell.Lifecycle.RequestCommitAsync(shell.State.ActiveWorkspace!))),
            [ShortcutAction.ConnectionSwitcher] = new(_ => null, (shell, _, _) => shell.State.OpenSwitcher()),
            [ShortcutAction.QuickOpen] = new(
                context => context.Connected ? null : WorkspaceText.NoActiveConnection, (shell, _, _) => shell.State.TogglePalette(commands: false)),
            [ShortcutAction.CommandPalette] = new(_ => null, (shell, _, _) => shell.State.TogglePalette(commands: true)),
            [ShortcutAction.ApplyFilters] = ForTab(TabCommand.ApplyFilters, TabCommand.ApplyFilters, ShellText.Palette_NotInThisTab),
            [ShortcutAction.Refresh] = ForTab(TabCommand.Refresh, TabCommand.Refresh, ShellText.Palette_NotInThisTab),
            [ShortcutAction.FindColumn] = ForTab(TabCommand.FindColumn, TabCommand.FindColumn, ShellText.Palette_NotInThisTab),
            [ShortcutAction.RunScript] = ForTab(TabCommand.RunScript, TabCommand.RunScript, ShellText.Palette_OnlyInSqlTab),
            [ShortcutAction.SaveScript] = ForTab(TabCommand.SaveScript, TabCommand.RunScript, ShellText.Palette_OnlyInSqlTab),
            [ShortcutAction.KeepResult] = ForTab(TabCommand.KeepResult, TabCommand.RunScript, ShellText.Palette_OnlyInSqlTab),
            [ShortcutAction.ToggleCondition] = new(
                context => WithTab(context) ?? (context.ActiveTab is TableTab { TimeTravel: null } ? null : ShellText.Palette_NotInThisTab),
                (shell, _, _) => shell.State.RequestTabCommand(TabCommand.ToggleCondition)),
            [ShortcutAction.Back] = new(
                context => InExplorer(context) ?? (context.CanGoBack ? null : ShellText.Palette_NothingToGoBackTo),
                (shell, _, cellEditing) => shell.State.GoBack(cellEditing)),
            [ShortcutAction.Forward] = new(
                context => InExplorer(context) ?? (context.CanGoForward ? null : ShellText.Palette_NothingToGoForwardTo),
                (shell, _, cellEditing) => shell.State.GoForward(cellEditing)),
            [ShortcutAction.CloseTab] = OnTab(WithTab, (shell, tab, cellEditing) => shell.Lifecycle.CloseTab(tab, cellEditing)),
            [ShortcutAction.CloseOtherTabs] = OnTab(WithTab, (shell, tab, cellEditing) => shell.Lifecycle.CloseTabs(tab, TabCloseScope.Others, cellEditing)),
            [ShortcutAction.CloseAllTabs] = OnTab(WithTab, (shell, tab, cellEditing) => shell.Lifecycle.CloseTabs(tab, TabCloseScope.All, cellEditing)),
            [ShortcutAction.PinTab] = OnTab(WithTab, (shell, tab, _) => shell.State.SetPinned(tab, !tab.Pinned)),
            [ShortcutAction.TabInOwnWindow] = OnTab(WithTab, (shell, tab, cellEditing) => shell.Lifecycle.ShowInOwnWindow(tab, cellEditing: cellEditing)),
            [ShortcutAction.DuplicateTab] = OnTab(
                context => WithTab(context) ?? (context.ActiveTab is TableTab ? null : ShellText.Palette_NotInThisTab),
                (shell, tab, _) => shell.State.DuplicateTab((TableTab)tab)),
            [ShortcutAction.ReopenClosedTab] = new(
                context => InExplorer(context) ?? (context.CanReopenClosedTab ? null : ShellText.Palette_NoClosedTab),
                (shell, _, _) => shell.State.ReopenClosedTab()),
            [ShortcutAction.TimeTravel] = OnTab(
                context => WithTab(context)
                    ?? (context.ActiveTab is TableTab table ? WorkspaceLifecycle.TimeTravelUnavailable(table) : ShellText.Palette_NotInThisTab),
                (shell, tab, _) => shell.State.AskTimeTravel((TableTab)tab)),
            [ShortcutAction.RowHistory] = new(
                context => WithTab(context) ?? (context.ActiveTab is TableTab table ? RowHistoryRows.Unavailable(table) : ShellText.Palette_NotInThisTab),
                (shell, _, _) => shell.State.RequestTabCommand(TabCommand.RowHistory)),
            [ShortcutAction.RevealInExplorer] = OnTab(
                context => WithTab(context) ?? (context.ActiveTab is TableTab or PlSqlTab ? null : ShellText.Palette_NotInThisTab),
                (shell, tab, _) => shell.State.RevealInExplorer(tab)),
            [ShortcutAction.NewSql] = InExplorerOnly(state => state.OpenSql()),
            [ShortcutAction.ScriptHelp] = InExplorerOnly(state => state.ShowScriptHelp()),
            [ShortcutAction.SchemaSynonyms] = InExplorerOnly(state => state.OpenSynonymList()),
            [ShortcutAction.SchemaGrants] = InExplorerOnly(state => state.OpenGrantList()),
            [ShortcutAction.ReloadSchema] = InExplorerOnly(state => state.RequestSchemaReload()),
            [ShortcutAction.SchemaHistory] = new(
                context => context.Connected ? null : WorkspaceText.NoActiveConnection,
                (shell, _, _) => shell.State.OpenSchemaHistory(shell.Window.Shown.Id)),
            [ShortcutAction.ToggleChanges] = InExplorerOnly(state => state.ToggleChanges()),
            [ShortcutAction.ToggleInspector] = InExplorerOnly(state => state.ToggleDock(DockPanel.Inspector)),
            [ShortcutAction.ToggleWorkspaces] = InExplorerOnly(state => state.ToggleDock(DockPanel.Workspaces)),
            [ShortcutAction.ToggleAgents] = InExplorerOnly(state => state.ToggleDock(DockPanel.Agents)),
            [ShortcutAction.NewLinq] = new(
                context => InExplorer(context) ?? (context.LinkedProject ? null : ShellText.Palette_NoLinkedProject), (shell, _, _) => shell.State.OpenLinq()),
            [ShortcutAction.PreviousConnection] = new(
                context => context.PreviousConnection ? null : ShellText.Palette_NoPreviousConnection,
                (shell, _, _) =>
                {
                    if (shell.Window.ShowPrevious())
                    {
                        shell.State.ShowExplorer();
                    }
                }),
            [ShortcutAction.OpenInNewWindow] = new(
                context => context.Connected ? null : WorkspaceText.NoActiveConnection,
                (shell, _, cellEditing) => shell.Lifecycle.MoveToWindow(shell.Window.Shown, null, cellEditing)),
            [ShortcutAction.SwitchWorkClone] = new(
                context => !context.Connected ? WorkspaceText.NoActiveConnection : context.LinkedProject ? null : ShellText.Palette_NoLinkedProject,
                (shell, _, _) => shell.State.OpenWorkClones()),
        };

        for (var action = ShortcutAction.SwitchWorkspace1; action <= ShortcutAction.SwitchWorkspace9; action++)
        {
            var position = ShortcutMap.WorkspacePosition(action)!.Value;
            commands[action] = new(
                // Not "connected" first: with the connections side by side (WP-121) the key leads away from one that is not.
                context => position <= context.WorkspacePlaces ? null
                    : !context.Connected ? WorkspaceText.NoActiveConnection
                    : TextFormat.Format(ShellText.Palette_NoWorkspaceAt, position),
                (shell, _, _) =>
                {
                    // WP-39: the workspace at that place in the bar – the pinned ones first, so they keep their keys.
                    if (shell.Places.ElementAtOrDefault(position - 1) is { } place)
                    {
                        shell.Window.ShowWorkspace(place.Connection, place.Workspace.Id);
                        shell.State.ShowExplorer();
                    }
                });
        }

        return commands;
    }

    /// <summary>The actions this table knows: every global one (a test holds that), none of the grid's or the form's.</summary>
    internal static IEnumerable<ShortcutAction> Known => Commands.Keys;

    /// <summary>Why the action cannot run now; null if it can.</summary>
    public static string? Unavailable(ShortcutAction action, ShellActionContext context) =>
        // The grid's and the form's own keys never reach the shell (not global) and are not in the palette.
        Commands.TryGetValue(action, out var command)
            ? command.Unavailable(context)
            : throw new ArgumentOutOfRangeException(nameof(action), action, "Not a global action.");

    /// <summary>
    /// What to tell when the key of an action that cannot run now is pressed; null stays silent, as every other key does.
    /// Only Ctrl+F in a tab's view without a search (small-ddl-search): it is pressed wherever a search is expected, and
    /// silence there looked broken. A tab's window of its own tells the same (<see cref="SatelliteActions"/>).
    /// </summary>
    internal static string? ToldWhenPressed(ShortcutAction action, ShellActionContext context) =>
        action == ShortcutAction.FindColumn && WithTab(context) is null ? Unavailable(action, context) : null;

    /// <summary>Runs the action in <paramref name="context"/>, which its rule allowed (<see cref="ShellController.RunAction"/> asks first).</summary>
    internal static void Run(ShortcutAction action, ShellController shell, ShellActionContext context, bool cellEditing) =>
        Commands[action].Run(shell, context, cellEditing);

    private static string? Writable(ShellActionContext context) => InExplorer(context) ?? (context.Writable ? null : ShellText.Palette_ReadOnly);

    private static string? InExplorer(ShellActionContext context) =>
        !context.Connected ? WorkspaceText.NoActiveConnection
        : !context.InExplorer ? ShellText.Palette_OnlyInExplorer
        : null;

    private static string? WithTab(ShellActionContext context) =>
        InExplorer(context) ?? (context.ActiveTab is null ? ShellText.Palette_NoTab : null);
}
