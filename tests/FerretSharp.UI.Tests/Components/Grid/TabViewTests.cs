using Bunit;
using Bunit.TestDoubles;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// What a table tab's view decides itself, its children stubbed. fix-detail-pane-close: the ✕ in the detail pane closed it in
/// its state, but the tab's view – which decides whether the pane is there – did not hear of it, so the pane stayed until the
/// tab rendered for something else (a right-click).
/// </summary>
public sealed class TabViewTests : ComponentTest
{
    private static readonly ForeignKeyInfo AuftragKunde = new(
        "FK_AUFTRAG_KUNDE", new TableRef("APP_USER", "AUFTRAG"), ["KUNDE_ID"], new TableRef("APP_USER", "KUNDEN"), ["ID"], FkSource.Declared);

    private static readonly TableSummary AuftragTable = new("APP_USER", "AUFTRAG", TableKind.Table);

    /// <summary>The view and the children it holds by <c>@ref</c> (a stub cannot be cast to them); every other child is stubbed.</summary>
    private static readonly HashSet<Type> Referenced =
        [typeof(TabView), typeof(FerretGrid), typeof(TabFooter), typeof(ColumnJump), typeof(ConditionBar), typeof(ColumnsView), typeof(RowFormPanel)];

    private readonly TestFolder _folder = new();

    public TabViewTests()
    {
        App.Tables = [TestApp.Kunden, AuftragTable];
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConditionHistoryStore(_folder.Combine("condition-history")));
        // What the grid injects: it renders itself, a child held by @ref cannot be stubbed.
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
        ComponentFactories.AddStub(type => type.Namespace?.StartsWith("FerretSharp.UI.Components", StringComparison.Ordinal) == true
                                           && !Referenced.Contains(type));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_view_follows_the_detail_pane_opened_or_closed_from_outside_it(bool open)
    {
        App.ForeignKeys = [AuftragKunde];
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var host = App.Shell.OpenTable(TestApp.Kunden)!;
        var pane = host.Detail!;
        pane.Show(AuftragTable, new FkLink(AuftragKunde, JumpDirection.Incoming), [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1")], open: !open);
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, host));
        // The structure is there (the grid shows): before, the view has no place for the pane at all, and the render the
        // structure brings would show a pane opened meanwhile without the fix (review fix-detail-pane-close).
        await view.WaitForAssertionAsync(() =>
        {
            Assert.True(view.HasComponent<FerretGrid>());
            Assert.Equal(!open, view.HasComponent<Stub<DetailPaneView>>());
        });

        pane.SetOpen(open); // what the pane's ✕ does, from inside the pane

        await view.WaitForAssertionAsync(() => Assert.Equal(open, view.HasComponent<Stub<DetailPaneView>>()));
    }

    /// <summary>
    /// Review 3.83.0, A11: a tab's own window has no dock (ADR 0066). "Form" there did nothing to see – it opened the form in the
    /// main window beside another tab and kept that in the settings.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_form_is_offered_only_where_there_is_a_dock(bool ownWindow)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        if (ownWindow)
        {
            Assert.NotNull(App.Shell.ShowInOwnWindow(tab));
        }

        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<FerretGrid>()));

        Assert.Equal(!ownWindow, view.FindAll("button").Any(b => b.TextContent.Contains(SchemaViewText.Tab_Form, StringComparison.Ordinal)));
        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.OnFormRequested.InvokeAsync(new FerretGrid.FormRequest(null, [])));
        Assert.Equal(ownWindow ? DockPanel.None : DockPanel.Form, App.Shell.Dock);
    }

    /// <summary>
    /// WP-86: a tab waiting for its structure behind the C# model's read of the columns says so, and only meanwhile; WP-88 the
    /// same behind the column search of the quick open box.
    /// </summary>
    [Theory]
    [InlineData(DbAction.ModelLoad)]
    [InlineData(DbAction.ColumnSearch)]
    public async Task The_structure_wait_names_the_read_of_the_columns_while_it_holds_the_explorer_session(DbAction holder)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var release = new TaskCompletionSource();
        App.OnDetails = () => release.Task;
        App.ExplorerHeldFor = holder;
        var expected = holder == DbAction.ModelLoad ? SchemaViewText.Tab_LoadingStructureBehindModel : SchemaViewText.Tab_LoadingStructureBehindColumnSearch;
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, App.Shell.OpenTable(TestApp.Kunden)!));

        await view.WaitForAssertionAsync(() =>
            Assert.Contains(expected, view.Find(".structure-loading").TextContent, StringComparison.Ordinal));
        App.ExplorerHeldFor = null; // the read of the columns is done: the structure's own read runs
        await view.WaitForAssertionAsync(() =>
            Assert.Equal(SchemaViewText.Tab_LoadingStructure, view.Find(".structure-loading").TextContent.Trim()));
        release.SetResult();

        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<FerretGrid>()));
    }

    /// <summary>
    /// WP-119: the switch for INVISIBLE columns is there only for a table that hides some; it shows them in the grid that is
    /// there – without reading the rows again – and stays with the tab. A jump to a hidden column shows them too.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invisible_columns_show_by_the_switch_or_a_jump(bool jump)
    {
        ColumnInfo id = App.KundenDetails.Columns[0];
        App.KundenDetails = App.KundenDetails with { Columns = [id, id with { Name = "INTERN", Nullable = true, IsInvisible = true, Position = 2 }] };
        var grid = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, tab));
        await Wait.UntilAsync(() => grid.Invocations["create"].Count == 1, "the grid created");
        Assert.Equal([false, true], ((IEnumerable<GridColumn>)grid.Invocations["create"][0].Arguments[2]!).Select(c => c.Hidden));
        await view.InvokeAsync(() => { }); // the rest of the first render after creating the grid has run
        AngleSharp.Dom.IElement Toggle() => view.FindAll(".tab-toolbar button").Single(b => b.TextContent.Trim() == TextFormat.Format(GridText.Grid_InvisibleToggle, 1));
        Assert.Equal("false", Toggle().GetAttribute("aria-pressed"));

        await (jump ? view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.JumpToColumnAsync(1)) : Toggle().ClickAsync(new()));

        Assert.True(tab.ShowInvisible);
        var update = Assert.Single(grid.Invocations["updateColumns"]);
        Assert.DoesNotContain((IEnumerable<GridColumn>)update.Arguments[1]!, c => c.Hidden);
        Assert.Empty(grid.Invocations["reload"]);
        Assert.Equal(jump ? 1 : 0, grid.Invocations["jumpToColumn"].Count);

        // Hiding ends an open cell editor first – its value went with the column (E2E). Refused, the columns stay.
        var finish = grid.Setup<bool?>("finishEdit", _ => true);
        var refused = Toggle().ClickAsync(new());
        finish.SetResult(false);
        await refused;
        Assert.True(tab.ShowInvisible);

        finish.SetResult(true);
        await Toggle().ClickAsync(new());
        Assert.False(tab.ShowInvisible);
        Assert.Equal([false, true], ((IEnumerable<GridColumn>)grid.Invocations["updateColumns"][1].Arguments[1]!).Select(c => c.Hidden));
    }

    /// <summary>
    /// Review WP-119: the switch clicked while the grid is still being created was on, but the columns stayed hidden – the grid
    /// had got them before, and nothing told it afterwards.
    /// </summary>
    [Fact]
    public async Task The_switch_for_invisible_columns_counts_while_the_grid_is_created()
    {
        ColumnInfo id = App.KundenDetails.Columns[0];
        App.KundenDetails = App.KundenDetails with { Columns = [id, id with { Name = "INTERN", Nullable = true, IsInvisible = true, Position = 2 }] };
        var grid = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        var create = grid.SetupVoid("create", _ => true);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, tab));
        await Wait.UntilAsync(() => grid.Invocations["create"].Count == 1, "the grid being created");

        await view.InvokeAsync(() => view.FindComponent<FerretGrid>().Instance.ShowInvisibleAsync(true));
        Assert.Empty(grid.Invocations["updateColumns"]);
        create.SetVoidResult();

        await Wait.UntilAsync(() => grid.Invocations["updateColumns"].Count == 1, "the columns shown");
        Assert.DoesNotContain((IEnumerable<GridColumn>)grid.Invocations["updateColumns"][0].Arguments[1]!, c => c.Hidden);
    }

    /// <summary>
    /// WP-88: a column asked for by the quick open box is jumped to once the grid is created, in a new tab and in one that is
    /// open already, and only once.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_grid_jumps_to_the_column_the_quick_open_box_asked_for(bool openAlready)
    {
        var grid = JSInterop.SetupModule("./_content/FerretSharp.UI/js/grid.js");
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        var tab = App.Shell.OpenTable(workspace, TestApp.Kunden, TabMode.Data, jumpToColumn: openAlready ? null : "ID")!;
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, tab));
        // Creating the grid renders nothing: wait for the calls themselves, not for a render
        await Wait.UntilAsync(() => grid.Invocations["create"].Count == 1, "the grid created");
        if (openAlready)
        {
            await view.InvokeAsync(() => { }); // the rest of the first render after creating the grid has run
            Assert.Empty(grid.Invocations["jumpToColumn"]);
            Assert.Same(tab, App.Shell.OpenTable(workspace, TestApp.Kunden, TabMode.Data, jumpToColumn: "ID"));
            view.Render(); // the shell renders its tabs on the change
        }

        await Wait.UntilAsync(() => grid.Invocations["jumpToColumn"].Count == 1, "the jump");
        Assert.Equal("c0", grid.Invocations["jumpToColumn"][0].Arguments[1]);
        Assert.Null(tab.JumpToColumn);
        view.Render();
        Assert.Single(grid.Invocations["jumpToColumn"]);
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
