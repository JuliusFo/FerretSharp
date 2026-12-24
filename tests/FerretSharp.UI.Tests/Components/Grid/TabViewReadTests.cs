using Bunit;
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

    private async Task<(IRenderedComponent<TabView> View, TableTab Tab)> OpenAsync(Action<TableTab>? before = null, bool created = true)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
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

    /// <summary>
    /// Code review WP-80, 11: a relation filter waits for the structure of its table – visibly, and the user can end the wait. Applied
    /// again once the table is there, the grid reads.
    /// </summary>
    [Fact]
    public async Task Applying_a_relation_filter_says_that_it_waits_for_its_table()
    {
        App.Tables = [TestApp.Kunden, RelationFilterRowsTests.AuftragDetails.Table];
        App.ForeignKeys = [RelationFilterRowsTests.AuftragKunde];
        App.OtherDetails["AUFTRAG"] = RelationFilterRowsTests.AuftragDetails;
        var (view, tab) = await OpenAsync();
        var there = new TaskCompletionSource();
        App.OnDetails = () => there.Task;
        tab.AddFilterRow(new FilterRow { Relation = new RelationRow([RelationFilterRowsTests.Orders]) });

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
