using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>Tab operations act on the workspace a tab belongs to, also in a connection in the background (WP-24).</summary>
public sealed class ShellStateTabsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>
    /// Review 3.84.0 saved-state, GS11: one tab without its table (a file edited by hand) took every workspace of the connection with it.
    /// </summary>
    [Fact]
    public async Task A_tab_set_to_nothing_by_hand_leaves_the_others()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        TabState[] tabs =
        [
            new(null!, TabMode.Data, [], [], []),
            TabState.OfPlSql(new PlSqlTabState(null!, null!, PlSqlKind.Package, PlSqlView.Source)),
            TabState.OfLinq(new LinqTabState(null!, null!, null!)),
            TabState.OfSql(new SqlTabState(null!, "SELECT 1 FROM dual", [])),
        ];
        var workspace = new Workspace(Guid.NewGuid(), scope.Id, "Hand") { Tabs = tabs, ActiveTabIndex = 3 }.Normalized();

        _app.Shell.SyncWorkspaces(scope.Id, [workspace], workspace.Id, scope.Active.Schema!);

        var restored = Assert.Single(_app.Shell.AllWorkspaces);
        Assert.Equal("", Assert.IsType<LinqTab>(restored.Tabs[0]).Code);
        Assert.Equal("SELECT 1 FROM dual", Assert.IsType<SqlTab>(restored.ActiveTab).Text);
        Assert.Equal(2, restored.Tabs.Count);
    }

    [Fact]
    public async Task Schema_refresh_of_one_connection_leaves_the_tabs_of_another_alone()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var testTab = AddTab(test, TestApp.Kunden);
        var devTab = AddTab(dev, TestApp.Kunden);

        // Dev's refreshed schema no longer has KUNDEN.
        _app.Shell.RemoveVanishedTabs(dev.Id, Gone());

        Assert.DoesNotContain(devTab, _app.WorkspaceOf(dev).Tabs);
        Assert.Contains(testTab, _app.WorkspaceOf(test).Tabs);
    }

    /// <summary>WP-83: the DDL proposal of the schema comparison runs in a connection's active workspace, also one in the background.</summary>
    [Fact]
    public async Task The_active_workspace_of_a_connection_is_known_also_in_the_background()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));

        Assert.Same(_app.WorkspaceOf(test), _app.Shell.ActiveWorkspaceOf(test.Id)); // in the background
        Assert.Same(_app.Shell.ActiveWorkspace, _app.Shell.ActiveWorkspaceOf(dev.Id)); // shown
        Assert.Null(_app.Shell.ActiveWorkspaceOf(Guid.NewGuid()));

        _app.Shell.ClearWorkspaces(test.Id);
        Assert.Null(_app.Shell.ActiveWorkspaceOf(test.Id));
    }

    /// <summary>
    /// Review 3.76.0 structure, B5: the designer opens the table it created after the DDL ran – by then the user may show
    /// another connection; the tab belongs to the designer's workspace, on its columns. A8: a click opens in the workspace it
    /// names as well (<paramref name="click"/>), never in the one shown.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_table_opened_in_a_workspace_lands_there_in_the_asked_view_also_in_the_background(bool click)
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev")); // shown
        var background = _app.WorkspaceOf(test);

        var tab = click
            ? _app.Shell.OpenTable(background.WorkspaceId, TestApp.Kunden, TabMode.Structure)
            : _app.Shell.OpenTableIn(background.WorkspaceId, TestApp.Kunden, TabMode.Structure);

        Assert.NotNull(tab);
        Assert.Contains(tab, background.Tabs);
        Assert.DoesNotContain(tab, _app.WorkspaceOf(dev).Tabs);
        Assert.Equal(TabMode.Structure, tab.Mode);
        Assert.Same(tab, _app.Shell.OpenTableIn(background.WorkspaceId, TestApp.Kunden, TabMode.Structure));
    }

    /// <summary>
    /// Review 3.40.0, A17: a script for a connection whose password was cancelled, which failed or which the user left kept
    /// waiting – and opened hours later when the user connected by hand. Links already behaved so (review of WP-37).
    /// </summary>
    [Fact]
    public async Task A_waiting_script_is_dropped_like_a_waiting_link()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));

        _app.Shell.OpenSqlIn(test.Id, "SELECT 1 FROM dual");
        _app.Shell.RequestPassword(test.Profile!, returnTo: null);
        _app.Shell.CancelPassword();
        _app.Shell.OpenSqlIn(dev.Id, "SELECT 2 FROM dual"); // shown: opens at once
        _app.Shell.OpenSqlIn(test.Id, "SELECT 3 FROM dual");
        _app.Shell.ReportConnectionFailure(test.Id, new ConnectionError("ORA-12170: TNS:Connect timeout occurred", "ORA-12170"));
        _app.Shell.ShowConnection(test.Id);

        Assert.Empty(_app.WorkspaceOf(test).Tabs.OfType<SqlTab>());
        Assert.Equal(["SELECT 2 FROM dual"], _app.WorkspaceOf(dev).Tabs.OfType<SqlTab>().Select(t => t.Text));
    }

    /// <summary>Review 3.40.0, A5: a refresh closed a tab whose table was gone without a word about its changes.</summary>
    [Fact]
    public async Task A_tab_with_changes_stays_when_its_table_is_gone()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);

        _app.Shell.RemoveVanishedTabs(scope.Id, Gone());

        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>
    /// Review 3.40.0, A5: a table of another schema that no synonym reaches (opened by an FK jump) is never in the cache –
    /// every DDL and schema refresh closed its tab.
    /// </summary>
    [Fact]
    public async Task A_tab_on_a_table_of_another_schema_stays_after_a_refresh()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var foreign = AddTab(scope, new TableSummary("STAMMDATEN", "LAENDER", TableKind.Table));

        _app.Shell.RemoveVanishedTabs(scope.Id, Gone());

        Assert.Contains(foreign, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>Review 3.40.0, A5: such a tab was dropped on every start; a gone table of the browsed schema still is.</summary>
    [Fact]
    public async Task A_saved_tab_on_a_table_of_another_schema_is_restored_by_name()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert")
        {
            Tabs =
            [
                new TabState(new TableRef("STAMMDATEN", "LAENDER"), TabMode.Data, [], [], []),
                new TabState(new TableRef(TestApp.Kunden.Owner, "GELOESCHT"), TabMode.Data, [], [], []),
                new TabState(LinqTabState.NoTable, TabMode.Data, [], [], []), // a kind of tab a newer version saved: no table without a name
            ],
        };

        _app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, scope.Active.Schema!);

        var restored = _app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id);
        Assert.Equal([new TableRef("STAMMDATEN", "LAENDER")], restored.Tabs.OfType<TableTab>().Select(t => t.Table.Ref));
    }

    /// <summary>The browsed schema (APP_USER, as TestApp's tables) after a refresh, without any table.</summary>
    private static SchemaCache Gone() => new(Substitute.For<ISchemaReader>(), TestApp.Kunden.Owner);

    /// <summary>Review of WP-38: the quick open shows the tab chosen, also when an FK jump opened a second one of the table.</summary>
    [Fact]
    public async Task Showing_a_tab_shows_that_one_of_two_of_the_same_table()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var first = _app.Shell.OpenTable(TestApp.Kunden)!;
        var second = _app.Shell.OpenFiltered(TestApp.Kunden, [])!;
        _app.Shell.ActivateTab(first);
        _app.Shell.ShowSettings();

        _app.Shell.ShowTab(second);

        Assert.Same(second, _app.Shell.ActiveTab);
        Assert.Equal(ShellPage.Explorer, _app.Shell.Page);
    }

    /// <summary>
    /// WP-70: the copy sits right after the tab it came from (not after the active one) and takes what the grid applied –
    /// rows still being edited stay with the source.
    /// </summary>
    [Fact]
    public async Task A_duplicate_follows_its_tab_with_the_applied_filters_sort_and_view()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var source = _app.Shell.OpenTable(TestApp.Kunden)!;
        var applied = new[] { FilterCondition.Of("NAME", FilterOperator.Contains, "Meier") };
        (source.AppliedFilters, source.Sorts, source.Mode) = (applied, [new SortSpec("NAME", true)], TabMode.Structure);
        source.Preset = Guid.NewGuid();
        source.SetFilterRows([.. applied, FilterCondition.Of("ORT", FilterOperator.Equals, "Kiel")]);
        source.RowsDeferred = true;
        var sql = _app.Shell.OpenSql()!;

        var copy = _app.Shell.DuplicateTab(source)!;

        Assert.Equal([source, copy, sql], _app.Shell.Tabs.ToList<WorkspaceTab>());
        Assert.Same(copy, _app.Shell.ActiveTab);
        Assert.Equal(applied, copy.AppliedFilters);
        Assert.Equal(["NAME"], copy.FilterRows.Select(r => r.Column));
        Assert.Equal(source.Sorts, copy.Sorts);
        Assert.Equal(TabMode.Structure, copy.Mode);
        Assert.Equal(source.Preset, copy.Preset); // review of WP-70: the filter bar names the preset
        Assert.False(copy.Pinned);
        Assert.True(copy.RowsDeferred); // the copy of a tab that has not read its rows does not read them either
    }

    /// <summary>
    /// Setting "Filter starts with" (WP-79, decision of the user): a tab without a filter starts with a SQL condition, an FK jump
    /// brings filter rows and opens in the filter bar; a duplicate takes the applied condition.
    /// </summary>
    [Fact]
    public async Task A_new_tab_without_a_filter_starts_with_a_condition_if_the_setting_says_so()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.Settings.UpdateAsync(s => s with { FilterStart = FilterStart.SqlCondition }, TestContext.Current.CancellationToken);

        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.Equal(new SqlConditionState(""), tab.SqlCondition);

        var jump = _app.Shell.OpenFiltered(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")])!;
        Assert.False(jump.SqlMode);

        tab.EditCondition("ID > 3");
        tab.ApplyCondition();
        tab.EditCondition("ID > 4"); // still being written: stays with the source
        var copy = _app.Shell.DuplicateTab(tab)!;
        Assert.Equal(new SqlConditionState("ID > 3", "ID > 3"), copy.SqlCondition);
    }

    /// <summary>
    /// Settings "View when opening" and "Load rows": a new tab starts as they say; a view asked for, an open tab and an FK
    /// jump do not follow them.
    /// </summary>
    [Fact]
    public async Task A_new_table_tab_opens_on_the_settings_view_and_waits_for_its_rows()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.Settings.UpdateAsync(s => s with { OpenView = TabMode.Ddl, LoadRows = RowLoadMode.OnRequest }, TestContext.Current.CancellationToken);

        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.Equal((TabMode.Ddl, true, true), (tab.Mode, tab.ViewFallsBack, tab.RowsDeferred));

        tab.Mode = TabMode.Indexes;
        Assert.Same(tab, _app.Shell.OpenTable(TestApp.Kunden));
        Assert.Equal((TabMode.Indexes, false), (tab.Mode, tab.ViewFallsBack)); // the open tab keeps its view

        var asked = _app.Shell.OpenTable(new TableSummary("APP_USER", "AUFTRAEGE", TableKind.Table), TabMode.Structure)!;
        Assert.Equal((TabMode.Structure, false), (asked.Mode, asked.ViewFallsBack));

        var jump = _app.Shell.OpenFiltered(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")])!;
        Assert.Equal((TabMode.Data, false), (jump.Mode, jump.RowsDeferred));
    }

    /// <summary>WP-73: a SQL tab opened now takes the focus (a restored one never sets it).</summary>
    [Fact]
    public async Task A_new_sql_tab_takes_the_focus()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));

        Assert.True(_app.Shell.OpenSql("SELECT 1 FROM dual;")!.FocusOnOpen);
    }

    /// <summary>WP-70: the explorer of the tab's connection takes the request; a table it does not list gets a notice instead.</summary>
    [Fact]
    public async Task Show_in_explorer_asks_the_tabs_connection_or_names_a_table_it_does_not_list()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var listed = _app.Shell.OpenTable(TestApp.Kunden)!;
        var foreign = AddTab(scope, new TableSummary("STAMMDATEN", "LAENDER", TableKind.Table));

        Assert.False(_app.Shell.RevealInExplorer(foreign));
        Assert.Null(_app.Shell.Reveal);
        Assert.Equal("LAENDER steht nicht im Explorer: ein Objekt eines anderen Schemas ohne Synonym oder eines, das es nicht mehr gibt.", _app.Shell.Notice?.Text);

        _app.Shell.ActivateTab(foreign);
        Assert.True(_app.Shell.RevealInExplorer(listed));
        Assert.Same(listed, _app.Shell.ActiveTab);
        Assert.Equal(new ExplorerReveal(1, scope.Id, TestApp.Kunden.Ref, null), _app.Shell.Reveal);
        Assert.True(_app.Shell.RevealInExplorer(listed));
        Assert.Equal(2, _app.Shell.Reveal!.Id); // the same again scrolls again
    }

    private TableTab AddTab(ConnectionScope scope, TableSummary table)
    {
        var workspace = _app.WorkspaceOf(scope);
        var tab = new TableTab(workspace.WorkspaceId, table);
        workspace.Add(tab);
        return tab;
    }

    [Fact]
    public async Task Closing_a_tab_of_a_background_connection_closes_it()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var tab = _app.AddPendingWork(test);

        _app.Shell.CloseTab(tab);

        Assert.DoesNotContain(tab, _app.WorkspaceOf(test).Tabs);
    }

    /// <summary>WP-22: the DDL proposal of the schema comparison opens in the target connection once that one is shown.</summary>
    [Fact]
    public async Task A_script_for_another_connection_opens_there_once_it_is_shown()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev")); // shown now

        _app.Shell.OpenSqlIn(test.Id, "ALTER TABLE kunden ADD (fax VARCHAR2(30));\n");
        Assert.Empty(_app.WorkspaceOf(test).Tabs.OfType<SqlTab>());
        Assert.Empty(_app.WorkspaceOf(dev).Tabs.OfType<SqlTab>());

        _app.Shell.ShowConnection(test.Id);

        var tab = Assert.Single(_app.WorkspaceOf(test).Tabs.OfType<SqlTab>());
        Assert.Equal("ALTER TABLE kunden ADD (fax VARCHAR2(30));\n", tab.Text);
        Assert.Same(tab, _app.Shell.ActiveTab);
        _app.Shell.ShowConnection(dev.Id);
        _app.Shell.ShowConnection(test.Id);
        Assert.Single(_app.WorkspaceOf(test).Tabs.OfType<SqlTab>()); // opened once
    }

    /// <summary>
    /// New SQL and LINQ tabs take the first free number. Empty ones ("+ SQL", "+ LINQ") go to the end, beside the buttons
    /// (user feedback); one with a statement or code goes right after the tab it came from.
    /// </summary>
    [Fact]
    public async Task Empty_sql_and_linq_tabs_open_at_the_end_and_ones_with_content_after_the_active_tab()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));

        var first = _app.Shell.OpenSql()!;
        var linq = _app.Shell.OpenLinq()!;
        _app.Shell.ActivateTab(first);
        var second = _app.Shell.OpenSql()!;
        var linq2 = _app.Shell.OpenLinq()!;

        Assert.Equal(["SQL 1", "LINQ 1", "SQL 2", "LINQ 2"], new[] { first.Title, linq.Title, second.Title, linq2.Title });
        Assert.Equal([first, linq, second, linq2], _app.Shell.Tabs.ToList<WorkspaceTab>());
        Assert.Same(linq2, _app.Shell.ActiveTab);

        _app.Shell.ActivateTab(first);
        var statement = _app.Shell.OpenSql("SELECT 1 FROM dual;")!;
        _app.Shell.ActivateTab(first);
        var code = _app.Shell.OpenLinq("db.Kunden")!;

        Assert.Equal([first, code, statement, linq, second, linq2], _app.Shell.Tabs.ToList<WorkspaceTab>());
    }

    /// <summary>
    /// A click whose workspace is gone (closed in another window, the connection lost) opens nothing – and nothing in another workspace.
    /// </summary>
    [Fact]
    public async Task Without_its_workspace_no_way_to_open_a_tab_opens_one()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var gone = _app.WorkspaceOf(test).WorkspaceId;
        var closed = AddTab(test, TestApp.Kunden);
        var shell = _app.Shell;
        var root = new ScriptRoot(ScriptRootKind.Personal, "scripts");
        var script = new ScriptDocument(new ParsedScript(new ScriptHeader("Kunden", [], []), "SELECT 1 FROM dual", []), "HASH");
        var customer = new RowData(new RowKey.PrimaryKey([1m]), [1m]);
        var jump = FkNavigation.Incoming(_app.KundenDetails, customer,
            new ForeignKeyInfo("FK_AUFTRAG_KUNDE", new TableRef("APP_USER", "AUFTRAG"), ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared));
        var orders = new TableSummary("APP_USER", "AUFTRAG", TableKind.Table);
        shell.ClearWorkspaces(test.Id);

        // Ways that name their workspace.
        Assert.Null(shell.OpenTable(gone, TestApp.Kunden));
        Assert.Null(shell.OpenTableIn(gone, TestApp.Kunden));
        Assert.Null(shell.OpenModelDrift(gone, TestApp.Kunden, []));
        Assert.Null(shell.OpenScriptIn(gone, root, "a.sql", script));
        Assert.Null(shell.OpenScriptRun(gone, root, "a.sql", script, [], spread: null, run: false));
        Assert.Null(shell.OpenTimeTravel(gone, TestApp.Kunden, [], [], new TimeTravelState(4711, DateTimeOffset.UnixEpoch, "FREE")));
        Assert.Null(shell.OpenLinked(closed, orders, jump));
        Assert.False(shell.OpenLinkedWhereSet(closed, orders, jump));
        Assert.Null(shell.DuplicateTab(closed));
        Assert.Null(shell.ShowInOwnWindow(closed));
        Assert.False(shell.RevealInExplorer(closed));
        shell.CloseTab(closed);
        shell.CloseTabs(closed, [closed]);
        Assert.Empty(shell.Tabs); // Dev's workspace, shown

        // Ways that open where the user is: no workspace is left at all.
        shell.ClearWorkspaces(shell.ActiveWorkspace!.ConnectionId);
        WorkspaceTab?[] opened =
        [
            shell.OpenFiltered(TestApp.Kunden, []), shell.Jump(TestApp.Kunden, []), shell.OpenLinq(), shell.OpenSql(), shell.OpenSynonymList(),
            shell.OpenGrantList(), shell.OpenNewTable("APP_USER"), shell.OpenPlSql(TestApp.Rechnung), shell.OpenRecords(TestApp.Kunden, _app.KundenDetails, [customer]),
            shell.ReopenClosedTab(),
        ];
        Assert.All(opened, Assert.Null);
        Assert.Empty(shell.AllWorkspaces);
    }

    /// <summary>
    /// The change overview shows a row (WP-30): its tab becomes active and is told to go to the row – and a command of the window's keys goes
    /// to the active tab, only while the explorer shows it.
    /// </summary>
    [Fact]
    public async Task Commands_reach_the_tab_they_are_for()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var pending = _app.AddPendingWork(scope);
        var sql = _app.Shell.OpenSql()!;
        var commands = new List<(WorkspaceTab, TabCommand)>();
        _app.Shell.TabCommandRequested += (tab, command) => commands.Add((tab, command));
        var row = pending.Changes!.Changes.First();

        _app.Shell.ShowExplorer();
        _app.Shell.RequestTabCommand(TabCommand.Refresh);
        _app.Shell.ShowConnections();
        _app.Shell.RequestTabCommand(TabCommand.Refresh); // no tab to be seen
        _app.Shell.ShowExplorer(); // the overview stands beside the tabs
        _app.Shell.ShowRow(pending, row);

        Assert.Equal([(sql, TabCommand.Refresh), (pending, TabCommand.FocusRow)], commands);
        Assert.Same(row, pending.FocusRequest);
        Assert.Same(pending, _app.Shell.ActiveTab);
    }

    [Theory]
    [InlineData("  Umsatz je Monat ", "Umsatz je Monat")]
    [InlineData("   ", "SQL 1")]
    [InlineData(null, "SQL 1")]
    public async Task A_renamed_sql_tab_keeps_its_name_where_the_new_one_says_nothing(string? name, string expected)
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenSql()!;
        Assert.Equal("SQL 1", tab.Title);
        var changed = 0;
        _app.Shell.Changed += () => changed++;

        _app.Shell.RenameTab(tab, name);

        Assert.Equal(expected, tab.Title);
        Assert.Equal(expected == "SQL 1" ? 0 : 1, changed); // each change saves the workspace and draws the shell
    }

    /// <summary>"Drop synonym" in the list of a PL/SQL unit's synonyms (WP-89): the unit's tab opens on them, once, with the question.</summary>
    [Fact]
    public async Task Dropping_a_synonym_of_a_unit_is_asked_in_the_unit_s_tab()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var open = _app.Shell.OpenPlSql(TestApp.Rechnung)!;
        _app.Shell.OpenSql();
        var synonym = new SynonymInfo("PUBLIC", "RECHNUNG");

        _app.Shell.RequestSynonymDrop(TestApp.Rechnung, synonym);

        Assert.Same(open, _app.Shell.ActiveTab);
        Assert.Equal((PlSqlView.Synonyms, synonym), (open.View, open.DropRequested));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Deep review 3.86.0 schema-objects, part C: the dialog of the schema history goes with the connection shown: back there, it does not come up again unasked.</summary>
    [Fact]
    public async Task Showing_another_connection_closes_the_schema_history()
    {
        var first = await _app.OpenAsync(TestApp.Profile("A"));
        var second = await _app.OpenAsync(TestApp.Profile("B"));
        _app.Shell.OpenSchemaHistory(second.Id);

        _app.Shell.ShowConnection(first.Id);
        _app.Shell.ShowConnection(second.Id);

        Assert.Null(_app.Shell.SchemaHistoryOf);
    }
}
