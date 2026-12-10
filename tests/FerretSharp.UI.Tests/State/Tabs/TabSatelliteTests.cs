using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// A tab in a window of its own (WP-115, decisions of the user 2026-12-09/10): it leaves the bar but stays in its workspace,
/// belongs to the window of its connection, comes back into the bar when its window closes, and its window closes with it.
/// </summary>
public sealed class TabSatelliteTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static readonly TableSummary Auftraege = new("APP_USER", "AUFTRAEGE", TableKind.Table);

    private TabSatellites Satellites => _app.Shell.Work.Satellites;

    /// <summary>Three SQL tabs in a row, the middle one active.</summary>
    private async Task<(ConnectionScope Scope, SqlTab A, SqlTab B, SqlTab C)> ThreeTabsAsync()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var a = _app.Shell.OpenSql()!;
        var b = _app.Shell.OpenSql()!;
        var c = _app.Shell.OpenSql()!;
        _app.Shell.ActivateTab(b);
        return (scope, a, b, c);
    }

    [Fact]
    public async Task A_tab_in_its_own_window_leaves_the_bar_but_stays_in_its_workspace()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        TabSatellite? opened = null;
        Satellites.Opened += s => opened = s;

        var satellite = _app.Shell.ShowInOwnWindow(b)!;

        Assert.Same(satellite, opened);
        Assert.Same(satellite, b.Satellite);
        Assert.True(satellite.IsOpen);
        Assert.Equal([a, b, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.Equal([a, c], _app.WorkspaceOf(scope).Bar.ToList<WorkspaceTab>());
        Assert.Same(c, _app.Shell.ActiveTab); // the tab on its right
        Assert.Equal([satellite], Satellites.Open);
    }

    [Fact]
    public async Task The_last_tab_of_the_bar_hands_over_to_the_one_on_its_left()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        _app.Shell.ActivateTab(c);

        _app.Shell.ShowInOwnWindow(c);
        Assert.Same(b, _app.Shell.ActiveTab);

        _app.Shell.ShowInOwnWindow(b);
        _app.Shell.ShowInOwnWindow(a);
        Assert.Null(_app.Shell.ActiveTab);
        Assert.Empty(_app.WorkspaceOf(scope).Bar);
    }

    [Fact]
    public async Task Activating_a_tab_in_its_own_window_brings_that_window_forward_and_leaves_the_bar_as_it_is()
    {
        var (_, a, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(a)!;
        TabSatellite? forward = null;
        Satellites.FocusRequested += s => forward = s;

        _app.Shell.ActivateTab(a, showExplorer: true);

        Assert.Same(satellite, forward);
        Assert.Same(b, _app.Shell.ActiveTab);
        Assert.False(_app.WorkspaceOf(_app.Window.Current!).Activate(a));
    }

    [Fact]
    public async Task Showing_a_tab_in_its_own_window_twice_brings_the_open_one_forward()
    {
        var (_, _, b, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        TabSatellite? forward = null;
        Satellites.FocusRequested += s => forward = s;

        Assert.Same(satellite, _app.Shell.ShowInOwnWindow(b));
        Assert.Same(satellite, forward);
        Assert.Single(Satellites.Open);
    }

    [Fact]
    public async Task Closing_its_window_puts_the_tab_back_at_its_place_and_makes_it_active()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(b)!;
        TabSatellite? closed = null;
        Satellites.Closed += s => closed = s;

        _app.Shell.Work.Return(satellite, _app.Hub);

        Assert.Same(satellite, closed);
        Assert.False(satellite.IsOpen);
        Assert.Null(b.Satellite);
        Assert.Equal([a, b, c], _app.WorkspaceOf(scope).Bar.ToList<WorkspaceTab>());
        Assert.Same(b, _app.Shell.ActiveTab);
        Assert.Empty(Satellites.Open);
    }

    [Fact]
    public async Task Closing_the_tab_closes_its_window()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(a)!;
        TabSatellite? closed = null;
        Satellites.Closed += s => closed = s;

        _app.Lifecycle.CloseTab(a);

        Assert.Same(satellite, closed);
        Assert.False(satellite.IsOpen);
        Assert.Equal([b, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.Same(b, _app.Shell.ActiveTab);
    }

    [Fact]
    public async Task Disconnecting_closes_the_windows_of_its_tabs()
    {
        var (scope, a, _, _) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(a)!;

        await _app.Lifecycle.DisconnectAsync(scope);
        _app.Pump();

        Assert.False(satellite.IsOpen);
        Assert.Empty(Satellites.Open);
    }

    [Fact]
    public async Task The_bar_commands_leave_a_tab_in_its_own_window_open()
    {
        var (scope, a, b, c) = await ThreeTabsAsync();
        var satellite = _app.Shell.ShowInOwnWindow(c)!;

        _app.Lifecycle.CloseTabs(a, TabCloseScope.Others);

        Assert.Equal([a, c], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.True(satellite.IsOpen);
        Assert.Same(a, _app.Shell.ActiveTab);
        Assert.DoesNotContain(b, _app.WorkspaceOf(scope).Tabs);
    }

    [Fact]
    public async Task A_preview_tab_in_its_own_window_stays_open()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenTable(TestApp.Kunden);
        var preview = _app.Shell.Jump(Auftraege, [FilterCondition.Of("ID", FilterOperator.Equals, "113")])!;
        Assert.True(preview.IsPreview);

        _app.Shell.ShowInOwnWindow(preview);

        Assert.False(preview.IsPreview);
    }

    [Fact]
    public async Task A_satellite_goes_along_when_its_connection_moves_and_comes_back_in_the_new_window()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var sql = _app.Shell.OpenSql()!;
        var satellite = _app.Shell.ShowInOwnWindow(sql)!;

        _app.Hub.Move(test, other.Window);
        _app.Pump();

        Assert.True(satellite.IsOpen);
        Assert.DoesNotContain(sql, other.State.ActiveWorkspace!.Bar);
        Assert.True(Satellites.FocusedIn(_app.Window, _app.Hub) is false);

        satellite.Focused = true;
        Assert.True(Satellites.FocusedIn(other.Window, _app.Hub));
        Assert.False(Satellites.FocusedIn(_app.Window, _app.Hub));

        _app.Shell.Work.Return(satellite, _app.Hub);

        Assert.Same(sql, other.State.ActiveTab);
        Assert.False(satellite.Focused);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
