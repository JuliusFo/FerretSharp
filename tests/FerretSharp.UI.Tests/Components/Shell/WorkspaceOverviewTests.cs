using Bunit;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The workspace overview in the dock (WP-39): a tab of another workspace opens there, notes are kept as typed, and a closed
/// workspace is listed apart and opened again.
/// </summary>
public sealed class WorkspaceOverviewTests : ComponentTest
{
    private async Task<(ConnectionScope Scope, IRenderedComponent<WorkspaceOverview> Overview)> RenderOverviewAsync(int workspaces)
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        for (var i = 1; i < workspaces; i++)
        {
            await scope.Workspaces.CreateAsync();
        }

        App.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active?.Id, scope.Active.Schema!);
        var overview = Render<WorkspaceOverview>(p => p
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Window)
            .AddCascadingValue(App.Shell)
            .Add(o => o.Lifecycle, App.Lifecycle));
        return (scope, overview);
    }

    private static string Card(Guid workspaceId) => $".wso-card[data-workspace='{workspaceId}']";

    [Fact]
    public async Task A_click_on_a_tab_of_another_workspace_activates_that_workspace_on_that_tab()
    {
        var (scope, overview) = await RenderOverviewAsync(2);
        var (first, second) = (scope.Workspaces.Open[0], scope.Workspaces.Open[1]);
        scope.Workspaces.Activate(first.Id);
        var tabs = App.Shell.FindWorkspace(second.Id)!;
        var sql = new SqlTab(second.Id, "SQL 7");
        tabs.Add(new SqlTab(second.Id, "SQL 6"));
        tabs.Add(sql);
        overview.Render();

        var button = overview.FindAll($"{Card(second.Id)} .wso-tab").Single(b => b.TextContent.Trim() == "SQL 7");
        await button.ClickAsync(new MouseEventArgs());

        Assert.Equal(second.Id, scope.Workspaces.Active!.Id);
        Assert.Same(sql, tabs.ActiveTab);
        Assert.True(sql.Visited);
    }

    [Fact]
    public async Task Notes_are_kept_as_typed_and_the_pin_toggles()
    {
        var (scope, overview) = await RenderOverviewAsync(1);
        var workspace = scope.Workspaces.Open[0];

        await overview.Find($"{Card(workspace.Id)} textarea.wso-notes").InputAsync(new ChangeEventArgs { Value = "Ticket 4711\nnoch offen" });
        await overview.Find($"{Card(workspace.Id)} .wso-pin").ClickAsync(new MouseEventArgs());

        var stored = scope.Workspaces.Find(workspace.Id)!;
        Assert.Equal("Ticket 4711\nnoch offen", stored.Notes);
        Assert.True(stored.IsPinned);
        await overview.WaitForAssertionAsync(() => Assert.Equal("true", overview.Find($"{Card(workspace.Id)} .wso-pin").GetAttribute("aria-pressed")));
    }

    [Fact]
    public async Task A_closed_workspace_is_listed_apart_and_its_name_opens_it_again()
    {
        var (scope, overview) = await RenderOverviewAsync(2);
        var second = scope.Workspaces.Open[1];
        await scope.Workspaces.CloseAsync(second.Id);

        var card = await overview.WaitForElementAsync($"{Card(second.Id)}.closed");
        Assert.Null(card.QuerySelector(".wso-key")); // a closed workspace has no key
        await card.QuerySelector(".wso-name")!.ClickAsync(new MouseEventArgs());

        Assert.True(scope.Workspaces.Find(second.Id)!.IsOpen);
        Assert.Equal(second.Id, scope.Workspaces.Active!.Id);
    }
}
