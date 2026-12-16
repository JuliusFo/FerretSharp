using Bunit;
using Bunit.TestDoubles;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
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

    /// <summary>WP-86: a tab waiting for its structure behind the C# model's read of the columns says so, and only meanwhile.</summary>
    [Fact]
    public async Task The_structure_wait_names_the_model_while_it_holds_the_explorer_session()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var release = new TaskCompletionSource();
        App.OnDetails = () => release.Task;
        App.ExplorerHeldFor = DbAction.ModelLoad;
        var view = Render<TabView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, App.Shell.OpenTable(TestApp.Kunden)!));

        await view.WaitForAssertionAsync(() =>
            Assert.Contains(SchemaViewText.Tab_LoadingStructureBehindModel, view.Find(".structure-loading").TextContent, StringComparison.Ordinal));
        App.ExplorerHeldFor = null; // the model is done: the structure's own read runs
        await view.WaitForAssertionAsync(() =>
            Assert.Equal(SchemaViewText.Tab_LoadingStructure, view.Find(".structure-loading").TextContent.Trim()));
        release.SetResult();

        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<FerretGrid>()));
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
