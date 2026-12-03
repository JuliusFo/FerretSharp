using Bunit;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The workspace bar (WP-39): pinned workspaces stand first with a pin and their key, closing one asks first, and a chip shows
/// its uncommitted work with a dot.
/// </summary>
public sealed class WorkspaceBarTests : ComponentTest
{
    private async Task<(ConnectionScope Scope, IRenderedComponent<WorkspaceBar> Bar)> RenderBarAsync(int workspaces)
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        for (var i = 1; i < workspaces; i++)
        {
            await scope.Workspaces.CreateAsync();
        }

        App.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active?.Id, scope.Active.Schema!);
        var bar = Render<WorkspaceBar>(p => p
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .Add(b => b.Lifecycle, App.Lifecycle));
        return (scope, bar);
    }

    private static string[] Names(IRenderedComponent<WorkspaceBar> bar) => [.. bar.FindAll(".ws .ws-name").Select(e => e.TextContent)];

    [Fact]
    public async Task A_pinned_workspace_stands_first_with_its_pin_and_key_and_its_close_button_asks_first()
    {
        var (scope, bar) = await RenderBarAsync(3);
        var third = scope.Workspaces.Open[2];

        scope.Workspaces.SetPinned(third.Id, true);

        await bar.WaitForAssertionAsync(() => Assert.Equal(["Workspace 3", "Workspace 1", "Workspace 2"], Names(bar)));
        var chip = bar.Find($".ws[data-workspace='{third.Id}']");
        Assert.True(chip.ClassList.Contains("pinned"));
        Assert.NotNull(chip.QuerySelector(".ws-pin"));
        var key = Shortcuts.Label(ShortcutAction.SwitchWorkspace1)!;
        Assert.Contains(key, chip.GetAttribute("title"), StringComparison.Ordinal);

        await chip.QuerySelector(".ws-close")!.ClickAsync(new MouseEventArgs());

        Assert.Equal(third.Id, App.Lifecycle.ConfirmClosePinned);
        Assert.True(scope.Workspaces.Find(third.Id)!.IsOpen);
    }

    [Fact]
    public async Task A_middle_click_on_an_unpinned_workspace_closes_it_without_a_question()
    {
        var (scope, bar) = await RenderBarAsync(2);
        var second = scope.Workspaces.Open[1];

        await bar.Find($".ws[data-workspace='{second.Id}']").MouseUpAsync(new MouseEventArgs { Button = 1 });

        Assert.Null(App.Lifecycle.ConfirmClosePinned);
        Assert.False(scope.Workspaces.Find(second.Id)!.IsOpen);
    }

    /// <summary>The dot comes with uncommitted work and goes with it; a workspace without work has none.</summary>
    [Fact]
    public async Task A_chip_shows_a_dot_while_its_workspace_has_uncommitted_work()
    {
        var (scope, bar) = await RenderBarAsync(2);
        Assert.Empty(bar.FindAll(".ws-tx"));

        var tab = App.AddPendingWork(scope);
        bar.Render();

        var dot = bar.Find($".ws[data-workspace='{tab.WorkspaceId}'] .ws-tx .dot");
        Assert.True(dot.ClassList.Contains("pending"));
        Assert.Single(bar.FindAll(".ws-tx"));
    }

    private ShortcutService Shortcuts => Services.GetRequiredService<ShortcutService>();
}
