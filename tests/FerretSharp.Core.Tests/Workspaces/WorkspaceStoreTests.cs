using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.Workspaces;

public sealed class WorkspaceStoreTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly string _directory;
    private readonly WorkspaceStore _store;
    private readonly Guid _connectionId = Guid.NewGuid();

    public WorkspaceStoreTests()
    {
        _directory = _folder.Combine("workspaces"); // created by the store
        _store = new WorkspaceStore(_directory);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Workspace Sample(string name = "Bug 3711") => new(Guid.NewGuid(), _connectionId, name)
    {
        Notes = "Kunde meldet doppelte Rechnung",
        Order = 2,
        LastActive = new DateTimeOffset(2026, 10, 1, 9, 30, 0, TimeSpan.Zero),
        ActiveTabIndex = 1,
        Tabs =
        [
            new TabState(new TableRef("APP", "KUNDEN"), TabMode.Data,
                [FilterCondition.Of("NAME", FilterOperator.Contains, "Müller"), new FilterCondition("ORT", FilterOperator.In, ["Köln", "Bonn"], Enabled: false) { Group = new FilterGroup(1, FilterGroupKind.None, Enabled: false) }],
                [FilterCondition.Of("NAME", FilterOperator.Contains, "Müller")],
                [new SortSpec("NAME", Descending: true)],
                FirstVisibleRow: 1200)
            {
                PinnedColumns = ["NAME", "ORT"],
                Form = new FormTabState(Open: true, Width: 520, HideEmpty: true),
                Detail = new DetailPaneState(LinkedKey, JumpDirection.Incoming, [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "4711")],
                    [new SortSpec("ID", Descending: true)], Open: false, Height: 240)
                {
                    FilterRows = [FilterCondition.Of("STATUS", FilterOperator.Equals, "OFFEN"), FilterCondition.Of("BETRAG", FilterOperator.Gt, "100")],
                    AppliedFilters = [FilterCondition.Of("STATUS", FilterOperator.Equals, "OFFEN")],
                },
            },
            new TabState(new TableRef("OTHER", "Quoted.Name"), TabMode.Structure, [], [], [])
            {
                OriginTab = 0, Pinned = true,
                Link = new TabLinkState(0, LinkedKey, JumpDirection.Incoming, [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "4711")], "k"),
            },
        ],
    };

    private static readonly ForeignKeyInfo LinkedKey =
        new("FK_X_KUNDE", new TableRef("OTHER", "Quoted.Name"), ["KUNDE_ID"], new TableRef("APP", "KUNDEN"), ["ID"], FkSource.ClrModel);

    [Fact]
    public async Task Round_trips_workspace_with_tabs_filters_and_sorts()
    {
        var workspace = Sample();

        await _store.SaveAsync(workspace, Ct);
        var loaded = Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces);

        Assert.Equal(
            (workspace.Id, workspace.ConnectionId, workspace.Name, workspace.Notes, workspace.Order, workspace.LastActive, workspace.ActiveTabIndex, workspace.IsOpen, workspace.IsPinned),
            (loaded.Id, loaded.ConnectionId, loaded.Name, loaded.Notes, loaded.Order, loaded.LastActive, loaded.ActiveTabIndex, loaded.IsOpen, loaded.IsPinned));
        Assert.Equal(2, loaded.Tabs.Count);
        var tab = loaded.Tabs[0];
        Assert.Equal(new TableRef("APP", "KUNDEN"), tab.Table);
        Assert.Equal(TabMode.Data, tab.Mode);
        Assert.Equal(1200, tab.FirstVisibleRow);
        Assert.Equal(["Köln", "Bonn"], tab.FilterRows[1].Values);
        Assert.False(tab.FilterRows[1].Enabled);
        Assert.Equal(FilterOperator.In, tab.FilterRows[1].Op);
        Assert.Equal(new FilterGroup(1, FilterGroupKind.None, Enabled: false), tab.FilterRows[1].Group);
        Assert.Null(tab.FilterRows[0].Group);
        Assert.Equal("Müller", Assert.Single(tab.AppliedFilters).Values[0]);
        Assert.Equal(new SortSpec("NAME", true), Assert.Single(tab.Sorts));
        Assert.Equal(["NAME", "ORT"], tab.PinnedColumns);
        Assert.Null(tab.OriginTab);
        Assert.False(tab.Pinned);
        Assert.True(loaded.Tabs[1].Pinned);
        Assert.Equal(0, loaded.Tabs[1].OriginTab);
        Assert.Equal(new TableRef("OTHER", "Quoted.Name"), loaded.Tabs[1].Table);
        Assert.Equal(TabMode.Structure, loaded.Tabs[1].Mode);
        Assert.Null(loaded.Tabs[1].FirstVisibleRow);
        Assert.Empty(loaded.Tabs[1].PinnedColumns);
        Assert.Equal(new FormTabState(true, 520, true), tab.Form);
        Assert.Null(loaded.Tabs[1].Form);
        Assert.Null(tab.Link);
        var link = loaded.Tabs[1].Link!; // WP-113
        Assert.True(link.IsValid);
        Assert.True(link.Link.Is(LinkedKey));
        Assert.Equal((0, JumpDirection.Incoming, "k", "4711"), (link.SourceTab, link.Direction, link.ResultSource, Assert.Single(link.Filters).Values[0]));
        var detail = tab.Detail!; // WP-114
        Assert.True(detail.Link.Is(LinkedKey));
        Assert.Equal((JumpDirection.Incoming, false, 240, "4711"), (detail.Direction, detail.Open, detail.Height, Assert.Single(detail.Filters).Values[0]));
        Assert.Equal(new SortSpec("ID", true), Assert.Single(detail.Sorts));
        Assert.Equal(["STATUS", "BETRAG"], detail.FilterRows.Select(f => f.Column)); // the pane's own filters (feat/detail-pane-filters)
        Assert.Equal("OFFEN", Assert.Single(detail.AppliedFilters).Values[0]);
        Assert.Null(loaded.Tabs[1].Detail);
    }

    /// <summary>WP-114: a detail pane changed into nonsense by hand is dropped; nulls in its lists and a bad height are left out.</summary>
    [Theory]
    [InlineData("""{ "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID", "X" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""", false)]
    [InlineData("null", false)]
    [InlineData("""{ "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""", true)]
    public async Task A_detail_pane_changed_by_hand_is_dropped_or_cleaned(string foreignKey, bool kept)
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Hand", "tabs": [
              { "table": { "owner": "APP", "name": "B" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [],
                "detail": { "foreignKey": {{foreignKey}}, "direction": "incoming", "sorts": null, "height": -5,
                  "filters": [ null, { "column": "B_ID", "op": "equals", "values": [ "7" ] } ] } } ] } }
            """, Ct);

        var detail = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs).Detail;

        if (!kept)
        {
            Assert.Null(detail);
            return;
        }

        Assert.NotNull(detail);
        Assert.Equal("7", Assert.Single(detail.Filters).Values[0]);
        Assert.Empty(detail.Sorts);
        Assert.Null(detail.Height);
        Assert.True(detail.Open);
        Assert.Empty(detail.FilterRows); // a file without the pane's own filters (before feat/detail-pane-filters)
        Assert.Empty(detail.AppliedFilters);
    }

    /// <summary>WP-113: a link changed into nonsense by hand cannot come back – its conditions stay for the tab's own filter rows.</summary>
    [Theory]
    [InlineData("""{ "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": null, "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""")]
    [InlineData("""{ "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID", "X" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""")]
    [InlineData("""{ "name": null, "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""")]
    [InlineData("null")]
    public async Task A_link_changed_by_hand_into_nonsense_keeps_only_its_conditions(string foreignKey)
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Hand", "tabs": [
              { "table": { "owner": "APP", "name": "B" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [],
                "link": { "sourceTab": 1, "foreignKey": {{foreignKey}}, "direction": "outgoing",
                  "filters": [ null, { "column": "ID", "op": "equals", "values": [ "7" ] } ] } } ] } }
            """, Ct);

        var link = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs).Link!;

        Assert.False(link.IsValid);
        Assert.Equal("7", Assert.Single(link.Filters).Values[0]);
    }

    [Fact]
    public async Task Sql_tabs_keep_script_typed_variables_and_editor_height()
    {
        // WP-77: the link to a script file – root and relative path, never the absolute one – with the header as read.
        var link = new FerretSharp.Core.Scripts.ScriptLink(FerretSharp.Core.Scripts.ScriptRootKind.Group, "ERP", "Orders/Open.sql", "AB12", "CD34",
            new FerretSharp.Core.Scripts.ScriptHeader("Open orders", [new("id", SqlVariableType.Number)], ["-- @connections all"]));
        var workspace = Sample() with
        {
            Tabs =
            [
                TabState.OfSql(new SqlTabState("SQL 1", "SELECT * FROM kunden WHERE id = :id;\n\nSELECT 1 FROM dual",
                    [new SqlVariable("id", SqlVariableType.Number, "4711"), new SqlVariable("von", SqlVariableType.Date, "01.10.2026")], EditorHeight: 420) { Script = link }),
            ],
        };

        await _store.SaveAsync(workspace, Ct);
        var sql = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs).Sql;

        Assert.NotNull(sql);
        Assert.Equal(("SQL 1", "SELECT * FROM kunden WHERE id = :id;\n\nSELECT 1 FROM dual", (int?)420), (sql.Title, sql.Text, sql.EditorHeight));
        Assert.Equal(workspace.Tabs[0].Sql!.Variables, sql.Variables);
        Assert.Equal((link.Root, link.Group, link.Path, link.FileHash, link.SavedHash), (sql.Script!.Root, sql.Script.Group, sql.Script.Path, sql.Script.FileHash, sql.Script.SavedHash));
        Assert.True(sql.Script.Header.SameAs(link.Header));
    }

    [Fact]
    public async Task PlSql_tabs_keep_unit_and_view()
    {
        var workspace = Sample() with { Tabs = [TabState.OfPlSql(new PlSqlTabState("APP", "PKG_RECHNUNG", PlSqlKind.Package, PlSqlView.Body))] };

        await _store.SaveAsync(workspace, Ct);
        var file = await File.ReadAllTextAsync(Directory.GetFiles(_directory).Single(), Ct);
        var tab = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs);

        Assert.Equal(new PlSqlTabState("APP", "PKG_RECHNUNG", PlSqlKind.Package, PlSqlView.Body), tab.PlSql);
        Assert.Equal(LinqTabState.NoTable, tab.Table);
        Assert.Contains("\"kind\": \"package\"", file, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ref\"", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tabs_saved_before_column_pinning_load_without_pinned_columns()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Alt",
              "tabs": [ { "table": { "owner": "APP", "name": "KUNDEN" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [] } ] } }
            """, Ct);

        var tab = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs);

        Assert.Equal(new TableRef("APP", "KUNDEN"), tab.Table);
        Assert.Empty(tab.PinnedColumns);
        Assert.Null(tab.OriginTab);
        Assert.Null(tab.Form);
    }

    [Fact]
    public async Task Writes_one_file_per_workspace_without_leftover_temp_files()
    {
        var workspace = Sample();

        await _store.SaveAsync(workspace, Ct);
        await _store.SaveAsync(workspace with { Name = "Renamed" }, Ct);

        Assert.Equal([workspace.Id + ".json"], Directory.GetFiles(_directory).Select(Path.GetFileName));
        var json = await File.ReadAllTextAsync(Path.Combine(_directory, workspace.Id + ".json"), Ct);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("Renamed", json);
    }

    [Fact]
    public async Task Load_returns_only_workspaces_of_the_connection()
    {
        await _store.SaveAsync(Sample("Mine"), Ct);
        await _store.SaveAsync(new Workspace(Guid.NewGuid(), Guid.NewGuid(), "Other connection"), Ct);

        var result = await _store.LoadAsync(_connectionId, Ct);

        Assert.Equal("Mine", Assert.Single(result.Workspaces).Name);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task Missing_directory_means_no_workspaces()
    {
        var result = await _store.LoadAsync(_connectionId, Ct);

        Assert.Empty(result.Workspaces);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task Broken_and_newer_files_are_reported_skipped_and_left_untouched()
    {
        await _store.SaveAsync(Sample("Good"), Ct);
        var broken = Path.Combine(_directory, Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(broken, "{ not json", Ct);
        var newer = Path.Combine(_directory, Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(newer, $$"""{ "version": 99, "workspace": { "id": "{{Guid.NewGuid()}}", "connectionId": "{{_connectionId}}", "name": "x" } }""", Ct);

        var result = await _store.LoadAsync(_connectionId, Ct);

        Assert.Equal("Good", Assert.Single(result.Workspaces).Name);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Contains("kein gültiges Workspace-JSON"));
        Assert.Contains(result.Errors, e => e.Contains("neueren FerretSharp-Version"));
        Assert.Equal("{ not json", await File.ReadAllTextAsync(broken, Ct));
    }

    /// <summary>R5b (review 3.31.0, B2): lists set to null by hand loaded as null and failed the restore of the tabs.</summary>
    [Fact]
    public async Task Lists_set_to_null_by_hand_are_empty()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Hand", "notes": null, "tabs": [ null,
              { "table": { "owner": "APP", "name": "KUNDEN" }, "mode": "data", "filterRows": null, "appliedFilters": [ null ], "sorts": null, "pinnedColumns": null,
                "resultPins": [ null, { "name": null }, { "name": "ID", "occurrence": -1 }, { "name": "ID", "occurrence": 1 } ],
                "sql": { "title": "SQL 1", "text": null, "variables": null } } ] } }
            """, Ct);

        var workspace = Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces);

        var tab = Assert.Single(workspace.Tabs);
        Assert.Equal("", workspace.Notes);
        Assert.Equal((0, 0, 0, 0, 0, ""), (tab.FilterRows.Count, tab.AppliedFilters.Count, tab.Sorts.Count, tab.PinnedColumns.Count, tab.Sql!.Variables.Count, tab.Sql.Text));
        Assert.Equal([new ResultColumnPin("ID", 1)], tab.ResultPins); // WP-73: what cannot be a pin is left out
    }

    /// <summary>
    /// The conditions of a link or a detail pane are its fixed part: a group given to them by hand made them part of an OR with the
    /// tab's own rows, switched off they were left out – rows of other parents until the focus moved. A condition that has to be
    /// repaired has no meaning left to follow: the link ends, and an operator FerretSharp does not know stays switched off.
    /// </summary>
    [Theory]
    [InlineData("""{ "column": "B_ID", "op": "equals", "values": [ "7" ], "group": { "id": 1, "kind": "any" } }""", true, true)]
    [InlineData("""{ "column": "B_ID", "op": "equals", "values": [ "7" ], "group": { "id": 1, "kind": 7 } }""", true, true)]
    [InlineData("""{ "column": "B_ID", "op": "equals", "values": [ "7" ], "enabled": false }""", true, true)]
    [InlineData("""{ "column": "B_ID", "op": 99, "values": [ "7" ] }""", false, false)]
    [InlineData("""{ "column": "B_ID", "op": "equals", "values": [ null ] }""", false, true)]
    [InlineData("""{ "column": "", "op": "isNotNull", "values": [], "relation": { "match": "has", "steps": [ { "table": "C", "toChild": true, "fromColumns": [ "ID" ], "toColumns": [ "B_ID" ] } ], "conditions": [] } }""", false, true)]
    [InlineData("null", false, true)] // nothing left to read by: every row
    public async Task A_links_conditions_always_apply_or_the_link_ends(string condition, bool kept, bool enabled)
    {
        const string key = """{ "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" }""";
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Hand", "tabs": [
              { "table": { "owner": "APP", "name": "A" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [],
                "link": { "sourceTab": 1, "foreignKey": {{key}}, "direction": "incoming", "filters": [ {{condition}} ] },
                "detail": { "foreignKey": {{key}}, "direction": "incoming", "sorts": [], "filters": [ {{condition}} ] } } ] } }
            """, Ct);

        var tab = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs);

        Assert.Equal((kept, kept), (tab.Link!.IsValid, tab.Detail is not null));
        foreach (var read in tab.Link.Filters.Concat(tab.Detail?.Filters ?? []))
        {
            Assert.Equal((null, enabled), (read.Group, read.Enabled));
        }
    }

    /// <summary>
    /// Code review WP-113: a condition edited by hand into nonsense threw – the query indexed <c>Values[0]</c>, a linked tab's
    /// comparison of rows ran into null. Wherever a workspace keeps conditions, no row is lost: a missing column or value
    /// becomes empty (the filter bar names the error), an operator or group kind FerretSharp does not know becomes a known
    /// one and comes disabled. A sort entry without column is left out (a link from the tab threw on it).
    /// </summary>
    [Fact]
    public async Task Conditions_broken_by_hand_are_repaired_and_unknown_meanings_come_disabled()
    {
        const string broken = """
            [ null, { "column": null, "op": "equals", "values": [ "1" ] }, { "column": "A", "op": 99, "values": [ "1" ] },
              { "column": "B", "op": "equals", "values": [ "1" ], "group": { "id": 1, "kind": 7 } },
              { "column": "C", "op": "equals", "values": null }, { "column": "D", "op": "between", "values": [ "1", null ], "enabled": false } ]
            """;
        const string sorts = """[ null, { "column": null, "descending": false }, { "column": "", "descending": false }, { "column": "C", "descending": true } ]""";
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Hand",
              "dataDiff": { "scn": 5, "startedAt": "2026-12-09T10:00:00Z", "entries": [ { "table": { "owner": "APP", "name": "B" }, "filters": {{broken}} } ] },
              "tabs": [
              { "table": { "owner": "APP", "name": "B" }, "mode": "data", "filterRows": {{broken}}, "appliedFilters": {{broken}}, "sorts": {{sorts}},
                "detail": { "foreignKey": { "name": "FK", "from": { "owner": "APP", "name": "A" }, "fromColumns": [ "B_ID" ], "to": { "owner": "APP", "name": "B" }, "toColumns": [ "ID" ], "source": "declared" },
                  "direction": "incoming", "sorts": {{sorts}}, "filters": [], "filterRows": {{broken}}, "appliedFilters": {{broken}} },
                "design": { "nodes": [ { "path": [], "sorts": {{sorts}},
                  "filters": [ { "condition": { "column": null, "op": "equals", "values": [] } }, { "condition": { "column": "C", "op": 99, "values": null } } ] } ] } } ] } }
            """, Ct);

        var workspace = Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces);

        var tab = Assert.Single(workspace.Tabs);
        IReadOnlyList<FilterCondition>[] lists = [tab.FilterRows, tab.AppliedFilters, tab.Detail!.FilterRows, tab.Detail.AppliedFilters, Assert.Single(workspace.DataDiff!.Entries).Filters];
        foreach (var conditions in lists)
        {
            Assert.Equal(["", "A", "B", "C", "D"], conditions.Select(c => c.Column));
            Assert.True(conditions[0].Enabled); // no column: the bar names the error, the user picks one
            Assert.Equal(["1"], conditions[0].Values);
            Assert.Equal(conditions[1] with { Op = FilterOperator.Equals, Enabled = false }, conditions[1]); // operator 99
            Assert.Equal(new FilterGroup(1, FilterGroupKind.Any, Enabled: false), conditions[2].Group); // group kind 7
            Assert.True(conditions[2].Enabled);
            Assert.Empty(conditions[3].Values);
            Assert.Equal(["1", ""], conditions[4].Values);
            Assert.True(FilterCondition.Same(conditions, conditions)); // the linked tab's comparison threw
        }

        Assert.Equal([new SortSpec("C", true)], tab.Sorts);
        Assert.Equal([new SortSpec("C", true)], tab.Detail.Sorts);
        var columns = new[] { "C", "D" }.Select(n => new ColumnInfo(n, "NUMBER", null, false, 10, 0, true, false, null, 1)).ToList();
        var table = new TableDetails(new TableSummary("APP", "B", TableKind.Table), columns, [], [], IsIndexOrganized: false);
        var errors = QueryBuilder.Validate(table, tab.AppliedFilters);
        Assert.Equal([0, 3], errors.Keys); // errors for the enabled rows, no exception
        Assert.Equal(QueryText.FilterColumnMissing, errors[0]);
        var node = Assert.Single(tab.Design!.Nodes);
        Assert.Equal([new SortSpec("C", true)], node.Sorts);
        Assert.Equal(["", "C"], node.Filters.Select(f => f.Condition.Column));
        Assert.False(node.Filters[1].Condition.Enabled);
        Assert.Empty(node.Filters[1].Condition.Values);
    }

    /// <summary>WP-62: a record diagram saved before the levels goes one level, as it did; a depth set by hand stays in range.</summary>
    [Fact]
    public async Task Record_tabs_saved_before_the_levels_go_one_level()
    {
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(_directory, id + ".json"), $$"""
            { "version": 1, "workspace": { "id": "{{id}}", "connectionId": "{{_connectionId}}", "name": "Alt", "tabs": [
              { "table": { "owner": "", "name": "" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [],
                "records": { "owner": "APP", "name": "KUNDE", "rowIds": false, "keys": [ [ "1" ] ],
                  "steps": [ { "kind": "expand", "nodes": [ "r:APP.KUNDE:1" ], "side": "children" },
                             { "kind": "expand", "nodes": [ "r:APP.KUNDE:1" ], "side": "parents", "depth": 99 } ] } },
              { "table": { "owner": "", "name": "" }, "mode": "data", "filterRows": [], "appliedFilters": [], "sorts": [],
                "records": { "owner": "APP", "name": "KUNDE", "rowIds": false, "keys": [ [ "1" ] ], "steps": [], "depth": 0 } } ] } }
            """, Ct);

        var tabs = Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs;

        var records = tabs[0].Records!;
        Assert.Equal(1, records.Depth);
        Assert.Equal([1, RecordDiagram.MaxDepth], records.Steps.Select(s => s.Depth));
        Assert.Equal(1, tabs[1].Records!.Depth);
    }

    [Fact]
    public async Task Record_tabs_keep_their_depth_and_that_of_each_step()
    {
        var steps = new[] { new RecordStep(RecordStepKind.Expand, ["r:APP.KUNDE:1"], DiagramSide.Children, Depth: 3) };
        var workspace = Sample() with { Tabs = [TabState.OfRecords(new RecordTabState("APP", "KUNDE", false, [["1"]], steps, Depth: 3))] };

        await _store.SaveAsync(workspace, Ct);
        var records = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs).Records!;

        Assert.Equal(3, records.Depth);
        Assert.Equal(3, Assert.Single(records.Steps).Depth);
    }

    [Fact]
    public async Task A_query_built_in_the_diagram_is_kept_with_its_tab()
    {
        var position = new QueryStep("APP\0POSITION\0FK_POSITION_AUFTRAG\0Declared", true);
        var design = QueryDesignState.Empty.Add([], position).Update([position], n => n with
        {
            Columns = [new QueryColumn("MENGE", "ErsteMenge")],
            Filters = [new QueryFilter(FilterCondition.Of("MENGE", FilterOperator.Gt, "0") with { Group = new FilterGroup(1, FilterGroupKind.Any) }, "mindestens")],
            Sorts = [new SortSpec("POS_NR", true)],
        }) with { Active = true };
        var workspace = Sample() with { Tabs = [new TabState(new TableRef("APP", "AUFTRAG"), TabMode.Relations, [], [], []) { Design = design }] };

        await _store.SaveAsync(workspace, Ct);
        var loaded = Assert.Single(Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Tabs).Design!;

        Assert.True(loaded.Active);
        Assert.Equal([[], [position]], loaded.Nodes.Select(n => n.Path));
        var node = loaded.Nodes[1];
        Assert.Equal(design.Nodes[1].Columns, node.Columns);
        var filter = Assert.Single(node.Filters);
        Assert.Equal("mindestens", filter.Parameter);
        Assert.Equal(["0"], filter.Condition.Values);
        Assert.Equal(new FilterGroup(1, FilterGroupKind.Any), filter.Condition.Group);
        Assert.Equal(design.Nodes[1].Sorts, node.Sorts);
    }

    /// <summary>R5b: a newer file whose shape this version cannot read was reported as broken; now as newer, for its own connection only.</summary>
    [Fact]
    public async Task A_newer_file_with_an_unknown_shape_is_newer()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, Guid.NewGuid() + ".json"),
            $$"""{ "version": 2, "workspace": { "id": "{{Guid.NewGuid()}}", "connectionId": "{{_connectionId}}", "name": "x", "tabs": 42 } }""", Ct);

        Assert.Contains("neueren FerretSharp-Version", Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Errors));
        Assert.Empty((await _store.LoadAsync(Guid.NewGuid(), Ct)).Errors);
    }

    /// <summary>Review 3.31.0, A41: a broken or newer file of one connection was reported when connecting to every other one.</summary>
    [Fact]
    public async Task Files_of_another_connection_are_not_reported()
    {
        var other = Guid.NewGuid();
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, Guid.NewGuid() + ".json"),
            $$"""{ "version": 1, "workspace": { "id": "{{Guid.NewGuid()}}", "connectionId": "{{other}}", "name": "x", "tabs": [ kaputt""", Ct);
        await File.WriteAllTextAsync(Path.Combine(_directory, Guid.NewGuid() + ".json"),
            $$"""{ "version": 99, "workspace": { "id": "{{Guid.NewGuid()}}", "connectionId": "{{other}}", "name": "y" } }""", Ct);

        Assert.Empty((await _store.LoadAsync(_connectionId, Ct)).Errors);
        Assert.Equal(2, (await _store.LoadAsync(other, Ct)).Errors.Count);
    }

    [Fact]
    public async Task Delete_removes_the_file()
    {
        var workspace = Sample();
        await _store.SaveAsync(workspace, Ct);

        await _store.DeleteAsync(workspace.Id, Ct);

        Assert.Empty((await _store.LoadAsync(_connectionId, Ct)).Workspaces);
    }

    [Fact]
    public async Task Delete_for_connection_keeps_other_connections_and_broken_files()
    {
        var other = new Workspace(Guid.NewGuid(), Guid.NewGuid(), "Other connection");
        await _store.SaveAsync(Sample("A"), Ct);
        await _store.SaveAsync(Sample("B"), Ct);
        await _store.SaveAsync(other, Ct);
        var broken = Path.Combine(_directory, Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(broken, "{ not json", Ct);

        await _store.DeleteForConnectionAsync(_connectionId, Ct);

        Assert.Empty((await _store.LoadAsync(_connectionId, Ct)).Workspaces);
        Assert.Single((await _store.LoadAsync(other.ConnectionId, Ct)).Workspaces);
        Assert.True(File.Exists(broken));
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS7: the first file another program held kept all others; what stays is named, also one of a newer
    /// version.
    /// </summary>
    [Fact]
    public async Task Deleting_for_a_connection_goes_on_past_a_file_it_cannot_remove()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("An open file can be deleted elsewhere.");
        }

        var workspaces = new[] { Sample("A"), Sample("B"), Sample("C") };
        foreach (var workspace in workspaces)
        {
            await _store.SaveAsync(workspace, Ct);
        }

        var newer = Path.Combine(_directory, Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(newer, $$"""{ "version": 99, "workspace": { "connectionId": "{{_connectionId}}" } }""", Ct);
        var held = Directory.EnumerateFiles(_directory).First(f => f != newer);
        IReadOnlyList<string> left;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read)) // readable, not to be deleted
        {
            left = await _store.DeleteForConnectionAsync(_connectionId, Ct);
        }

        Assert.Equal(new[] { held, newer }.Order(), left.Order());
        Assert.Equal(2, Directory.EnumerateFiles(_directory).Count());
    }

    /// <summary>Review 3.84.0 saved-state, GS5: a file a backup held for a moment left its workspace out until the next connect.</summary>
    [Fact]
    public async Task A_file_held_for_a_moment_is_read_once_it_is_free()
    {
        var workspace = Sample("A");
        await _store.SaveAsync(workspace, Ct);
        var held = new FileStream(Path.Combine(_directory, workspace.Id + ".json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var loading = _store.LoadAsync(_connectionId, Ct);
        await Task.Delay(50, Ct);
        Assert.False(loading.IsCompleted);
        await held.DisposeAsync();
        var result = await loading;

        Assert.Equal("A", Assert.Single(result.Workspaces).Name);
        Assert.Empty(result.Errors);
    }

    /// <summary>
    /// Code review of R28, 3: the pauses for a held file lay inside the gate all connections share, twice per connect – six of them
    /// took twelve seconds. Others go on meanwhile, opening a session ahead does not wait, and a file that stays held is waited for once.
    /// </summary>
    [Fact]
    public async Task A_file_that_stays_held_is_waited_for_once_and_holds_up_nobody_else()
    {
        var other = Sample("B");
        await _store.SaveAsync(other, Ct);
        var held = Path.Combine(_directory, Guid.NewGuid() + ".json");
        await File.WriteAllTextAsync(held, "{}", Ct);
        var pauses = 0;
        var paused = new TaskCompletionSource();
        _store.Pausing = () =>
        {
            Interlocked.Increment(ref pauses);
            paused.TrySetResult();
        };
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Single((await _store.LoadAsync(_connectionId, Ct, waitForHeld: false)).Errors);
            Assert.Equal(0, pauses);

            var loading = _store.LoadAsync(_connectionId, Ct);
            await paused.Task.WaitAsync(Wait.Limit, Ct);
            await _store.SaveAsync(other, Ct);
            Assert.False(loading.IsCompleted);
            Assert.Single((await loading).Errors);

            var before = pauses;
            Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Errors);
            Assert.Equal(before, pauses);
        }

        await _store.LoadAsync(_connectionId, Ct); // free again: held anew, it is waited for anew
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var before = pauses;
            await _store.LoadAsync(_connectionId, Ct);
            Assert.True(pauses > before);
        }
    }

    /// <summary>Code review of R28, 10: a file nobody can open belonged to no one – neither deleted nor named.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_for_a_connection_names_a_file_held_by_another_program(bool ownerKnown)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Files are not locked elsewhere.");
        }

        var (mine, others) = (Sample("Mine"), Sample("Others") with { ConnectionId = Guid.NewGuid() });
        await _store.SaveAsync(mine, Ct);
        await _store.SaveAsync(others, Ct);
        var store = ownerKnown ? _store : new WorkspaceStore(_directory);
        string PathOf(Workspace workspace) => Path.Combine(_directory, workspace.Id + ".json");
        IReadOnlyList<string> left;
        using (new FileStream(PathOf(mine), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(PathOf(others), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            left = await store.DeleteForConnectionAsync(_connectionId, Ct);
        }

        string[] expected = ownerKnown ? [PathOf(mine)] : [PathOf(mine), PathOf(others)];
        Assert.Equal(expected.Order(), left.Order());
    }

    /// <summary>Deep review 3.84.0 long-run, LB8: each connect read the files of all connections. One known to be another's is not opened.</summary>
    [Fact]
    public async Task A_file_known_to_be_another_connection_s_is_not_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Files are not locked elsewhere.");
        var (mine, other) = (Sample("Mine"), Sample("Other") with { ConnectionId = Guid.NewGuid() });
        await _store.SaveAsync(mine, Ct);
        await _store.SaveAsync(other, Ct);
        await using var held = new FileStream(Path.Combine(_directory, other.Id + ".json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _store.Pausing = () => Assert.Fail("waited for it");

        var loaded = await _store.LoadAsync(_connectionId, Ct);

        Assert.Equal([mine.Id], loaded.Workspaces.Select(w => w.Id));
        Assert.Empty(loaded.Errors);
    }

    /// <summary>Code review of R28, 10: held for a moment only, the file goes after all.</summary>
    [Fact]
    public async Task Deleting_for_a_connection_waits_for_a_file_held_for_a_moment()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Files are not locked elsewhere.");
        }

        var workspace = Sample("Mine");
        await _store.SaveAsync(workspace, Ct);
        var path = Path.Combine(_directory, workspace.Id + ".json");
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _store.Pausing = held.Dispose;

        Assert.Empty(await _store.DeleteForConnectionAsync(_connectionId, Ct));
        Assert.False(File.Exists(path));
    }

    /// <summary>Code review of R28, 7: a folder that cannot be listed gave no workspaces, without a word. Played by a file in its place.</summary>
    [Fact]
    public async Task A_folder_that_cannot_be_listed_is_reported()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Elsewhere a file in place of a folder counts as no folder.");
        }

        var path = _folder.Combine("no-folder");
        await File.WriteAllTextAsync(path, "", Ct);
        var store = new WorkspaceStore(path);

        Assert.Single((await store.LoadAsync(_connectionId, Ct)).Errors);
        Assert.Equal([path], await store.DeleteForConnectionAsync(_connectionId, Ct));
    }

    [Theory]
    [InlineData("  Bug 3711 ", "Bug 3711")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Name_is_trimmed_and_must_not_be_empty(string? input, string? expected) =>
        Assert.Equal(expected, Workspace.NormalizeName(input));

    [Fact]
    public void Name_is_limited_in_length()
    {
        Assert.NotNull(Workspace.NormalizeName(new string('x', Workspace.MaxNameLength)));
        Assert.Null(Workspace.NormalizeName(new string('x', Workspace.MaxNameLength + 1)));
    }

    public void Dispose() => _folder.Dispose();

    /// <summary>
    /// Review 3.83.0 windows, A18: a file copied by hand for another connection, its id forgotten – the tabs there read from their
    /// own database and wrote into the one of the original. It is reported and left as it is.
    /// </summary>
    [Fact]
    public async Task A_copy_with_the_id_of_the_original_is_reported_and_not_loaded()
    {
        var original = Sample();
        await _store.SaveAsync(original, Ct);
        var other = Guid.NewGuid();
        var file = Path.Combine(_directory, original.Id.ToString("D") + ".json");
        var copy = Path.Combine(_directory, "Kopie.json");
        await File.WriteAllTextAsync(copy, (await File.ReadAllTextAsync(file, Ct)).Replace(_connectionId.ToString("D"), other.ToString("D"), StringComparison.Ordinal), Ct);

        var loaded = await _store.LoadAsync(other, Ct);

        Assert.Empty(loaded.Workspaces);
        Assert.Contains("Kopie.json", Assert.Single(loaded.Errors), StringComparison.Ordinal);
        await _store.DeleteForConnectionAsync(other, Ct);
        Assert.True(File.Exists(copy));
        Assert.Equal(original.Id, Assert.Single((await _store.LoadAsync(_connectionId, Ct)).Workspaces).Id);
    }
}
