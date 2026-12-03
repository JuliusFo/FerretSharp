using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The badge at the top right (WP-10): Prod is marked, a read-only workspace says so, and a click on it only asks to
/// unlock – the confirmation dialog stands between the badge and writing on Prod.
/// </summary>
public sealed class WorkspaceBadgeTests : ComponentTest
{
    private async Task<(ConnectionScope Scope, IRenderedComponent<WorkspaceBadge> Badge)> RenderBadgeAsync(ConnectionKind kind)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", kind));
        var badge = Render<WorkspaceBadge>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .Add(b => b.Lifecycle, App.Lifecycle));
        return (scope, badge);
    }

    [Fact]
    public async Task A_click_on_the_badge_of_a_locked_Prod_workspace_asks_to_unlock_and_unlocks_nothing()
    {
        var (scope, badge) = await RenderBadgeAsync(ConnectionKind.Prod);
        var workspace = scope.Workspaces.Active!;

        var button = badge.Find("button.badge.badge-prod");
        Assert.Equal("PROD · READ-ONLY", button.TextContent.Trim());

        await button.ClickAsync(new MouseEventArgs());

        Assert.Equal(workspace.Id, App.Shell.PendingUnlock);
        Assert.False(scope.Workspaces.IsUnlocked(workspace.Id));
    }

    [Fact]
    public async Task A_click_on_the_badge_of_an_unlocked_Prod_workspace_locks_it_again()
    {
        var (scope, badge) = await RenderBadgeAsync(ConnectionKind.Prod);
        var workspace = scope.Workspaces.Active!;
        await scope.Workspaces.UnlockAsync(workspace.Id, Ct);
        badge.Render();

        var button = badge.Find("button.badge.badge-prod.unlocked");
        Assert.Equal("PROD · FREIGESCHALTET", button.TextContent.Trim());

        await button.ClickAsync(new MouseEventArgs());

        await Wait.UntilAsync(() => !scope.Workspaces.IsUnlocked(workspace.Id), "the workspace is locked again");
        Assert.Null(App.Shell.PendingUnlock);
    }

    [Fact]
    public async Task An_editable_connection_shows_a_plain_badge_without_Prod_and_without_a_button()
    {
        var (_, badge) = await RenderBadgeAsync(ConnectionKind.Test);

        Assert.Empty(badge.FindAll("button"));
        Assert.Empty(badge.FindAll(".badge-prod"));
        Assert.Equal("BEARBEITBAR", badge.Find("span.badge.editable").TextContent.Trim());
    }
}
