using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using FerretSharp.UI.Tests.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// The way from the filter bar, a preset, F5 or a write to the grid that reads (deep review 3.83.0 read path, C2, C4, C5): the rules
/// were tested, that anybody follows them was not – applying the filter could throw always.
/// </summary>
public sealed class TabViewReadTests : ComponentTest
{
    private static readonly HashSet<Type> Referenced =
        [typeof(TabView), typeof(FerretGrid), typeof(TabFooter), typeof(ColumnJump), typeof(ConditionBar), typeof(ColumnsView), typeof(RowFormPanel), typeof(FilterBar), typeof(FilterRowsEditor), typeof(FerretSharp.UI.Components.Sql.MonacoEditor)];

    private readonly TestFolder _folder = new();
    private readonly BunitJSModuleInterop _grid;

    public TabViewReadTests()
    {
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConditionHistoryStore(_folder.Combine("condition-history")));
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
        ComponentFactories.AddStub(type => type.Namespace?.StartsWith("FerretSharp.UI.Components", StringComparison.Ordinal) == true
                                           && !Referenced.Contains(type));
        _grid = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
    }

    private int Calls(string name) => _grid.Invocations[name].Count;

    private async Task<(IRenderedComponent<TabView> View, TableTab Tab)> OpenAsync(Action<TableTab>? before = null, bool created = true, ConnectionScope? scope = null)
    {
        scope ??= await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        before?.Invoke(tab);
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, tab));
        if (created)
        {
            await Wait.UntilAsync(() => Calls("create") == 1, "the grid created");
            await view.InvokeAsync(() => { }); // the rest of the first render has run
        }

        return (view, tab);
    }

    private Task CommandAsync(IRenderedComponent<TabView> view, TableTab tab, TabCommand command) =>
        view.InvokeAsync(() => App.Shell.RequestTabCommand(tab, command));

    [Fact]
    public async Task Applying_reads_with_the_valid_rows_and_an_invalid_one_reads_nothing()
    {
        var (view, tab) = await OpenAsync();
        tab.AddFilterRow(new FilterRow { Column = "ID", Op = FilterOperator.Equals, Value = "abc" });

        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        Assert.NotNull(tab.FilterRows[0].Error);
        Assert.Empty(tab.AppliedFilters);
        Assert.Equal(0, Calls("refresh"));

        tab.FilterRows[0].Value = "7";
        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        Assert.Equal(["7"], Assert.Single(tab.AppliedFilters).Values);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the grid to read");
    }

    /// <summary>
    /// Deep review 3.84.0 long-run, LB1: written in its workspace while it was hidden, a tab reads its rows again when it is shown – once, in
    /// place, not from the top.
    /// </summary>
    [Fact]
    public async Task A_tab_hidden_while_something_was_written_reads_again_when_it_is_shown()
    {
        var (view, tab) = await OpenAsync();
        await view.InvokeAsync(() => App.Shell.OpenTable(TestApp.Kunden with { Name = "AUFTRAG" }));
        App.Shell.ReloadTableTabs(tab.WorkspaceId);
        view.Render();
        Assert.Equal(0, Calls("reload"));

        await view.InvokeAsync(() => App.Shell.ActivateTab(tab));
        view.Render();

        await Wait.UntilAsync(() => Calls("reload") == 1, "the rows read again");
        view.Render();
        Assert.False(tab.ReloadDue);
        Assert.Equal((1, 0), (Calls("reload"), Calls("refresh")));
    }

    [Fact]
    public async Task A_filter_from_the_cell_menu_is_added_and_applied()
    {
        var (view, tab) = await OpenAsync();
        var menu = new GridContextMenuRequest(new RowData(new RowKey.PrimaryKey([1m]), [1m]), 0, "1", [], 0, 0, 0, 100, 100);
        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.OnContextMenu.InvokeAsync(menu));

        var stub = view.FindComponent<Bunit.TestDoubles.Stub<GridContextMenu>>().Instance;
        await view.InvokeAsync(() => stub.Parameters.Get(m => m.OnFilter).InvokeAsync(new CellFilterPick(new FilterRow { Column = "ID", Op = FilterOperator.Equals, Value = "1" }, false)));

        Assert.Equal("ID", Assert.Single(tab.AppliedFilters).Column);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the grid to read");
    }

    /// <summary>WP-124: the clicked row's history from the cell menu, the focused one's from the palette – and it stays closed for a new row.</summary>
    [Fact]
    public async Task The_history_opens_for_the_clicked_row_and_for_the_focused_one()
    {
        App.KundenDetails = App.KundenDetails with { PrimaryKey = ["ID"] };
        var (view, tab) = await OpenAsync();
        RowKey.PrimaryKey Shown() => view.FindComponent<Bunit.TestDoubles.Stub<RowHistoryDialog>>().Instance.Parameters.Get(d => d.Key);
        var menu = new GridContextMenuRequest(new RowData(new RowKey.PrimaryKey([1m]), [1m]), 0, "1", [], 0, 0, 0, 100, 100);
        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.OnContextMenu.InvokeAsync(menu));
        await view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<GridContextMenu>>().Instance.Parameters.Get(m => m.OnShowHistory).InvokeAsync());
        Assert.Equal(new RowKey.PrimaryKey([1m]), Shown());

        tab.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(new RowData(new RowKey.PrimaryKey([2m]), [2m]), null)), this, moved: true);
        await CommandAsync(view, tab, TabCommand.RowHistory);
        Assert.Equal(new RowKey.PrimaryKey([2m]), Shown());

        tab.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(null, null)), this, moved: true);
        Assert.Equal(GridText.RowHistory_NewRow, RowHistoryRows.Unavailable(tab));
        tab.Mode = TabMode.Structure;
        Assert.Equal(ShellText.Palette_NotInThisTab, RowHistoryRows.Unavailable(tab));
    }

    /// <summary>The cell menu's commands name rows by position (A3): other rows stand there by now.</summary>
    [Fact]
    public async Task A_command_of_the_cell_menu_for_rows_that_moved_changes_nothing()
    {
        var (view, tab) = await OpenAsync();
        var places = HeldPlaces.Of([0], _ => new RowData(new RowKey.PrimaryKey([1m]), [1m]));
        var menu = new GridContextMenuRequest(new RowData(new RowKey.PrimaryKey([1m]), [1m]), 0, "1", [], 0, 0, 0, 100, 100, [0], 0) { Places = places };
        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.OnContextMenu.InvokeAsync(menu));

        await view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<GridContextMenu>>().Instance.Parameters.Get(m => m.OnDeleteRows).InvokeAsync([0]));

        Assert.Equal(GridText.Grid_RowsMoved, App.Shell.Notice?.Text);
        Assert.False(tab.Changes is { HasChanges: true });
    }

    /// <summary>"Set value" open while other rows took their places: the dialog says so and sets nothing (A3).</summary>
    [Fact]
    public async Task Set_value_refuses_rows_that_moved()
    {
        var (view, tab) = await OpenAsync();
        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m]);
        var menu = new GridContextMenuRequest(row, 0, "1", [], 0, 0, 0, 100, 100, [0], 0);
        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.OnContextMenu.InvokeAsync(menu));
        await view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<GridContextMenu>>().Instance.Parameters.Get(m => m.OnSetValue)
            .InvokeAsync(new SetValueRequest(row, 0, null, [0], HeldPlaces.Of([0], _ => row), "ID")));

        var apply = view.FindComponent<Bunit.TestDoubles.Stub<SetValueDialog>>().Instance.Parameters.Get(d => d.OnApply);
        Assert.Equal(GridText.Grid_RowsMoved, await view.InvokeAsync(() => apply("5")));
        Assert.False(tab.Changes is { HasChanges: true });
    }

    /// <summary>A shown linked tab reads the rows of the row its source moved to, once the focus rests (C2).</summary>
    [Fact]
    public async Task A_linked_tab_reads_when_its_source_moves_on()
    {
        var self = new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);
        var source = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var (_, tab) = await OpenAsync(t => t.LinkTo(new TabLink(source, new FkLink(self, JumpDirection.Outgoing), null, [FilterCondition.Of("ID", FilterOperator.Equals, "1")])));

        source.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(new RowData(new RowKey.PrimaryKey([2m]), [2m]), null)), this, moved: true);

        await Wait.UntilAsync(() => Calls("refresh") == 1, "the rows of the row it follows");
        Assert.Equal(["2"], Assert.Single(tab.ReadFilter.Conditions).Values);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A16: a cell of the linked tab is open in its own window. Taken, its value is a pending change, and the
    /// tab stays with its rows; refused, the editor stays as well, also when the shell renders. Before, the read dropped it without a word.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_linked_tab_does_not_read_over_a_cell_that_is_being_edited(bool taken)
    {
        var self = new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);
        var source = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var (view, tab) = await OpenAsync(t => t.LinkTo(new TabLink(source, new FkLink(self, JumpDirection.Outgoing), null, [FilterCondition.Of("ID", FilterOperator.Equals, "1")])));
        var finish = _grid.Setup<bool?>("finishEdit", _ => true);
        void Focus(decimal id) => source.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(new RowData(new RowKey.PrimaryKey([id]), [id]), null)), this, moved: true);

        Focus(2);
        view.Render(); // the shell shows a notice while the tab still waits for the focus to rest
        Assert.Equal(0, Calls("finishEdit"));
        await Wait.UntilAsync(() => Calls("finishEdit") == 1, "the open cell to be taken");
        if (taken)
        {
            tab.TrackerFor(App.KundenDetails, App.Lifecycle.Editing.GateOf(tab.WorkspaceId))!.AddRow(); // what the editor's value becomes
        }

        finish.SetResult(taken);
        await view.WaitForAssertionAsync(() => Assert.Equal(taken ? LinkHoldReason.PendingHere : LinkHoldReason.CellOpen, tab.Link!.Hold?.Reason));
        view.Render();

        Assert.Equal((0, 1), (Calls("refresh"), Calls("finishEdit")));
        Assert.Equal(["1"], Assert.Single(tab.ReadFilter.Conditions).Values); // what it shows

        finish.SetResult(true); // Esc, or written: nothing holds it any more
        tab.Changes?.Clear();
        Focus(3);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the rows of the row it follows");
        Assert.Equal(["3"], Assert.Single(tab.ReadFilter.Conditions).Values);
    }

    [Fact]
    public async Task A_condition_that_cannot_stand_after_WHERE_reads_nothing_and_going_back_reads_the_filter_rows()
    {
        var (view, tab) = await OpenAsync();
        await CommandAsync(view, tab, TabCommand.ToggleCondition);
        tab.EditCondition("(ID > 1");
        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        Assert.NotNull(tab.ConditionError);
        Assert.Equal(0, Calls("refresh"));

        tab.EditCondition("ID > 1");
        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the condition to be read");
        Assert.Equal(RowFilter.Where("ID > 1"), tab.ReadFilter);

        await CommandAsync(view, tab, TabCommand.ToggleCondition);
        await view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<ConfirmDialog>>().Instance.Parameters.Get(d => d.OnConfirm).InvokeAsync());
        Assert.False(tab.SqlMode);
        await Wait.UntilAsync(() => Calls("refresh") == 2, "the filter rows to be read");
    }

    /// <summary>Typing reaches the tab after a pause: applying takes the text as the editor has it now (C5).</summary>
    [Fact]
    public async Task Applying_a_condition_takes_the_last_letters_from_the_editor()
    {
        var monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        monaco.Setup<string?>("getText", _ => true).SetResult("ID > 12");
        var (view, tab) = await OpenAsync();
        await CommandAsync(view, tab, TabCommand.ToggleCondition);
        await Wait.UntilAsync(() => monaco.Invocations["create"].Count == 1, "the editor created");
        tab.EditCondition("ID > 1");

        await CommandAsync(view, tab, TabCommand.ApplyFilters);

        await Wait.UntilAsync(() => Calls("refresh") == 1, "the condition to be read");
        Assert.Equal(RowFilter.Where("ID > 12"), tab.ReadFilter);
    }

    /// <summary>Review 3.44.0, A20, and A4: a count under way is of the rows before.</summary>
    [Theory]
    [InlineData(TabCommand.Refresh, "refresh")]
    [InlineData(TabCommand.Reload, "reload")]
    public async Task Reading_again_drops_a_count_under_way(TabCommand command, string call)
    {
        var count = new TaskCompletionSource<long>();
        var asked = new TaskCompletionSource();
        App.OnCount = () => { asked.TrySetResult(); return count.Task; };
        var (view, tab) = await OpenAsync(t => t.Loaded.Page(0, 1, new RowPage([new RowData(RowKey.None.Instance, [])], false, TimeSpan.Zero)));
        var click = view.FindAll("button").Single(b => b.TextContent.Trim() == GridText.Footer_CountRows).ClickAsync(new());
        await asked.Task.WaitAsync(Ct);

        await CommandAsync(view, tab, command);
        await Wait.UntilAsync(() => Calls(call) == 1, "the rows read again");
        count.SetResult(12345);
        await click;

        Assert.Null(tab.Loaded.Total);
    }

    [Fact]
    public async Task A_preset_brings_its_order_with_one_read_and_a_row_removed_filters_no_longer()
    {
        var (view, tab) = await OpenAsync(t => t.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "1")]));
        var preset = new FilterPreset(Guid.NewGuid(), "P", "KUNDEN", [FilterCondition.Of("ID", FilterOperator.Lt, "9"), FilterCondition.Of("WEG", FilterOperator.IsNull)], [new SortSpec("ID", true)]);

        await view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<PresetMenu>>().Instance.Parameters.Get(m => m.OnApply).InvokeAsync(new PresetChoice(preset, Append: true)));

        Assert.Equal([("ID", FilterOperator.Gt, true), ("ID", FilterOperator.Lt, true), ("WEG", FilterOperator.IsNull, false)], tab.AppliedFilters.Select(f => (f.Column, f.Op, f.Enabled)));
        await Wait.UntilAsync(() => Calls("setSorts") == 1, "the preset's order");
        Assert.Equal(0, Calls("refresh"));

        await view.InvokeAsync(() => view.FindAll(".filter-row button").First(b => b.GetAttribute("title") == GridText.Filter_Remove).ClickAsync(new()));
        Assert.Equal(["ID", "WEG"], tab.AppliedFilters.Select(f => f.Column));
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the grid without it");
    }

    /// <summary>KUNDEN with orders; the structure of AUFTRAG arrives when the source returned is done.</summary>
    private async Task<(IRenderedComponent<TabView> View, TableTab Tab, TaskCompletionSource There)> OpenWithOrdersAsync(Action<TableTab>? before = null)
    {
        App.Tables = [TestApp.Kunden, RelationFilterRowsTests.AuftragDetails.Table];
        App.ForeignKeys = [RelationFilterRowsTests.AuftragKunde];
        App.OtherDetails["AUFTRAG"] = RelationFilterRowsTests.AuftragDetails;
        var (view, tab) = await OpenAsync(before);
        var there = new TaskCompletionSource();
        App.OnDetails = () => there.Task;
        return (view, tab, there);
    }

    private static FilterCondition HasOrders(params FilterCondition[] conditions) => FilterCondition.Over(new(RelationMatch.Has, [RelationFilterRowsTests.Orders], conditions));

    /// <summary>
    /// Code review WP-80, 11: a relation filter waits for the structure of its table – visibly, and the user can end the wait. Applied
    /// again once the table is there, the grid reads.
    /// </summary>
    [Fact]
    public async Task Applying_a_relation_filter_says_that_it_waits_for_its_table()
    {
        var (view, tab, there) = await OpenWithOrdersAsync();
        tab.SetFilterRows([HasOrders()]);

        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".related-loading")));
        await view.Find(".related-loading button").ClickAsync(new());
        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindAll(".related-loading")));
        Assert.Empty(tab.AppliedFilters);
        Assert.Equal(0, Calls("refresh"));

        there.SetResult();
        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the grid to read");
        Assert.NotNull(Assert.Single(tab.AppliedFilters).Relation);
    }

    /// <summary>Second review, N4: an impatient F5 joins the wait of "Apply" instead of ending it – the filter was lost without a word.</summary>
    [Fact]
    public async Task F5_while_applying_waits_does_not_drop_the_filter()
    {
        var (view, tab, there) = await OpenWithOrdersAsync();
        tab.SetFilterRows([HasOrders()]);
        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".related-loading")));

        await CommandAsync(view, tab, TabCommand.Refresh);
        there.SetResult();

        await Wait.UntilAsync(() => Calls("refresh") > 0, "the grid to read");
        await view.WaitForAssertionAsync(() => Assert.NotNull(Assert.Single(tab.AppliedFilters).Relation));
        Assert.Equal(1, tab.RelatedAsked);
    }

    /// <summary>
    /// Second review, N1: who changed the filter already reads at once. A linked tab that waited for the tables and was cancelled showed
    /// the rows of the row before under the name of the new one, for good.
    /// </summary>
    [Fact]
    public async Task A_linked_tab_follows_without_waiting_for_the_tables_of_its_relation_filter()
    {
        var self = new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);
        var source = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var (view, tab, _) = await OpenWithOrdersAsync(t =>
        {
            t.AppliedFilters = [HasOrders()];
            t.SetFilterRows([HasOrders()]);
            t.LinkTo(new TabLink(source, new FkLink(self, JumpDirection.Outgoing), null, [FilterCondition.Of("ID", FilterOperator.Equals, "1")]));
        });
        await view.InvokeAsync(() => App.Window.Shown!.Active.Schema!.RefreshAsync(Ct)); // the tables are outdated, and do not arrive

        source.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(new RowData(new RowKey.PrimaryKey([2m]), [2m]), null)), this, moved: true);

        await Wait.UntilAsync(() => Calls("refresh") == 1, "the rows of the row it follows");
        Assert.NotNull(tab.ReadFilter.Related.DetailsOf(RelationFilterRowsTests.AuftragDetails.Table.Ref));
    }

    /// <summary>Second review, N1: back to the filter bar waits before the condition goes; cancelled, the tab stays as it was.</summary>
    [Fact]
    public async Task Going_back_to_the_filter_bar_waits_before_anything_changes()
    {
        var (view, tab, there) = await OpenWithOrdersAsync(t =>
        {
            t.SetFilterRows([HasOrders()]);
            t.AppliedFilters = t.EditedFilters();
            t.StartCondition("ID > 1"); // as it started: nothing to ask about
            t.ApplyCondition();
        });

        await CommandAsync(view, tab, TabCommand.ToggleCondition);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".related-loading")));
        await view.Find(".related-loading button").ClickAsync(new());
        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindAll(".related-loading")));
        Assert.True(tab.SqlMode);
        Assert.Equal(0, Calls("refresh"));

        there.SetResult();
        await CommandAsync(view, tab, TabCommand.ToggleCondition);
        await Wait.UntilAsync(() => Calls("refresh") == 1, "the filter rows to be read");
        Assert.False(tab.SqlMode);
    }

    /// <summary>
    /// Second review, N2: a preset's rows show at once and wait visibly; the preset clicked later wins. Once the table is there, a
    /// condition on a column it does not have goes off instead of failing the grid (first review, 5).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_preset_waits_for_its_tables_and_gives_way_to_a_later_one(bool later)
    {
        var (view, tab, there) = await OpenWithOrdersAsync();
        Task ApplyAsync(string name, FilterCondition filter) => view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<PresetMenu>>().Instance.Parameters.Get(m => m.OnApply)
            .InvokeAsync(new PresetChoice(new FilterPreset(Guid.NewGuid(), name, "KUNDEN", [filter], []), Append: false)));

        var first = ApplyAsync("A", HasOrders(FilterCondition.Of("STATUS", FilterOperator.IsNull), FilterCondition.Of("WEG", FilterOperator.IsNull)));
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".related-loading")));
        Assert.NotNull(Assert.Single(tab.FilterRows).Relation);
        if (later)
        {
            await ApplyAsync("B", FilterCondition.Of("ID", FilterOperator.Gt, "1"));
        }

        there.SetResult();
        await first;

        await Wait.UntilAsync(() => Calls("refresh") == 1, "one read");
        var applied = Assert.Single(tab.AppliedFilters);
        Assert.Equal(later ? "ID" : "", applied.Column);
        Assert.Equal(later ? null : [true, false], applied.Relation?.Conditions.Select(c => c.Enabled));
        Assert.True(FilterCondition.Same(tab.AppliedFilters, tab.EditedFilters()));
    }

    /// <summary>Third review, D2: "Apply" pressed once more while a preset waits is the one that reads – with the preset's order all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_preset_keeps_its_order_when_applied_again_while_it_waits(bool sortedMeanwhile)
    {
        var (view, tab, there) = await OpenWithOrdersAsync();
        var preset = new FilterPreset(Guid.NewGuid(), "A", "KUNDEN", [HasOrders()], [new SortSpec("ID", true)]);
        var first = view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<PresetMenu>>().Instance.Parameters.Get(m => m.OnApply).InvokeAsync(new PresetChoice(preset, Append: false)));
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".related-loading")));

        await CommandAsync(view, tab, TabCommand.ApplyFilters);
        if (sortedMeanwhile)
        {
            tab.Sorts = [new SortSpec("ID", false)]; // a click on the header: newer than the preset
        }

        there.SetResult();
        await first;

        await Wait.UntilAsync(() => Calls(sortedMeanwhile ? "refresh" : "setSorts") == 1, "one read, in the right order");
        Assert.Equal(0, Calls(sortedMeanwhile ? "setSorts" : "refresh"));
        Assert.Null(tab.PresetSorts);
    }

    /// <summary>A8: over a silent VPN the structure failed, and only closing the tab helped.</summary>
    [Fact]
    public async Task A_structure_that_failed_is_read_again_by_F5()
    {
        var fail = true;
        App.OnDetails = () => fail ? throw new DatabaseException("no answer") : Task.CompletedTask;
        var (view, tab) = await OpenAsync(created: false);
        await view.WaitForAssertionAsync(() => Assert.Contains("no answer", view.Find(".tab-error").TextContent, StringComparison.Ordinal));

        fail = false;
        await CommandAsync(view, tab, TabCommand.Refresh);

        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<FerretGrid>()));
        Assert.Empty(view.FindAll(".tab-error"));
    }

    /// <summary>A28: a link's sort order on a column of another database went without a word.</summary>
    [Fact]
    public async Task A_link_that_names_missing_columns_says_so()
    {
        var (_, tab) = await OpenAsync(t =>
        {
            t.Sorts = [new SortSpec("WEG", false)];
            t.FitToStructure = true;
        });

        Assert.Empty(tab.Sorts);
        Assert.Contains("WEG", App.Shell.Notice?.Text, StringComparison.Ordinal);
    }

    /// <summary>KUNDEN and AUFTRAG without a foreign key; the C# model relates them, and its load ends when the source returned is done.</summary>
    private Task<(IRenderedComponent<TabView> View, TableTab Tab, TaskCompletionSource ModelRead)> OpenLinkWhileTheModelLoadsAsync(FilterCondition filter) =>
        OpenWhileTheModelLoadsAsync(
            t =>
            {
                t.AppliedFilters = [filter];
                t.SetFilterRows([filter]);
                t.FitToStructure = true;
            },
            created: false);

    private async Task<(IRenderedComponent<TabView> View, TableTab Tab, TaskCompletionSource ModelRead)> OpenWhileTheModelLoadsAsync(Action<TableTab>? before, bool created)
    {
        static PropertyExport Property(string name, string column) => new(name, "int", false, false, column, null, null, null, false, null);
        var model = new ModelExport(1, "8.0.0", "Shop.Data.ShopContext", "options", null,
        [
            new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
                [Property("Id", "ID"), Property("KundeId", "KUNDE_ID")], ["Id"], [new(["KundeId"], "Shop.Kunde", ["Id"], null, null, false)], "Auftraege"),
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null, [Property("Id", "ID")], ["Id"], [], "Kunden"),
        ]);
        App.Tables = [TestApp.Kunden, RelationFilterRowsTests.AuftragDetails.Table];
        App.OtherDetails["AUFTRAG"] = RelationFilterRowsTests.AuftragDetails;
        var read = new TaskCompletionSource();
        App.OnColumns = () => read.Task;
        var scope = await App.OpenWithProjectAsync(model, mapped: false);
        var (view, tab) = await OpenAsync(before, created, scope);
        return (view, tab, read);
    }

    /// <summary>
    /// Deep review 3.84.0 outside-input, OL1: a link's filter over a relationship of the C# model went off for good while the model still
    /// loaded, and the grid showed every row. Its conditions are fitted all the same.
    /// </summary>
    [Fact]
    public async Task A_link_over_a_relationship_of_the_model_waits_for_it()
    {
        var (view, tab, modelRead) = await OpenLinkWhileTheModelLoadsAsync(
            HasOrders(FilterCondition.Of("STATUS", FilterOperator.IsNull), FilterCondition.Of("WEG", FilterOperator.IsNull)));

        await view.WaitForAssertionAsync(() => Assert.Contains(GridText.Relation_WaitsForModel, view.Markup, StringComparison.Ordinal));
        Assert.Equal(0, Calls("create"));
        Assert.False(Assert.Single(tab.ToState([tab]).AppliedFilters).Enabled); // unchecked: a restored tab is not fitted any more
        modelRead.SetResult();

        await Wait.UntilAsync(() => Calls("create") == 1, "the grid created");
        var filter = Assert.Single(tab.AppliedFilters);
        Assert.True(filter.Enabled);
        Assert.Equal([true, false], filter.Relation!.Conditions.Select(c => c.Enabled));
        Assert.True(Assert.Single(tab.FilterRows).Enabled);
        Assert.NotNull(tab.Related.DetailsOf(RelationFilterRowsTests.AuftragDetails.Table.Ref));
        Assert.True(Assert.Single(tab.ToState([tab]).AppliedFilters).Enabled);
    }

    /// <summary>OL1: the user need not wait, and a path the model does not know either comes off as before.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_over_an_unknown_relationship_comes_off_once_nothing_is_waited_for(bool skipped)
    {
        var step = RelationFilterRowsTests.Orders with { ToColumns = [skipped ? "KUNDE_ID" : "ID"] };
        var (view, tab, modelRead) = await OpenLinkWhileTheModelLoadsAsync(FilterCondition.Over(new(RelationMatch.Has, [step], [])));
        await view.WaitForAssertionAsync(() => Assert.Contains(GridText.Relation_WaitsForModel, view.Markup, StringComparison.Ordinal));

        if (skipped)
        {
            await view.InvokeAsync(() => view.FindAll("button").Single(b => b.TextContent.Trim() == GridText.Relation_DoNotWait).ClickAsync(new()));
        }
        else
        {
            modelRead.SetResult();
        }

        await Wait.UntilAsync(() => Calls("create") == 1, "the grid created");
        Assert.False(Assert.Single(tab.AppliedFilters).Enabled);
        Assert.Contains("AUFTRAG", App.Shell.Notice?.Text, StringComparison.Ordinal);
        modelRead.TrySetResult();
    }

    /// <summary>
    /// R26, as OL1 for links: a preset over a relationship of the C# model went off for good while the model still loaded, and the grid
    /// showed every row. The tab stays as it is until then; rows edited meanwhile are the user's newer wish.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_preset_over_a_relationship_of_the_model_waits_for_it(bool editedMeanwhile)
    {
        var (view, tab, modelRead) = await OpenWhileTheModelLoadsAsync(null, created: true);
        var preset = new FilterPreset(Guid.NewGuid(), "Mit Auftrag", "KUNDEN", [HasOrders()], []);

        var applying = view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<PresetMenu>>().Instance.Parameters.Get(m => m.OnApply).InvokeAsync(new PresetChoice(preset, Append: false)));
        await Wait.UntilAsync(() => App.Shell.Notice?.Text.Contains("Mit Auftrag", StringComparison.Ordinal) == true, "the notice");
        Assert.Empty(tab.FilterRows);
        if (editedMeanwhile)
        {
            await view.InvokeAsync(() => tab.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "1")]));
        }

        modelRead.SetResult();
        await applying;

        if (editedMeanwhile)
        {
            Assert.Equal("ID", Assert.Single(tab.FilterRows).Column);
            return;
        }

        await Wait.UntilAsync(() => tab.AppliedFilters.Count == 1, "the preset applied");
        Assert.Equal((true, true), (tab.AppliedFilters[0].Enabled, tab.AppliedFilters[0].Relation is not null));
    }

    /// <summary>
    /// Cross-check of 2026-12-26, 1: a preset that waited – for the C# model or the tables of its relationships – read the rows while a cell
    /// was being edited, and the text in it was gone without a word.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_preset_that_waited_waits_for_the_cell_being_edited(bool forModel)
    {
        var (view, tab, there) = forModel ? await OpenWhileTheModelLoadsAsync(null, created: true) : await OpenWithOrdersAsync();
        var editing = _grid.Setup<bool>("isEditing", _ => true);
        editing.SetResult(true);
        var preset = new FilterPreset(Guid.NewGuid(), "Mit Auftrag", "KUNDEN", [HasOrders()], []);
        var applying = view.InvokeAsync(() => view.FindComponent<Bunit.TestDoubles.Stub<PresetMenu>>().Instance.Parameters.Get(m => m.OnApply).InvokeAsync(new PresetChoice(preset, Append: false)));
        await Wait.UntilAsync(() => forModel ? App.Shell.Notice is not null : view.FindAll(".related-loading").Count == 1, "the preset waits");
        var before = Calls("refresh");

        there.SetResult();
        await Wait.UntilAsync(() => Calls("isEditing") > 0, "the grid asked");
        await Wait.UntilAsync(
            () =>
            {
                App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                return Calls("isEditing") > 1;
            },
            "asked again");
        Assert.Equal(before, Calls("refresh"));
        Assert.Empty(tab.AppliedFilters);

        editing.SetResult(false);
        await Wait.UntilAsync(
            () =>
            {
                App.Time.Advance(WorkspaceLifecycle.TypingRecheck);
                return Calls("refresh") == before + 1;
            },
            "applied once the cell is done");
        await applying;
        Assert.Single(tab.AppliedFilters);
    }

    /// <summary>OL1: leaving the connection while the tab waits fits nothing; the next view of the tab waits again.</summary>
    [Fact]
    public async Task A_tab_left_while_it_waits_for_the_model_keeps_its_filter()
    {
        var (view, tab, modelRead) = await OpenLinkWhileTheModelLoadsAsync(HasOrders());
        await view.WaitForAssertionAsync(() => Assert.Contains(GridText.Relation_WaitsForModel, view.Markup, StringComparison.Ordinal));

        await DisposeComponentsAsync();
        modelRead.SetResult();
        await Wait.UntilAsync(() => App.Window.Shown!.Models.Mapping is not null, "the model mapped");

        Assert.True(tab.FitToStructure);
        Assert.True(Assert.Single(tab.AppliedFilters).Enabled);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }
}
