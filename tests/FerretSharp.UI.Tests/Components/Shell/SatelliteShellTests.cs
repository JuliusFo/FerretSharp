using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>The page of a tab in a window of its own (WP-115), its children stubbed (review 3.83.0 windows).</summary>
public sealed class SatelliteShellTests : ComponentTest
{
    private readonly BunitJSModuleInterop _shortcuts;

    public SatelliteShellTests()
    {
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        _shortcuts = JSInterop.SetupModule("./_content/FerretSharp.UI/js/shortcuts.js");
        _shortcuts.Mode = JSRuntimeMode.Loose;
        ComponentFactories.AddStub(type => type.Namespace?.StartsWith("FerretSharp.UI.Components", StringComparison.Ordinal) == true
                                           && type != typeof(ConnectionScopeView) && type != typeof(ConnectionLostBanner)
                                           && type != typeof(FerretSharp.UI.Components.Common.EmptyState));
    }

    /// <summary>A SQL tab of "Test" in its own window, while the main window shows "Dev".</summary>
    private async Task<(ConnectionScope Test, ConnectionScope Dev, TabSatellite Satellite)> OpenAsync()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        var satellite = App.Shell.ShowInOwnWindow(App.Shell.OpenSql()!)!;
        App.Shell.OpenSql();
        var dev = await App.OpenAsync(TestApp.Profile("Dev"));
        return (test, dev, satellite);
    }

    private IRenderedComponent<SatelliteShell> Page(TabSatellite satellite) => Render<SatelliteShell>(p => p.Add(s => s.SatelliteId, satellite.Id));

    /// <summary>A13: "Disconnect" of the banner took the connection the main window shows, at once if it had no open work.</summary>
    [Fact]
    public async Task Disconnect_in_the_banner_of_a_tab_window_disconnects_the_lost_connection()
    {
        var (test, dev, satellite) = await OpenAsync();
        test.Active.ReportLost(TestApp.LostError());
        var page = Page(satellite);

        await page.FindAll(".lost-banner button").Single(b => b.TextContent == ConnectionViewText.Connection_Disconnect).ClickAsync(new());

        Assert.Same(dev, App.Hub.Find(dev.Id));
        Assert.Null(App.Hub.Find(test.Id));
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_does_nothing_behind_a_dialog_of_the_tab_window(bool modalOpen)
    {
        await App.Shortcuts.SetAsync(ShortcutAction.CloseTab, KeyChord.Parse("ctrl+w"));
        var (_, _, satellite) = await OpenAsync();
        var page = Page(satellite);

        await page.InvokeAsync(() => page.Instance.OnShortcut("ctrl+w", modalOpen, cellEditing: false));

        Assert.Equal(modalOpen, satellite.IsOpen);
    }

    /// <summary>
    /// Deep review 3.84.0 settings-keys, SK6, SK7: a setting switched in another window showed here only with the next render, a changed
    /// key never in the tooltips. A setting no view reads while it renders draws nothing.
    /// </summary>
    [Theory]
    [InlineData("ddl", true)]
    [InlineData("links", true)]
    [InlineData("key", true)]
    [InlineData("rows", false)]
    public async Task A_tab_window_renders_when_a_setting_it_shows_changes(string changed, bool renders)
    {
        var (_, _, satellite) = await OpenAsync();
        var page = Page(satellite);
        var before = page.RenderCount;

        await (changed switch
        {
            "ddl" => App.Settings.UpdateAsync(s => s with { DdlWithoutOwner = !s.DdlWithoutOwner }, Ct),
            "links" => App.Settings.UpdateAsync(s => s with { LinkOpens = LinkTarget.Tab }, Ct),
            "key" => App.Shortcuts.SetAsync(ShortcutAction.Refresh, KeyChord.Parse("f9")),
            _ => App.Settings.UpdateAsync(s => s with { LobWordWrap = !s.LobWordWrap }, Ct),
        });
        await page.InvokeAsync(() => { }); // what the change posted has run

        Assert.Equal(renders, page.RenderCount > before);
    }

    /// <summary>SK2: before the grid loads anew – F5, "apply filters" – an open cell gives its value, in every window, on every key.</summary>
    [Fact]
    public async Task Keys_that_load_the_grid_anew_take_the_open_cell_first()
    {
        await App.Shortcuts.SetAsync(ShortcutAction.ApplyFilters, KeyChord.Parse("f9"));
        await App.Shortcuts.SetAsync(ShortcutAction.ToggleCondition, KeyChord.Parse("f8"));
        var (_, _, satellite) = await OpenAsync();

        Page(satellite);

        var first = Assert.IsAssignableFrom<IEnumerable<string>>(_shortcuts.Invocations["register"][^1].Arguments[2]);
        Assert.Equal(["ctrl+s", "ctrl+shift+enter", "f5", "f9", "f8"], first);
    }

    /// <summary>Review 3.83.0 windows, C6.</summary>
    [Fact]
    public async Task A_tab_window_tells_that_a_value_is_being_typed()
    {
        var (_, _, satellite) = await OpenAsync();
        _shortcuts.Setup<bool>("typing").SetResult(true);
        Page(satellite);

        Assert.False(await App.Lifecycle.ReturnFromSatelliteAsync(satellite));
        Assert.True(satellite.IsOpen);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task A_tab_window_follows_its_connection_into_another_window()
    {
        var (test, _, satellite) = await OpenAsync();
        var page = Page(satellite);
        var other = App.OpenWindow();
        App.Lifecycle.MoveToWindow(test, other.Window);
        App.Pump();
        await page.InvokeAsync(() => { }); // what the move itself renders is through
        await Task.Delay(100, Ct);

        other.State.Notify("nur dort");

        await page.WaitForAssertionAsync(() => Assert.Single(page.FindComponents<Bunit.TestDoubles.Stub<NoticeToast>>()));
    }

    /// <summary>Connecting from a waiting tab window asks for the password in the main window (its coming forward needs the shared dispatcher).</summary>
    [Fact]
    public async Task Connect_in_a_waiting_tab_window_asks_for_the_password_in_the_main_window()
    {
        var (test, _, satellite) = await OpenAsync();
        var profile = test.Profile!;
        await App.Connections.SaveAsync(profile, null, Ct);
        await App.Lifecycle.DisconnectAsync(test);
        App.Secrets.DeletePassword(profile.Id);
        var page = Page(satellite);

        await page.Find("button.primary").ClickAsync(new());
        App.Pump();

        Assert.Equal(profile.Id, App.Shell.PendingPassword?.Profile.Id);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task To_the_window_shows_the_workspace_of_the_tab_there()
    {
        var (test, _, satellite) = await OpenAsync();
        var first = test.Workspaces.Active!.Id;
        await test.Workspaces.CreateAsync(); // another workspace is active
        App.Pump();
        var page = Page(satellite);

        await page.Find("button.status-btn").ClickAsync(new());

        Assert.Same(test, App.Window.Current);
        Assert.Equal(first, test.Workspaces.Active!.Id);
    }
}
