using Bunit;
using FerretSharp.Core.Connections;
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
            .AddCascadingValue(App.Window)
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
        bar.Render(); // as the shell does, which follows the workspaces of its window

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

    private async Task<(ConnectionScope Prod, ConnectionScope Dev, IRenderedComponent<WorkspaceBar> Bar)> RenderConnectionsAsync()
    {
        await App.Settings.UpdateAsync(s => s with { ConnectionsInBar = true }, Ct);
        var prod = await App.OpenAsync(TestApp.Profile("ERP", ConnectionKind.Prod));
        var dev = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        await dev.Workspaces.CreateAsync();
        App.Pump();
        var bar = Render<WorkspaceBar>(p => p
            .AddCascadingValue(App.Window)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(b => b.Lifecycle, App.Lifecycle));
        return (prod, dev, bar);
    }

    private static string Chip(Guid workspaceId) => $".ws[data-workspace='{workspaceId}']";

    [Fact]
    public async Task The_open_connections_stand_side_by_side_with_their_environment_and_workspaces()
    {
        var (prod, dev, bar) = await RenderConnectionsAsync();

        var groups = bar.FindAll(".ws-group");
        Assert.Equal(["ERP", "Kasse"], groups.Select(g => g.QuerySelector(".ws-head-name")!.TextContent.Trim()));
        Assert.Equal([1, 2], groups.Select(g => g.QuerySelectorAll(".ws").Length));
        Assert.True(groups[0].QuerySelector(".ws-head")!.ClassList.Contains("env-prod"));
        Assert.False(groups[1].QuerySelector(".ws-head")!.ClassList.Contains("env-prod"));
        Assert.True(groups[1].ClassList.Contains("shown"));
        Assert.Equal(dev.Workspaces.Active!.Id.ToString(), Assert.Single(bar.FindAll(".ws.active")).GetAttribute("data-workspace"));

        // The keys count over the whole bar.
        Assert.Contains(Shortcuts.Label(ShortcutAction.SwitchWorkspace1)!, bar.Find(Chip(prod.Workspaces.Open[0].Id)).GetAttribute("title"), StringComparison.Ordinal);
        Assert.Contains(Shortcuts.Label(ShortcutAction.SwitchWorkspace3)!, bar.Find(Chip(dev.Workspaces.Open[1].Id)).GetAttribute("title"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_click_on_a_workspace_of_another_connection_shows_it_and_the_second_one_renames_it()
    {
        var (_, dev, bar) = await RenderConnectionsAsync();
        var first = App.Window.Open[0];
        App.Shell.ShowConnections();
        var chip = Chip(first.Workspaces.Open[0].Id);

        await bar.Find(chip).ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.Same(first, App.Window.Current);
        Assert.Equal(ShellPage.Explorer, App.Shell.Page);

        await bar.Find(chip).ClickAsync(new MouseEventArgs { Detail = 2 });

        Assert.NotNull(bar.Find(chip).QuerySelector("input.ws-rename"));

        await bar.FindAll(".ws-head")[1].ClickAsync(new MouseEventArgs());

        Assert.Same(dev, App.Window.Current);
    }

    [Fact]
    public async Task The_x_of_a_connections_last_workspace_disconnects_it_but_not_as_the_second_click()
    {
        var (prod, dev, bar) = await RenderConnectionsAsync();
        var last = prod.Workspaces.Open[0].Id;

        await bar.Find($"{Chip(last)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 2 });
        await bar.Find(Chip(last)).MouseUpAsync(new MouseEventArgs { Button = 1, Detail = 2 });
        Assert.Contains(prod, App.Window.Open);

        await bar.Find($"{Chip(last)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.Equal([dev], App.Window.Open);

        // One left: the bar of its workspaces, as without the setting.
        bar.Render();
        Assert.Empty(bar.FindAll(".ws-head"));
        Assert.Equal(2, bar.FindAll(".ws").Count);
    }

    /// <summary>
    /// Review WP-121: the first click on a folded name unfolds its group, and the second one landed on a × or a chip there.
    /// </summary>
    [Fact]
    public async Task The_second_click_of_a_double_click_on_a_connections_name_closes_and_renames_nothing()
    {
        var (_, dev, bar) = await RenderConnectionsAsync();
        var chip = Chip(dev.Workspaces.Open[0].Id);
        await bar.Find(chip).ClickAsync(new MouseEventArgs { Detail = 1 }); // some time before

        await bar.FindAll(".ws-head")[1].ClickAsync(new MouseEventArgs { Detail = 1 });
        await bar.Find($"{chip} .ws-close").ClickAsync(new MouseEventArgs { Detail = 2 });
        await bar.Find(chip).ClickAsync(new MouseEventArgs { Detail = 2 });

        Assert.Equal(2, dev.Workspaces.Open.Count);
        Assert.Empty(bar.FindAll(".ws-rename"));
    }

    /// <summary>With one connection left the bar is that of its workspaces again: there the second click closes – but not one of another connection.</summary>
    [Fact]
    public async Task The_second_click_after_disconnecting_does_not_close_a_workspace_of_the_next_connection()
    {
        var (prod, dev, bar) = await RenderConnectionsAsync();
        await bar.Find($"{Chip(prod.Workspaces.Open[0].Id)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 1 });
        Assert.Equal([dev], App.Window.Open);
        bar.Render();
        var close = $"{Chip(dev.Workspaces.Open[0].Id)} .ws-close";

        await bar.Find(close).ClickAsync(new MouseEventArgs { Detail = 2 });
        Assert.Equal(2, dev.Workspaces.Open.Count);

        await dev.Workspaces.CreateAsync();
        bar.Render();
        await bar.Find(close).ClickAsync(new MouseEventArgs { Detail = 1 });
        bar.Render();
        await bar.Find($"{Chip(dev.Workspaces.Open[0].Id)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 2 });
        Assert.Single(dev.Workspaces.Open);
    }

    [Fact]
    public async Task Renaming_from_the_menu_of_a_chip_in_the_background_shows_its_connection_first()
    {
        var (prod, _, bar) = await RenderConnectionsAsync();
        var chip = Chip(prod.Workspaces.Open[0].Id);

        await bar.Find($"{chip} .ws-more").ClickAsync(new MouseEventArgs());
        await bar.FindAll($"{chip} .menu-item").First(b => b.TextContent.Trim() == "Umbenennen").ClickAsync(new MouseEventArgs());

        Assert.Same(prod, App.Window.Current);
        Assert.NotNull(bar.Find(chip).QuerySelector("input.ws-rename"));
    }

    /// <summary>The bar goes with the last connection and comes back as a new element: dom.js knows nothing of it yet.</summary>
    [Fact]
    public async Task The_script_is_installed_once_for_every_new_bar()
    {
        var (scope, bar) = await RenderBarAsync(1);
        int Installed() => JSInterop.Invocations.Count(i => i.Identifier == "workspaceBar");
        await bar.WaitForAssertionAsync(() => Assert.Equal(1, Installed()));
        bar.Render();
        Assert.Equal(1, Installed());

        await App.Lifecycle.DisconnectAsync(scope);
        bar.Render();
        Assert.Empty(bar.FindAll(".workspaces"));
        await App.OpenAsync(TestApp.Profile("Kasse"));
        bar.Render();

        await bar.WaitForAssertionAsync(() => Assert.Equal(2, Installed()));
    }

    [Fact]
    public async Task Disconnecting_from_the_bar_asks_about_uncommitted_work_first()
    {
        var (prod, dev, bar) = await RenderConnectionsAsync();
        await dev.Workspaces.CloseAsync(dev.Workspaces.Open[0].Id);
        App.Pump();
        App.AddPendingWork(dev);
        bar.Render();

        await bar.Find($"{Chip(dev.Workspaces.Open[0].Id)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.NotNull(App.Lifecycle.PendingLeave);
        Assert.Equal([prod, dev], App.Window.Open);
    }

    /// <summary>The dialog serves the shown connection only: asked in the background, it came up later, unasked.</summary>
    [Fact]
    public async Task What_a_chip_in_the_background_asks_shows_its_workspace_first()
    {
        var (prod, dev, bar) = await RenderConnectionsAsync();
        var second = dev.Workspaces.Open[1].Id;
        dev.Workspaces.SetPinned(second, true);
        App.Window.Show(prod);
        bar.Render();

        await bar.Find($"{Chip(second)} .ws-close").ClickAsync(new MouseEventArgs { Detail = 1 });

        Assert.Equal(second, App.Lifecycle.ConfirmClosePinned);
        Assert.Same(dev, App.Window.Current);
        Assert.Equal(second, dev.Workspaces.Active!.Id);
    }

    [Fact]
    public async Task A_lost_connection_in_the_background_says_so_at_its_name()
    {
        var (prod, _, bar) = await RenderConnectionsAsync();
        Assert.Empty(bar.FindAll(".ws-head .lost"));

        prod.Active.ReportLost(TestApp.LostError());
        bar.Render();

        Assert.NotNull(bar.FindAll(".ws-head")[0].QuerySelector(".connected-tag.lost"));
        Assert.NotNull(bar.FindAll(".ws-head")[0].QuerySelector(".dot.err"));
    }

    [Fact]
    public async Task Switching_the_setting_changes_the_bar_at_once()
    {
        var (_, _, bar) = await RenderConnectionsAsync();

        await App.Settings.UpdateAsync(s => s with { ConnectionsInBar = false }, Ct);

        await bar.WaitForAssertionAsync(() => Assert.Empty(bar.FindAll(".ws-head")));
        Assert.Equal(2, bar.FindAll(".ws").Count);
    }

    private ShortcutService Shortcuts => Services.GetRequiredService<ShortcutService>();
}
