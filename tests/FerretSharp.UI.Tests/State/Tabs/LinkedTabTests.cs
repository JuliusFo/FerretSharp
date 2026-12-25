using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Linked tabs (WP-113): a tab opened along an FK jump that follows the focused row of its source tab – a table tab or a
/// query result –, holds where following would mislead, and filters by itself once the link ends.
/// </summary>
public sealed class LinkedTabTests : IAsyncDisposable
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

    private static FocusedRow Focused(TableDetails table, RowData row, RowChange? change = null) => new FocusedTableRow(table, new FormRow(row, change));

    /// <summary>KUNDEN (the source) and the AUFTRAG tab linked to it, opened from customer 1.</summary>
    private async Task<(ConnectionScope Scope, TableTab Source, TableTab Linked)> OpenAsync()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var source = _app.Shell.OpenTable(TestApp.Kunden)!;
        _app.Shell.OpenSql(); // a tab after the source: the linked one goes between them
        var jump = FkNavigation.Incoming(_app.KundenDetails, Kunde(1), AuftragKunde);
        var linked = _app.Shell.OpenLinked(source, AuftragTable, jump)!;
        return (scope, source, linked);
    }

    [Fact]
    public async Task A_linked_tab_opens_beside_its_source_with_the_rows_of_the_jump()
    {
        var (scope, source, linked) = await OpenAsync();

        Assert.Same(linked, _app.WorkspaceOf(scope).Tabs[1]);
        Assert.Same(linked, _app.Shell.ActiveTab);
        Assert.False(linked.IsPreview);
        Assert.Same(source, linked.Origin);
        Assert.Same(source, linked.Link!.Source);
        Assert.Empty(linked.AppliedFilters); // the link's conditions are not filter rows
        Assert.Equal([("KUNDE_ID", "1")], linked.ShownFilters.Select(f => (f.Column, f.Values[0])));
        Assert.Equal(linked.ShownFilters, linked.ReadFilter.Conditions);
        Assert.Equal(1, linked.ActiveFilterCount);
    }

    /// <summary>A preview source would give way to the next jump out of it – and the link would end unasked: it stays.</summary>
    [Fact]
    public async Task A_preview_source_stays_once_a_tab_is_linked_to_it()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenTable(AuftragTable);
        var source = _app.Shell.Jump(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")], keepOpen: false)!;
        Assert.True(source.IsPreview);

        _app.Shell.OpenLinked(source, AuftragTable, FkNavigation.Incoming(_app.KundenDetails, Kunde(1), AuftragKunde));

        Assert.False(source.IsPreview);
    }

    [Fact]
    public async Task It_follows_the_focused_row_of_its_source_and_reads_once_shown()
    {
        var (_, source, linked) = await OpenAsync();
        var changes = 0;
        linked.LinkChanged += () => changes++;

        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);

        Assert.Equal(["2"], linked.Link!.Filters.Single().Values);
        Assert.True(linked.RowsStale);
        Assert.Null(linked.Link.Hold);
        Assert.Equal(1, changes);

        linked.RowsStale = false;
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true); // the same row: nothing to read
        Assert.False(linked.RowsStale);
        Assert.Equal(1, changes);
    }

    /// <summary>Rows changing in another grid of the source (a second result) do not move the link; a focus move there does.</summary>
    [Fact]
    public async Task Only_the_grid_that_reported_last_moves_it_when_its_rows_change()
    {
        var (_, source, linked) = await OpenAsync();
        object first = new(), second = new();

        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), first, moved: true);
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(3)), second, moved: false);
        Assert.Equal(["2"], linked.Link!.Filters.Single().Values);

        source.Focus.Move(Focused(_app.KundenDetails, Kunde(3)), second, moved: true);
        Assert.Equal(["3"], linked.Link.Filters.Single().Values);

        // A click into a result whose row sources are still being traced reports no row yet – the grid reports last all the
        // same, its rows coming later move the tab (review WP-113). A grid gone is forgotten: an older result's rows changing
        // move nothing, only a focus move takes over (second review).
        source.Focus.Move(null, first, moved: true);
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(4)), first, moved: false);
        Assert.Equal(["4"], linked.Link.Filters.Single().Values);
        source.Focus.Forget(first);
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(5)), second, moved: false);
        Assert.Equal(["4"], linked.Link.Filters.Single().Values);
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(5)), second, moved: true);
        Assert.Equal(["5"], linked.Link.Filters.Single().Values);
    }

    [Fact]
    public async Task It_holds_for_a_new_row_a_typed_key_and_its_own_pending_changes()
    {
        var (scope, source, linked) = await OpenAsync();
        var workspace = _app.WorkspaceOf(scope);

        source.Focus.Move(new FocusedTableRow(_app.KundenDetails, new FormRow(null, null)), this, moved: true);
        Assert.Equal(LinkHoldReason.NewRow, linked.Link!.Hold!.Reason);

        source.TrackerFor(_app.KundenDetails, _app.Editing.GateOf(workspace.WorkspaceId));
        source.Changes!.SetValue(Kunde(5), 0, "6"); // the key typed, not written
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(5), source.Changes.Find(Kunde(5).Key)), this, moved: true);
        Assert.Equal(LinkHoldReason.KeyPending, linked.Link.Hold!.Reason);
        Assert.Equal(["1"], linked.Link.Filters.Single().Values);

        linked.TrackerFor(Auftrag, _app.Editing.GateOf(workspace.WorkspaceId))!.AddRow();
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(7)), this, moved: true);
        Assert.Equal(LinkHoldReason.PendingHere, linked.Link.Hold!.Reason);
        Assert.Equal(["1"], linked.Link.Filters.Single().Values);
        Assert.False(linked.RowsStale);
    }

    [Fact]
    public async Task An_outgoing_link_holds_for_a_null_key()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var auftrag = _app.Shell.OpenTable(AuftragTable)!;
        var row = new RowData(new RowKey.PrimaryKey([10m]), [10m, 1m]);
        var linked = _app.Shell.OpenLinked(auftrag, TestApp.Kunden, FkNavigation.Outgoing(Auftrag, row, AuftragKunde))!;
        Assert.Equal([("ID", "1")], linked.ShownFilters.Select(f => (f.Column, f.Values[0])));

        auftrag.Focus.Move(Focused(Auftrag, new RowData(new RowKey.PrimaryKey([11m]), [11m, null])), this, moved: true);

        Assert.Equal(LinkHoldReason.NoKey, linked.Link!.Hold!.Reason);
        Assert.Contains("KUNDE_ID", linked.Link.Hold.Text, StringComparison.Ordinal);
        Assert.Equal(["1"], linked.Link.Filters.Single().Values);
    }

    [Fact]
    public async Task A_query_result_is_followed_through_its_row_source()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var sql = _app.Shell.OpenSql("SELECT k.id FROM kunden k")!;
        var sources = new SqlResultSources([new SqlResultSource(_app.KundenDetails, [(0, 0)], "k")]);
        var jump = FkNavigation.Incoming(_app.KundenDetails, Kunde(1), AuftragKunde);
        var linked = _app.Shell.OpenLinked(sql, AuftragTable, jump, "k")!;
        Assert.Null(linked.Origin); // "Back" leads to table tabs only

        sql.Focus.Move(new FocusedResultRow(sources, new RowData(RowKey.None.Instance, [8m])), this, moved: true);
        Assert.Equal(["8"], linked.Link!.Filters.Single().Values);

        sql.Focus.Move(new FocusedResultRow(SqlResultSources.None, new RowData(RowKey.None.Instance, [9m])), this, moved: true);
        Assert.Equal(LinkHoldReason.NotShown, linked.Link.Hold!.Reason);
        Assert.Equal(["8"], linked.Link.Filters.Single().Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unlinking_or_closing_the_source_keeps_the_rows_as_filter_rows(bool closeSource)
    {
        var (_, source, linked) = await OpenAsync();
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);

        if (closeSource)
        {
            _app.Shell.CloseTab(source);
        }
        else
        {
            linked.Unlink();
        }

        Assert.Null(linked.Link);
        Assert.Equal([("KUNDE_ID", "2")], linked.AppliedFilters.Select(f => (f.Column, f.Values[0])));
        Assert.True(FilterCondition.Same(linked.AppliedFilters, linked.EditedFilters()));
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(3)), this, moved: true); // nothing follows any more
        Assert.Equal(["2"], linked.AppliedFilters.Single().Values);
    }

    [Fact]
    public async Task A_closed_linked_tab_lets_go_of_its_source()
    {
        var (_, source, linked) = await OpenAsync();
        _app.Shell.CloseTab(linked);

        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);

        Assert.Null(linked.Link);
        Assert.False(linked.RowsStale);
    }

    [Fact]
    public async Task A_linked_tab_has_no_sql_condition()
    {
        var (_, _, linked) = await OpenAsync();

        linked.StartCondition("ID > 1");
        linked.UseCondition(new SqlConditionState("ID > 1", "ID > 1"));

        Assert.Null(linked.SqlCondition);
        Assert.False(linked.SqlMode);
    }

    [Fact]
    public async Task Saved_and_restored_it_follows_the_restored_source_again()
    {
        var (scope, source, linked) = await OpenAsync();
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);
        var tabs = _app.Shell.Tabs;
        var state = linked.ToState(tabs);
        Assert.Equal((0, JumpDirection.Incoming), (state.Link!.SourceTab, state.Link.Direction));
        Assert.Empty(state.AppliedFilters);

        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };
        _app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, scope.Active.Schema!);

        var restored = _app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs;
        var restoredLinked = Assert.IsType<TableTab>(restored[1]);
        Assert.Same(restored[0], restoredLinked.Link!.Source);
        Assert.Equal(["2"], restoredLinked.Link.Filters.Single().Values);

        restored[0].Focus.Move(Focused(_app.KundenDetails, Kunde(4)), this, moved: true);
        Assert.Equal(["4"], restoredLinked.Link.Filters.Single().Values);
    }

    /// <summary>A link that cannot come back (relationship gone, source of another table, index nonsense) leaves its rows as filter rows.</summary>
    [Theory]
    [InlineData("FK_WEG", 0)] // the relationship is gone
    [InlineData("FK_AUFTRAG_KUNDE", 1)] // the tab itself
    [InlineData("FK_AUFTRAG_KUNDE", 7)] // no such tab
    public async Task A_link_that_cannot_come_back_keeps_its_rows(string name, int sourceTab)
    {
        var (scope, _, _) = await OpenAsync();
        var tabs = _app.Shell.Tabs;
        var states = tabs.Select(t => t.ToState(tabs)).ToList();
        states[1] = states[1] with { Link = states[1].Link! with { ForeignKey = AuftragKunde with { Name = name }, SourceTab = sourceTab } };
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = states, ActiveTabIndex = 0 };

        _app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, scope.Active.Schema!);

        var restoredLinked = Assert.IsType<TableTab>(_app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs[1]);
        Assert.Null(restoredLinked.Link);
        Assert.Equal([("KUNDE_ID", "1")], restoredLinked.AppliedFilters.Select(f => (f.Column, f.Values[0])));
    }

    /// <summary>
    /// The C# model's relationships come after connecting, in the background (review WP-113): a link along one waits for the
    /// model – keeps its rows, is saved with the link – and ends only if the loaded model no longer has the relationship.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_along_the_csharp_model_waits_for_the_model_after_a_restart(bool stillInModel)
    {
        var modelFk = AuftragKunde with { Name = "Kunde", Source = FkSource.ClrModel };
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope); // the model's relationships are set by hand below
        var schema = scope.Active.Schema!;
        schema.SetForeignKeys(FkSource.ClrModel, [modelFk]);
        var source = app.Shell.OpenTable(TestApp.Kunden)!;
        app.Shell.OpenLinked(source, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), modelFk));
        var tabs = app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };

        schema.SetForeignKeys(FkSource.ClrModel, []); // restarted: the model is not loaded yet
        app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, schema);
        var restored = app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs;
        var waiting = Assert.IsType<TableTab>(restored[1]);
        Assert.False(waiting.Link!.Confirmed);
        restored[0].Focus.Move(Focused(app.KundenDetails, Kunde(2)), this, moved: true);
        Assert.Equal(["1"], waiting.Link.Filters.Single().Values);
        Assert.NotNull(waiting.ToState(restored).Link);

        schema.SetForeignKeys(FkSource.ClrModel, stillInModel ? [modelFk with { FromColumns = [.. modelFk.FromColumns] }] : []);
        app.Shell.ConfirmLinks(scope.Id, schema);

        if (stillInModel)
        {
            Assert.True(waiting.Link!.Confirmed);
            Assert.Equal(["2"], waiting.Link.Filters.Single().Values);
        }
        else
        {
            Assert.Null(waiting.Link);
            Assert.Equal(["1"], waiting.AppliedFilters.Single().Values);
        }
    }

    /// <summary>
    /// Review WP-87: restored before the model loaded, a link along an inferred relationship takes the model's relationship
    /// over the same columns once the model relates them – it is no guess any more, also in the file. Relates the model the
    /// column to another table, the link ends and the tab keeps its rows as filter rows (second pass, N3).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_along_an_inferred_relationship_takes_the_model_s_once_the_model_relates_the_columns(bool sameTable)
    {
        var inferred = AuftragKunde with { Name = "KUNDE_ID", Source = FkSource.Convention };
        var modelFk = AuftragKunde with { Name = "Kunde", Source = FkSource.ClrModel };
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope); // the model's relationships are set by hand below
        var schema = scope.Active.Schema!;
        schema.SetForeignKeys(FkSource.Convention, [inferred]); // stands in for the inference before the model is loaded
        var source = app.Shell.OpenTable(TestApp.Kunden)!;
        app.Shell.OpenLinked(source, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), inferred));
        var tabs = app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };
        app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, schema);
        var restored = app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs;
        var linked = Assert.IsType<TableTab>(restored[1]);
        Assert.True(linked.Link!.Relation.ForeignKey.IsInferred);

        schema.SetForeignKeys(FkSource.Convention, []);
        schema.SetForeignKeys(FkSource.ClrModel, [sameTable ? modelFk : modelFk with { To = new TableRef("APP_USER", "KUNDE_ALT") }]);
        app.Shell.ConfirmLinks(scope.Id, schema);

        if (!sameTable)
        {
            Assert.Null(linked.Link);
            Assert.Equal(["1"], linked.AppliedFilters.Single().Values);
            return;
        }

        Assert.Equal(modelFk, linked.Link!.Relation.ForeignKey);
        Assert.Equal(FkSource.ClrModel, linked.ToState(restored).Link!.ForeignKey.Source);
        Assert.Equal(["1"], linked.Link.Filters.Single().Values);
    }

    /// <summary>The shell confirms a waiting link when the model manager reports the model loaded (second review of WP-113).</summary>
    [Fact]
    public async Task A_waiting_link_follows_again_once_the_model_reports_loaded()
    {
        static PropertyExport Property(string name, string column) => new(name, "int", false, false, column, null, null, null, false, null);
        var model = new ModelExport(1, "8.0.0", "Shop.Data.ShopContext", "options", null,
        [
            new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
                [Property("Id", "ID"), Property("KundeId", "KUNDE_ID")], ["Id"], [new(["KundeId"], "Shop.Kunde", ["Id"], null, null, false)], "Auftraege"),
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, [Property("Id", "ID")], ["Id"], [], "Kunden"),
        ]);
        await using var app = new TestApp { Tables = [TestApp.Kunden, AuftragTable] };
        app.OtherDetails["AUFTRAG"] = Auftrag;
        var scope = await app.OpenWithProjectAsync(model);
        var schema = scope.Active.Schema!;
        var modelFk = schema.IncomingOf(TestApp.Kunden.Ref).Single(f => f.Source == FkSource.ClrModel);
        var source = app.Shell.OpenTable(TestApp.Kunden)!;
        app.Shell.OpenLinked(source, AuftragTable, FkNavigation.Incoming(app.KundenDetails, Kunde(1), modelFk));
        var tabs = app.Shell.Tabs;
        var saved = new Workspace(Guid.NewGuid(), scope.Id, "Gespeichert") { Tabs = [.. tabs.Select(t => t.ToState(tabs))], ActiveTabIndex = 0 };
        schema.SetForeignKeys(FkSource.ClrModel, []); // as after a restart, before the model is mapped
        app.Shell.SyncWorkspaces(scope.Id, [saved], saved.Id, schema);
        var waiting = Assert.IsType<TableTab>(app.Shell.AllWorkspaces.Single(w => w.WorkspaceId == saved.Id).Tabs[1]);
        Assert.False(waiting.Link!.Confirmed);

        await scope.Models.RemapAsync(CancellationToken.None); // the model laid over the schema again: Loaded, relationships set
        app.Pump();

        Assert.True(waiting.Link!.Confirmed);
    }

    [Fact]
    public async Task A_reopened_or_duplicated_linked_tab_filters_by_itself()
    {
        var (_, source, linked) = await OpenAsync();

        var copy = _app.Shell.DuplicateTab(linked)!;
        Assert.Null(copy.Link);
        Assert.Equal(["1"], copy.AppliedFilters.Single().Values);

        _app.Shell.CloseTab(linked);
        var reopened = Assert.IsType<TableTab>(_app.Shell.ReopenClosedTab());
        Assert.Null(reopened.Link);
        Assert.Equal(["1"], reopened.AppliedFilters.Single().Values);
        source.Focus.Move(Focused(_app.KundenDetails, Kunde(2)), this, moved: true);
        Assert.Equal(["1"], reopened.AppliedFilters.Single().Values);
    }

    [Fact]
    public void Jumps_without_a_target_or_into_a_base_table_open_no_linked_tab()
    {
        var kunden = new TableDetails(TestApp.Kunden, [new ColumnInfo("ID", "NUMBER", null, true, 10, 0, false, false, null, 1)], ["ID"], [], false);
        var withNull = FkNavigation.Incoming(kunden, new RowData(RowKey.None.Instance, [null]), AuftragKunde);

        Assert.True(ShellState.CanLink(FkNavigation.Incoming(kunden, Kunde(1), AuftragKunde)));
        Assert.False(ShellState.CanLink(withNull));
        Assert.False(ShellState.CanLink(FkNavigation.Incoming(kunden, Kunde(1), AuftragKunde) with { Inherited = new InheritedReference(TestApp.Kunden.Ref, AuftragKunde, TestApp.Kunden.Ref, ["ID"]) }));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Second code review R24, N4: cancelled, nobody waits any more; without a link nothing holds the rows, so the tab reads.</summary>
    [Fact]
    public async Task A_wait_cancelled_is_over_and_a_tab_without_a_link_holds_nothing()
    {
        using var delay = new FollowDelay(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        var waiting = delay.SettledAsync();
        Assert.True(delay.IsWaiting);
        delay.Cancel();
        Assert.False(await waiting);
        Assert.False(delay.IsWaiting);

        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden) { RowsStale = true };
        Assert.False(tab.HoldLink(LinkHoldReason.CellOpen));
        Assert.True(tab.RowsStale);
    }
}
