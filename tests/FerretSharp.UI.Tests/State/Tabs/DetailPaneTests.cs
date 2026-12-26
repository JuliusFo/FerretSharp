using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The read-only detail pane under a table tab's grid (WP-114): "Open linked" opens it by default (the setting can choose a
/// linked tab), it follows the tab's focused row like a linked tab, is saved with the tab, waits for the C# model and becomes
/// a linked tab on "Open as tab".
/// </summary>
public sealed class DetailPaneTests : IAsyncDisposable
{
    private static readonly ForeignKeyInfo AuftragKunde = new(
        "FK_AUFTRAG_KUNDE", new TableRef("APP_USER", "AUFTRAG"), ["KUNDE_ID"], new TableRef("APP_USER", "KUNDEN"), ["ID"], FkSource.Declared);

    private static readonly TableSummary AuftragTable = new("APP_USER", "AUFTRAG", TableKind.Table);

    private static readonly TableDetails Auftrag = new(
        AuftragTable,
        [
            new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, true, false, null, 2),
        ],
        ["ID"], [], false);

    private readonly TestApp _app = NewApp();

    private static TestApp NewApp()
    {
        var app = new TestApp { ForeignKeys = [AuftragKunde], Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        return app;
    }

    private static RowData Kunde(decimal id) => new(new RowKey.PrimaryKey([id]), [id]);

    private static FocusedRow Focused(TableDetails table, RowData row) => new FocusedTableRow(table, new FormRow(row, null));

    private FkJump JumpFrom(decimal id) => FkNavigation.Incoming(_app.KundenDetails, Kunde(id), AuftragKunde);

    /// <summary>KUNDEN with the orders of customer 1 in its detail pane, opened as "Open linked" does by default.</summary>
    private async Task<(ConnectionScope Scope, TableTab Host, DetailPane Pane)> OpenAsync()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var host = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.True(_app.Shell.OpenLinkedWhereSet(host, AuftragTable, JumpFrom(1)));
        return (scope, host, host.Detail!);
    }

    [Fact]
    public async Task Open_linked_shows_the_relationship_in_the_detail_pane_by_default()
    {
        var (scope, host, pane) = await OpenAsync();

        Assert.Single(_app.WorkspaceOf(scope).Tabs); // no new tab
        Assert.Same(host, _app.Shell.ActiveTab);
        Assert.True(pane.Open);
        var tab = pane.Tab!;
        Assert.True(tab.IsDetail);
        Assert.Null(tab.Detail); // a pane has no pane of its own
        Assert.Equal(AuftragTable.Ref, tab.Table.Ref);
        Assert.Same(host, tab.Link!.Source);
        Assert.Equal([("KUNDE_ID", "1")], tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
        Assert.False(tab.RowsStale); // its grid reads when it mounts
        Assert.DoesNotContain(tab, _app.WorkspaceOf(scope).Tabs);
    }

    [Fact]
    public async Task With_the_setting_on_tab_open_linked_opens_a_linked_tab()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.Settings.UpdateAsync(s => s with { LinkOpens = LinkTarget.Tab }, TestContext.Current.CancellationToken);
        var host = _app.Shell.OpenTable(TestApp.Kunden)!;

        Assert.False(_app.Shell.LinksToDetail(host));
        Assert.True(_app.Shell.OpenLinkedWhereSet(host, AuftragTable, JumpFrom(1)));

        var linked = Assert.IsType<TableTab>(_app.WorkspaceOf(scope).Tabs[1]);
        Assert.Same(host, linked.Link!.Source);
        Assert.False(host.HasDetail);
    }

    /// <summary>A query result has no detail pane: "Open linked" opens a tab whatever the setting says.</summary>
    [Fact]
    public async Task From_a_query_result_open_linked_always_opens_a_tab()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var sql = _app.Shell.OpenSql()!;

        Assert.False(_app.Shell.LinksToDetail(sql));
        Assert.True(_app.Shell.OpenLinkedWhereSet(sql, AuftragTable, JumpFrom(1)));

        Assert.Equal(2, _app.WorkspaceOf(scope).Tabs.Count);
    }

    [Fact]
    public async Task It_follows_the_focused_row_and_marks_its_rows_stale()
    {
        var (_, host, pane) = await OpenAsync();
        var tab = pane.Tab!;
        var changes = 0;
        tab.LinkChanged += () => changes++;

        host.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);

        Assert.Equal(["2"], tab.Link!.Filters.Single().Values);
        Assert.True(tab.RowsStale);
        Assert.Equal(1, changes);

        host.Focus.Move(new FocusedTableRow(_app.KundenDetails, new FormRow(null, null)), this, moved: true);
        Assert.Equal(LinkHoldReason.NewRow, tab.Link.Hold!.Reason);
        Assert.Equal(["2"], tab.Link.Filters.Single().Values); // it keeps the rows it shows
    }

    /// <summary>A pane opened from its head starts at the tab's focused row, if the grid reported one; else it has no rows to read.</summary>
    [Fact]
    public async Task A_relationship_chosen_in_the_head_starts_at_the_focused_row()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var host = _app.Shell.OpenTable(TestApp.Kunden)!;
        var choices = DetailPane.Choices(scope.Active.Schema!, TestApp.Kunden.Ref);
        var incoming = Assert.Single(choices, c => c.Direction == JumpDirection.Incoming);
        Assert.True(incoming.Is(AuftragKunde));

        host.Detail!.Show(AuftragTable, incoming, []);
        Assert.Empty(host.Detail.Tab!.Link!.Filters); // nothing followed yet: the pane shows a hint, not the whole table

        host.Focus.Move(Focused(_app.KundenDetails, Kunde(3)), this, moved: true);
        host.Detail.Show(AuftragTable, incoming, []);
        Assert.Equal(["3"], host.Detail.Tab!.Link!.Filters.Single().Values);
    }

    /// <summary>
    /// The pane's own filters (`feat/detail-pane-filters`) narrow the relationship's rows: read before its conditions, which stay
    /// and follow the focused row. A jump along the same relationship keeps them, another relationship drops them (another table).
    /// </summary>
    [Fact]
    public async Task Own_filters_narrow_the_relationship_and_stay_while_it_follows_the_same_one()
    {
        var (_, host, pane) = await OpenAsync();
        pane.Tab!.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "10")]);
        pane.Tab.AppliedFilters = pane.Tab.EditedFilters();
        Assert.Equal(1, pane.OwnFilterCount);

        host.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "2")], pane.Tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));

        Assert.True(_app.Shell.OpenLinkedWhereSet(host, AuftragTable, JumpFrom(2))); // the jump starts at the focused row
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "2")], pane.Tab!.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
        Assert.Equal(["ID"], pane.Tab.FilterRows.Select(r => r.Column));

        pane.Show(TestApp.Kunden, new FkLink(AuftragKunde, JumpDirection.Outgoing), []);
        Assert.Empty(pane.Tab!.AppliedFilters);
        Assert.Empty(pane.Tab.FilterRows);
        Assert.Equal(0, pane.OwnFilterCount);
    }

    [Fact]
    public async Task Another_relationship_lets_go_of_the_first()
    {
        var (_, host, pane) = await OpenAsync();
        var first = pane.Tab!;

        pane.Show(TestApp.Kunden, new FkLink(AuftragKunde, JumpDirection.Incoming), []);

        Assert.NotSame(first, pane.Tab);
        host.Focus.Move(Focused(_app.KundenDetails, Kunde(5)), this, moved: true);
        Assert.Null(first.Link); // the old tab follows no more
        Assert.Equal(["5"], pane.Tab!.Link!.Filters.Single().Values);
    }

    [Fact]
    public async Task Closed_it_keeps_its_relationship_and_closing_the_tab_ends_it()
    {
        var (scope, host, pane) = await OpenAsync();
        pane.SetOpen(false);
        Assert.True(host.HasDetail);
        Assert.False(host.ToState(_app.Shell.Tabs).Detail!.Open);

        var tab = pane.Tab!;
        _app.Shell.CloseTab(host, remember: false);

        Assert.Empty(_app.WorkspaceOf(scope).Tabs);
        Assert.Null(tab.Link); // let go of the closed tab
    }

    [Fact]
    public async Task Open_as_tab_makes_a_linked_tab_with_the_rows_and_order_of_the_pane()
    {
        var (scope, host, pane) = await OpenAsync();
        host.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);
        pane.Tab!.Sorts = [new SortSpec("ID", Descending: true)];
        pane.Tab.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "10"), FilterCondition.Of("ID", FilterOperator.Lt, "99")]);
        pane.Tab.AppliedFilters = [FilterCondition.Of("ID", FilterOperator.Gt, "10")];

        var linked = _app.Shell.OpenDetailAsTab(pane)!;

        Assert.Same(linked, _app.WorkspaceOf(scope).Tabs[1]);
        Assert.False(linked.IsDetail);
        Assert.Same(host, linked.Link!.Source);
        Assert.Equal(["2"], linked.Link.Filters.Single().Values);
        Assert.Equal([new SortSpec("ID", true)], linked.Sorts);
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "2")], linked.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0]))); // own filters as its filter rows
        Assert.Equal([FilterOperator.Gt, FilterOperator.Lt], linked.FilterRows.Select(r => r.Op));
        Assert.False(pane.Open);
        Assert.True(host.HasDetail);
    }

    [Fact]
    public async Task Saved_and_restored_it_follows_the_restored_tab_again()
    {
        var (scope, host, pane) = await OpenAsync();
        host.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);
        pane.Height = 280;
        pane.Tab!.Sorts = [new SortSpec("ID", Descending: true)];
        pane.Tab.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "10"), FilterCondition.Of("ID", FilterOperator.Lt, "99")]);
        pane.Tab.AppliedFilters = [FilterCondition.Of("ID", FilterOperator.Gt, "10")];
        var tabs = _app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };
        Assert.Equal((JumpDirection.Incoming, true, 280), (saved.Tabs[0].Detail!.Direction, saved.Tabs[0].Detail!.Open, saved.Tabs[0].Detail!.Height));

        _app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, scope.Active.Schema!);

        var restored = Assert.IsType<TableTab>(Assert.Single(_app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs));
        var restoredPane = restored.Detail!;
        Assert.True(restoredPane.Open);
        Assert.Equal(280, restoredPane.Height);
        Assert.Equal(["2"], restoredPane.Tab!.Link!.Filters.Single().Values);
        Assert.Equal([new SortSpec("ID", true)], restoredPane.Tab.Sorts);
        Assert.Equal([FilterOperator.Gt, FilterOperator.Lt], restoredPane.Tab.FilterRows.Select(r => r.Op)); // own filters, as edited and applied
        Assert.False(restoredPane.FiltersShown); // comes back folded

        restored.Focus.Move(Focused(_app.KundenDetails, Kunde(4)), this, moved: true);
        Assert.Equal(["4"], restoredPane.Tab.Link.Filters.Single().Values);
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "4")], restoredPane.Tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
    }

    /// <summary>A pane whose relationship is gone, or saved for another table (changed by hand), does not come back.</summary>
    [Theory]
    [InlineData("FK_WEG", JumpDirection.Incoming)]
    [InlineData("FK_AUFTRAG_KUNDE", JumpDirection.Outgoing)] // would follow rows of AUFTRAG in a KUNDEN tab
    public async Task A_pane_that_cannot_come_back_is_dropped(string name, JumpDirection direction)
    {
        var (scope, _, _) = await OpenAsync();
        var tabs = _app.Shell.Tabs;
        var state = tabs[0].ToState(tabs);
        state = state with { Detail = state.Detail! with { ForeignKey = AuftragKunde with { Name = name }, Direction = direction } };
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [state], ActiveTabIndex = 0 };

        _app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, scope.Active.Schema!);

        var restored = Assert.IsType<TableTab>(Assert.Single(_app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs));
        Assert.False(restored.HasDetail);
        Assert.Null(restored.ToState(_app.Shell.Tabs).Detail);
    }

    /// <summary>
    /// Like a link (review WP-113): a pane along the C# model waits for the model instead of being dropped – with its own
    /// filters, which confirming keeps (code review of small-detail-pane-filters).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pane_along_the_csharp_model_waits_for_the_model_after_a_restart(bool stillInModel)
    {
        var modelFk = AuftragKunde with { Name = "Kunde", Source = FkSource.ClrModel };
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope); // the model's relationships are set by hand below
        var schema = scope.Active.Schema!;
        schema.SetForeignKeys(FkSource.ClrModel, [modelFk]);
        var host = app.Shell.OpenTable(TestApp.Kunden)!;
        app.Shell.OpenLinkedWhereSet(host, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), modelFk));
        var own = FilterCondition.Of("ID", FilterOperator.Gt, "10");
        host.Detail!.Tab!.AppliedFilters = [own];
        host.Detail.Tab.SetFilterRows([own]);
        var tabs = app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };

        schema.SetForeignKeys(FkSource.ClrModel, []); // restarted: the model is not loaded yet
        app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, schema);
        var restored = Assert.IsType<TableTab>(Assert.Single(app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs));
        var pane = restored.Detail!;
        Assert.False(pane.Tab!.Link!.Confirmed);
        Assert.Equal([own], pane.Tab.AppliedFilters);
        restored.Focus.Move(Focused(app.KundenDetails, Kunde(2)), this, moved: true);
        Assert.Equal(["1"], pane.Tab.Link.Filters.Single().Values);
        Assert.NotNull(restored.ToState(app.Shell.Tabs).Detail);

        schema.SetForeignKeys(FkSource.ClrModel, stillInModel ? [modelFk with { FromColumns = [.. modelFk.FromColumns] }] : []);
        app.Shell.ConfirmLinks(scope.Id, schema);

        if (stillInModel)
        {
            Assert.True(pane.Tab!.Link!.Confirmed);
            Assert.Equal(["2"], pane.Tab.Link.Filters.Single().Values);
            Assert.Equal([("ID", "10"), ("KUNDE_ID", "2")], pane.Tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
            Assert.Equal([("ID", "10")], pane.Tab.EditedFilters().Select(f => (f.Column, f.Values[0])));
        }
        else
        {
            Assert.Null(pane.Tab);
            Assert.False(restored.HasDetail);
        }
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS3: along an inferred relationship the pane was dropped on restoring – and saved so at once, its own
    /// filters with it – when the columns named like a key could not be read. It waits until they were.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pane_along_an_inferred_relationship_waits_until_what_it_is_inferred_from_was_read(bool stillThere)
    {
        var inferred = AuftragKunde with { Name = "KUNDE_ID", Source = FkSource.Convention };
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope);
        var schema = scope.Active.Schema!;
        schema.SetForeignKeys(FkSource.Convention, [inferred]); // stands in for the inference
        var host = app.Shell.OpenTable(TestApp.Kunden)!;
        app.Shell.OpenLinkedWhereSet(host, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), inferred));
        var own = FilterCondition.Of("ID", FilterOperator.Gt, "10");
        host.Detail!.Tab!.AppliedFilters = [own];
        host.Detail.Tab.SetFilterRows([own]);
        app.Shell.OpenLinked(host, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), inferred));
        var tabs = app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };

        schema.SetForeignKeys(FkSource.Convention, []);
        schema.Fill(schema.State! with { KeyNamedColumns = null }); // the read failed at the last connect
        app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, schema);
        app.Shell.ConfirmLinks(scope.Id, schema); // the model has loaded: it does not know either
        var restored = app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).TableTabs.ToList();
        Assert.Equal([own], restored[0].Detail!.Tab?.AppliedFilters);
        Assert.False(restored[1].Link!.Confirmed);
        Assert.NotNull(restored[0].ToState(restored).Detail);

        schema.Fill(schema.State! with { KeyNamedColumns = [] });
        schema.SetForeignKeys(FkSource.Convention, stillThere ? [inferred] : []);
        app.Shell.ConfirmLinks(scope.Id, schema, modelLoaded: false);

        Assert.Equal(stillThere, restored[0].Detail!.Tab?.Link?.Confirmed == true);
        Assert.Equal(stillThere, restored[1].Link?.Confirmed == true);
    }

    /// <summary>
    /// Review WP-87 for the pane: along an inferred relationship it takes the model's over the same columns once the model relates them;
    /// relates the model the column to another table, the pane goes with the guess.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pane_along_an_inferred_relationship_takes_the_model_s_once_the_model_relates_the_columns(bool sameTable)
    {
        var inferred = AuftragKunde with { Name = "KUNDE_ID", Source = FkSource.Convention };
        var modelFk = AuftragKunde with { Name = "Kunde", Source = FkSource.ClrModel };
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope); // the model's relationships are set by hand below
        var schema = scope.Active.Schema!;
        schema.SetForeignKeys(FkSource.Convention, [inferred]); // stands in for the inference before the model is loaded
        var host = app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.True(app.Shell.OpenLinkedWhereSet(host, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), inferred)));

        schema.SetForeignKeys(FkSource.Convention, []);
        schema.SetForeignKeys(FkSource.ClrModel, [sameTable ? modelFk : modelFk with { To = new TableRef("APP_USER", "KUNDE_ALT") }]);
        app.Shell.ConfirmLinks(scope.Id, schema);

        Assert.Equal(sameTable ? modelFk : null, host.Detail!.Tab?.Link?.Relation.ForeignKey);
        Assert.Equal(sameTable, host.HasDetail);
    }

    /// <summary>GS3: so does one of an audit table whose template did not answer (a share), and the shell hears when it does.</summary>
    [Fact]
    public async Task A_pane_of_an_audit_table_waits_for_the_template()
    {
        var audit = new TableSummary("APP_USER", "AUDIT_AUFTRAG", TableKind.Table);
        var auditDetails = Auftrag with { Table = audit };
        await using var app = new TestApp { ForeignKeys = [AuftragKunde], Tables = [TestApp.Kunden, AuftragTable, audit] };
        app.OtherDetails["AUDIT_AUFTRAG"] = auditDetails;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var schema = scope.Active.Schema!;
        var copied = Assert.Single(schema.LinksOf(audit.Ref), f => f.Audit == AuditRelation.Copied);
        var host = app.Shell.OpenTable(audit)!;
        app.Shell.OpenLinkedWhereSet(host, TestApp.Kunden, FkNavigation.Outgoing(auditDetails, new RowData(new RowKey.PrimaryKey([7m]), [7m, 1m]), copied));
        app.Lifecycle.SaveTabs();
        app.Shell.ClearWorkspaces(scope.Id); // the connection is opened anew below

        FerretSharp.Core.Audit.AuditTemplate? template = null;
        schema.UseAuditTemplate(() => template);
        schema.RefreshAuditTemplate();
        app.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active!.Id, schema);
        var restored = Assert.IsType<TableTab>(Assert.Single(app.WorkspaceOf(scope).Tabs));
        Assert.False(restored.Detail!.Tab!.Link!.Confirmed);

        template = FerretSharp.Core.Audit.AuditTemplates.Default;
        schema.RefreshAuditTemplate();
        app.Pump();

        Assert.True(restored.Detail!.Tab!.Link!.Confirmed);
    }

    [Fact]
    public async Task The_delay_reads_once_the_focus_rests()
    {
        var time = new FakeTimeProvider();
        using var delay = new FollowDelay(time);

        var first = delay.SettledAsync();
        time.Advance(TimeSpan.FromMilliseconds(200));
        var second = delay.SettledAsync(); // the focus moved on: the first wait gives way
        Assert.False(await first);

        time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.False(second.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await second);

        var cancelled = delay.SettledAsync();
        delay.Cancel(); // the pane went out of view
        Assert.False(await cancelled);
    }

    /// <summary>Review WP-114: a pane chosen in a preview tab would give way with it to the next jump.</summary>
    [Fact]
    public async Task A_pane_shown_in_a_preview_tab_keeps_the_tab()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenTable(AuftragTable);
        var host = _app.Shell.Jump(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")], keepOpen: false)!;
        Assert.True(host.IsPreview);

        host.Detail!.Show(AuftragTable, new FkLink(AuftragKunde, JumpDirection.Incoming), []);

        Assert.False(host.IsPreview);
    }

    /// <summary>
    /// Review WP-114: the pane's tab is not in the tab bar, so reloads of the workspace's table tabs (after writing, commit,
    /// rollback) and F5 of the host have to reach it through the host or a tab of the same table.
    /// </summary>
    [Fact]
    public async Task A_reload_of_the_host_or_of_the_same_table_reaches_the_pane()
    {
        var (scope, host, pane) = await OpenAsync();
        var sameTable = _app.Shell.OpenTable(AuftragTable)!;
        var otherWorkspace = new TableTab(Guid.NewGuid(), AuftragTable);

        Assert.True(pane.ReloadsOn(host, TabCommand.Refresh));
        Assert.True(pane.ReloadsOn(host, TabCommand.Reload));
        Assert.True(pane.ReloadsOn(host, TabCommand.ReloadAfterTyping));
        Assert.True(pane.ReloadsOn(sameTable, TabCommand.Reload));
        Assert.False(pane.ReloadsOn(sameTable, TabCommand.Refresh)); // F5 there is for that tab
        Assert.False(pane.ReloadsOn(otherWorkspace, TabCommand.Reload)); // another session
        Assert.False(pane.ReloadsOn(new TableTab(host.WorkspaceId, TestApp.Kunden), TabCommand.Reload)); // the host's table, not the pane's
        Assert.False(pane.ReloadsOn(host, TabCommand.ApplyFilters));
        Assert.Equal(_app.WorkspaceOf(scope).WorkspaceId, pane.Tab!.WorkspaceId);
    }

    [Fact]
    public async Task In_a_time_travel_only_f5_reloads_the_pane()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var host = new TableTab(_app.WorkspaceOf(scope).WorkspaceId, TestApp.Kunden) { TimeTravel = new TimeTravelState(42, DateTimeOffset.Now, "DB") };
        var pane = host.Detail!;
        Assert.False(pane.ReloadsOn(host, TabCommand.Refresh)); // no relationship yet

        pane.Show(AuftragTable, new FkLink(AuftragKunde, JumpDirection.Incoming), []);

        Assert.True(pane.ReloadsOn(host, TabCommand.Refresh));
        Assert.False(pane.ReloadsOn(host, TabCommand.Reload)); // a fixed point: nothing written changes it
    }

    /// <summary>Review WP-114: after DDL or a schema reload the pane's tab takes the new structure like the table tabs.</summary>
    [Fact]
    public async Task A_changed_table_rebuilds_the_tab_of_a_pane()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var host = _app.Shell.OpenTable(AuftragTable)!;
        host.Detail!.Show(TestApp.Kunden, new FkLink(AuftragKunde, JumpDirection.Outgoing), []);
        var tab = host.Detail.Tab!;
        tab.Details = await scope.Active.Schema!.GetDetailsAsync(TestApp.Kunden, TestContext.Current.CancellationToken);

        // ALTER TABLE kunden ADD fax VARCHAR2(30)
        _app.KundenDetails = _app.KundenDetails with
        {
            Columns = [.. _app.KundenDetails.Columns, new ColumnInfo("FAX", "VARCHAR2", 30, false, null, null, true, false, null, 2)],
        };
        await _app.Lifecycle.RefreshSchemaAsync(scope);

        Assert.Equal(1, tab.StructureVersion);
        Assert.Contains("FAX", tab.Details!.Columns.Select(c => c.Name));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
