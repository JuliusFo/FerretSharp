using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// When the global actions can run (WP-38): the same rule for their shortcuts and the command palette, which greys out
/// the rest with the reason.
/// </summary>
public sealed class ShellActionsTests
{
    private static readonly Guid Workspace = Guid.NewGuid();

    private static readonly TableTab Table = new(Workspace, new TableSummary("APP", "KUNDEN", TableKind.Table));

    /// <summary>Connected, the explorer shown, a table tab active, writable – everything that needs no more can run.</summary>
    private static readonly ShellActionContext Ready = new(
        InExplorer: true, Connected: true, ActiveTab: Table, Writable: true, LinkedProject: false, CanGoBack: false, CanGoForward: false, PreviousConnection: false);

    private static readonly ShellActionContext Disconnected = Ready with { Connected = false, ActiveTab = null, Writable = false };

    [Fact]
    public void The_palette_lists_the_global_actions_without_its_own_and_without_the_grids()
    {
        var actions = ShellActions.InPalette.Select(d => d.Action).ToList();

        Assert.Contains(ShortcutAction.Flush, actions);
        Assert.Contains(ShortcutAction.ConnectionSwitcher, actions);
        Assert.Contains(ShortcutAction.ToggleWorkspaces, actions); // no workspace switch, though next to them (WP-39)
        Assert.DoesNotContain(ShortcutAction.QuickOpen, actions);
        Assert.DoesNotContain(ShortcutAction.CommandPalette, actions);
        Assert.DoesNotContain(ShortcutAction.UndoEdit, actions);
        Assert.DoesNotContain(ShortcutAction.ToggleForm, actions);
        Assert.Equal(ShortcutMap.Definitions.Select(d => d.Action).Where(actions.Contains), actions); // settings order
    }

    /// <summary>With the tab it needs: a SQL tab to run a script, a table tab to duplicate (WP-70), one with the focus on a row (WP-124).</summary>
    [Fact]
    public void Every_listed_action_has_a_rule_and_runs_when_everything_is_there()
    {
        var all = Ready with { LinkedProject = true, CanGoBack = true, CanGoForward = true, PreviousConnection = true, CanReopenClosedTab = true };
        var focused = new TableTab(Workspace, Table.Table);
        var details = new TableDetails(Table.Table, [new("ID", "NUMBER", null, false, null, null, false, false, null, 1)], ["ID"], [], false);
        focused.Focus.Move(new FocusedTableRow(details, new(new(new RowKey.PrimaryKey([1m]), [1m]), null)), this, moved: true);
        WorkspaceTab[] tabs = [Table, new SqlTab(Workspace, "SQL 1"), focused];

        Assert.All(ShellActions.InPalette, d => Assert.Contains(tabs, tab => ShellActions.Unavailable(d.Action, all with { ActiveTab = tab }) is null));
    }

    [Theory]
    [InlineData(ShortcutAction.ConnectionSwitcher)]
    [InlineData(ShortcutAction.CommandPalette)]
    public void Without_a_connection_only_choosing_one_and_the_palette_run(ShortcutAction action) =>
        Assert.Null(ShellActions.Unavailable(action, Disconnected));

    [Fact]
    public void Without_a_connection_the_rest_says_so()
    {
        Assert.All(
            ShellActions.InPalette.Where(d => d.Action is not (ShortcutAction.ConnectionSwitcher or ShortcutAction.PreviousConnection)),
            d => Assert.Equal("Keine Verbindung aktiv.", ShellActions.Unavailable(d.Action, Disconnected)));
        Assert.Equal("Keine Verbindung aktiv.", ShellActions.Unavailable(ShortcutAction.QuickOpen, Disconnected));
    }

    /// <summary>
    /// WP-39: Ctrl+N goes to the N-th open workspace from anywhere (a page like the settings too – it shows the explorer); a
    /// place without a workspace does nothing and says why. The nine switches are not in the palette.
    /// </summary>
    [Theory]
    [InlineData(1, 1, null)]
    [InlineData(3, 2, "An Stelle 3 steht kein offener Workspace.")]
    [InlineData(9, 9, null)]
    public void A_workspace_key_needs_a_workspace_at_its_place_but_not_the_explorer(int position, int open, string? reason)
    {
        var action = ShortcutMap.SwitchWorkspace(position)!.Value;

        Assert.Equal(reason, ShellActions.Unavailable(action, Ready with { InExplorer = false, ActiveTab = null, WorkspacePlaces = open }));
        Assert.Equal("Keine Verbindung aktiv.", ShellActions.Unavailable(action, Disconnected));
        Assert.DoesNotContain(ShellActions.InPalette, d => d.Action == action);
    }

    [Fact]
    public void Tab_actions_need_the_explorer_and_a_tab()
    {
        Assert.Equal("Nur im Explorer.", ShellActions.Unavailable(ShortcutAction.CloseTab, Ready with { InExplorer = false }));
        Assert.Equal("Kein Tab offen.", ShellActions.Unavailable(ShortcutAction.Refresh, Ready with { ActiveTab = null }));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.PinTab, Ready));
    }

    [Fact]
    public void Running_a_script_needs_a_sql_tab()
    {
        Assert.Equal("Nur in einem SQL-Tab.", ShellActions.Unavailable(ShortcutAction.RunScript, Ready));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.RunScript, Ready with { ActiveTab = new SqlTab(Workspace, "SQL 1") }));
    }

    /// <summary>WP-70: a second tab of a table tab; the explorer lists tables and PL/SQL units, nothing else.</summary>
    [Fact]
    public void Duplicating_needs_a_table_tab_showing_in_the_explorer_a_table_or_plsql_tab()
    {
        var plSql = Ready with { ActiveTab = new PlSqlTab(Workspace, new PlSqlObjectSummary("APP", "PKG_KUNDE", PlSqlKind.Package, "VALID")) };
        var sql = Ready with { ActiveTab = new SqlTab(Workspace, "SQL 1") };

        Assert.Null(ShellActions.Unavailable(ShortcutAction.DuplicateTab, Ready));
        Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(ShortcutAction.DuplicateTab, plSql));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.RevealInExplorer, Ready));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.RevealInExplorer, plSql));
        Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(ShortcutAction.RevealInExplorer, sql));
    }

    [Fact]
    public void Writing_and_committing_need_a_writable_workspace()
    {
        var readOnly = Ready with { Writable = false };

        Assert.Equal("Der Workspace ist schreibgeschützt.", ShellActions.Unavailable(ShortcutAction.Flush, readOnly));
        Assert.Equal("Der Workspace ist schreibgeschützt.", ShellActions.Unavailable(ShortcutAction.Commit, readOnly));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.Flush, Ready));
    }

    [Fact]
    public void Back_forward_linq_and_the_previous_connection_need_their_target()
    {
        Assert.Equal("Kein FK-Sprung, von dem es zurückgeht.", ShellActions.Unavailable(ShortcutAction.Back, Ready));
        Assert.Equal("Nichts, wohin es vorwärtsgeht.", ShellActions.Unavailable(ShortcutAction.Forward, Ready));
        Assert.Equal("Kein C#-Projekt verknüpft.", ShellActions.Unavailable(ShortcutAction.NewLinq, Ready));
        Assert.Equal("Keine vorige Verbindung offen.", ShellActions.Unavailable(ShortcutAction.PreviousConnection, Ready));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.NewSql, Ready with { ActiveTab = null }));
    }

    /// <summary>Review 3.76.0 structure, A18: a global action without a command did nothing, silently.</summary>
    [Fact]
    public void Every_global_action_has_a_command_and_the_grids_own_have_none()
    {
        var global = ShortcutMap.Definitions.Where(d => d.Scope == ShortcutScope.Global).Select(d => d.Action);

        Assert.Equal(global.Order(), ShellActions.Known.Order());
        Assert.Throws<ArgumentOutOfRangeException>(() => ShellActions.Unavailable(ShortcutAction.UndoEdit, Ready));
    }

    /// <summary>Review of WP-38: the palette greys out what the active tab's view does not handle.</summary>
    [Fact]
    public void Tab_commands_only_where_the_tab_handles_them()
    {
        var plSql = Ready with { ActiveTab = new PlSqlTab(Workspace, new PlSqlObjectSummary("APP", "PKG_KUNDE", PlSqlKind.Package, "VALID")) };
        var newTable = Ready with { ActiveTab = new NewTableTab(Workspace, "APP") };
        var linq = Ready with { ActiveTab = new LinqTab(Workspace, "LINQ 1") };

        Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(ShortcutAction.ApplyFilters, plSql));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.Refresh, plSql));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.FindColumn, plSql));
        Assert.All(
            [ShortcutAction.ApplyFilters, ShortcutAction.Refresh, ShortcutAction.FindColumn],
            a => Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(a, newTable)));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.ApplyFilters, linq));
        Assert.Null(ShellActions.Unavailable(ShortcutAction.CloseTab, newTable));
    }

    /// <summary>
    /// small-ddl-search: Ctrl+F did nothing, silently, in the views of a table without a search (constraints, indexes …);
    /// it finds in the data, the columns and the DDL, and in a PL/SQL tab in its source only.
    /// </summary>
    [Fact]
    public void Find_only_in_the_views_that_have_something_to_find()
    {
        foreach (var mode in Enum.GetValues<TabMode>())
        {
            var tab = new TableTab(Workspace, new TableSummary("APP", "KUNDEN", TableKind.Table)) { Mode = mode };
            var expected = mode is TabMode.Data or TabMode.Structure or TabMode.Ddl ? null : "Nicht in diesem Tab.";
            Assert.Equal(expected, ShellActions.Unavailable(ShortcutAction.FindColumn, Ready with { ActiveTab = tab }));
            Assert.Null(ShellActions.Unavailable(ShortcutAction.Refresh, Ready with { ActiveTab = tab }));
        }

        foreach (var view in Enum.GetValues<PlSqlView>())
        {
            var tab = new PlSqlTab(Workspace, new PlSqlObjectSummary("APP", "PKG_KUNDE", PlSqlKind.Package, "VALID")) { View = view };
            var expected = view is PlSqlView.Source or PlSqlView.Body ? null : "Nicht in diesem Tab.";
            Assert.Equal(expected, ShellActions.Unavailable(ShortcutAction.FindColumn, Ready with { ActiveTab = tab }));
            Assert.Null(ShellActions.Unavailable(ShortcutAction.Refresh, Ready with { ActiveTab = tab }));
        }
    }

    /// <summary>WP-60, E2E: F5 reads a record diagram again; it has no filters and no columns to find.</summary>
    [Fact]
    public void A_record_diagram_reloads_with_f5_only()
    {
        var kunden = new TableSummary("APP", "KUNDEN", TableKind.Table);
        var records = Ready with { ActiveTab = new RecordTab(Workspace, kunden, new RecordDiagramState(kunden.Ref, rowIds: false, [["1"]], steps: null)) };

        Assert.Null(ShellActions.Unavailable(ShortcutAction.Refresh, records));
        Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(ShortcutAction.ApplyFilters, records));
        Assert.Equal("Nicht in diesem Tab.", ShellActions.Unavailable(ShortcutAction.FindColumn, records));
    }
}
