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
    /// <param name="readOnly">null: as the connection dialog sets it (Prod read-only).</param>
    private async Task<(ConnectionScope Scope, IRenderedComponent<WorkspaceBadge> Badge)> RenderBadgeAsync(ConnectionKind kind, bool? readOnly = null)
    {
        var profile = TestApp.Profile("Kasse", kind);
        var scope = await App.OpenAsync(profile with { ReadOnly = readOnly ?? profile.ReadOnly });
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

    /// <summary>
    /// No lock and no button on an editable connection – on Prod made editable by the user only the badge warns, so it
    /// stays Prod (review WP-96, 2).
    /// </summary>
    [Theory]
    [InlineData(ConnectionKind.Test, false, "BEARBEITBAR")]
    [InlineData(ConnectionKind.Prod, true, "PROD · BEARBEITBAR")]
    public async Task An_editable_connection_shows_a_badge_without_a_button_marked_Prod_only_on_Prod(ConnectionKind kind, bool prod, string text)
    {
        var (_, badge) = await RenderBadgeAsync(kind, readOnly: false);

        Assert.Empty(badge.FindAll("button"));
        var span = badge.Find("span.badge.editable");
        Assert.Equal(prod, span.ClassList.Contains("badge-prod"));
        Assert.Equal(text, span.TextContent.Trim());
    }
}
