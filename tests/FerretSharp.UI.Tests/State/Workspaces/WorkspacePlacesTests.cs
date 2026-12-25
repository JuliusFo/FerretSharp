using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The places in the workspace bar (WP-121): of the shown connection, or with the setting of every open one of the window –
/// and Ctrl+1 … 9 and the × that go by them.
/// </summary>
public sealed class WorkspacePlacesTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private Task ShowConnectionsAsync() => _app.Settings.UpdateAsync(s => s with { ConnectionsInBar = true }, CancellationToken.None);

    private string[] Places(ShellWindow? window = null) =>
        [.. WorkspacePlaces.Of(window ?? _app.Window, _app.Settings.Current).Select(p => $"{p.Connection.Profile!.Name}/{p.Workspace.Name}")];

    [Fact]
    public async Task Off_the_places_are_those_of_the_shown_connection()
    {
        await _app.OpenAsync(TestApp.Profile("A"));
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        await b.Workspaces.CreateAsync();

        Assert.Equal(["B/Workspace 1", "B/Workspace 2"], Places());
    }

    [Fact]
    public async Task On_they_run_over_the_connections_as_opened_whichever_is_shown_with_the_pinned_ones_first_in_each()
    {
        await ShowConnectionsAsync();
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        var second = await b.Workspaces.CreateAsync();
        b.Workspaces.SetPinned(second.Id, true);
        string[] expected = ["A/Workspace 1", "B/Workspace 2", "B/Workspace 1"];

        Assert.Equal(expected, Places());
        _app.Window.Show(a);
        Assert.Equal(expected, Places());
    }

    [Fact]
    public async Task On_only_the_connections_of_the_own_window_count()
    {
        await ShowConnectionsAsync();
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("A"));
        await _app.OpenInAsync(other.Window, TestApp.Profile("B"));
        await _app.OpenInAsync(other.Window, TestApp.Profile("C"));

        Assert.Equal(["A/Workspace 1"], Places());
        Assert.False(WorkspacePlaces.ShowsConnections(_app.Window, _app.Settings.Current));
        Assert.Equal(["B/Workspace 1", "C/Workspace 1"], Places(other.Window));
    }

    [Fact]
    public async Task A_key_leads_to_the_workspace_of_another_connection_also_from_one_that_is_not_connected()
    {
        await ShowConnectionsAsync();
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var failing = TestApp.Profile("B");
        _app.Secrets.SetPassword(failing.Id, "pw");
        _app.FailOpen = () => new InvalidOperationException("down");
        var b = _app.Window.Show(failing);
        await b.Active.ConnectAsync(failing, CancellationToken.None);
        _app.Pump();
        Assert.False(b.Active.IsConnected);

        _app.Controller.RunAction(ShortcutAction.SwitchWorkspace1);

        Assert.Same(a, _app.Window.Current);
        Assert.Equal(ShellPage.Explorer, _app.Shell.Page);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_workspace_disconnects_only_when_asked_for(bool lastDisconnects)
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var last = a.Workspaces.Open[0].Id;
        a.Workspaces.SetPinned(last, true);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(last, lastDisconnects);

        Assert.Equal(lastDisconnects, _app.Window.Open.Count == 0);
        Assert.Null(_app.Lifecycle.ConfirmClosePinned); // it stays saved as open

        if (lastDisconnects)
        {
            var again = await _app.OpenAsync(TestApp.Profile("A") with { Id = a.Id });
            Assert.True(again.Workspaces.Find(last) is { IsOpen: true, IsPinned: true });
        }
    }

    /// <summary>The grid takes a typed value only after the click: closed at once, it was gone without a word.</summary>
    [Fact]
    public async Task Nothing_closes_or_disconnects_while_a_value_is_typed_in_it()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var (first, second) = (a.Workspaces.Open[0], await a.Workspaces.CreateAsync());
        _app.Window.Typing = () => Task.FromResult(true);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(second.Id); // the one in view
        Assert.True(a.Workspaces.Find(second.Id)!.IsOpen);
        Assert.Equal("Erst die Eingabe abschließen (Enter) oder verwerfen (Esc).", _app.Shell.Notice?.Text);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(first.Id); // another one: the value stays where it is
        Assert.False(a.Workspaces.Find(first.Id)!.IsOpen);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(second.Id, lastDisconnects: true);
        Assert.Equal([a], _app.Window.Open);
    }

    /// <summary>
    /// Code review WP-121: "Disconnect" in the status bar, the switcher and the menus did not ask for a value being typed, only the × did.
    /// Not once the connection is lost: nothing can be written there any more, and its banner must let go of it.
    /// </summary>
    [Fact]
    public async Task Disconnecting_waits_for_a_value_being_typed_unless_the_connection_is_lost()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var b = await _app.OpenAsync(TestApp.Profile("B")); // shown: the value is typed there
        _app.Window.Typing = () => Task.FromResult(true);

        await _app.Lifecycle.DisconnectAllAsync([a, b], "Gruppe trennen");
        Assert.Equal([a, b], _app.Window.Open);
        await _app.Lifecycle.DisconnectAsync(b);
        Assert.Equal([a, b], _app.Window.Open);
        Assert.Equal("Erst die Eingabe abschließen (Enter) oder verwerfen (Esc).", _app.Shell.Notice?.Text);
        await _app.Lifecycle.DeleteAsync(b.Profile!);
        _app.Shell.OfferReconnect(b.Profile!);
        await _app.Lifecycle.ReconnectChangedAsync(b.Profile!);
        Assert.NotNull(_app.Shell.ReconnectOffer); // still to be answered
        Assert.Equal([a, b], _app.Window.Open);

        await _app.Lifecycle.DisconnectAsync(a); // in the background: the value stays where it is
        Assert.Equal([b], _app.Window.Open);

        b.Active.ReportLost(TestApp.LostError());
        await _app.Lifecycle.DisconnectAsync(b);
        Assert.Empty(_app.Window.Open);
    }

    [Fact]
    public async Task A_value_typed_in_a_tab_window_holds_its_workspace_and_its_connection_only()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var (first, second) = (a.Workspaces.Open[0], await a.Workspaces.CreateAsync());
        _app.Pump();
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.Equal(second.Id, tab.WorkspaceId);
        var satellite = _app.Shell.ShowInOwnWindow(tab)!;
        satellite.Typing = () => Task.FromResult(true);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(second.Id);
        Assert.True(a.Workspaces.Find(second.Id)!.IsOpen);
        Assert.Contains(tab.Caption, _app.Shell.Notice?.Text, StringComparison.Ordinal);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(first.Id);
        Assert.False(a.Workspaces.Find(first.Id)!.IsOpen);

        await _app.Lifecycle.RequestCloseWorkspaceAsync(second.Id, lastDisconnects: true);
        Assert.Equal([a], _app.Window.Open);

        var b = await _app.OpenAsync(TestApp.Profile("B"));
        await _app.Lifecycle.RequestCloseWorkspaceAsync(b.Workspaces.Open[0].Id, lastDisconnects: true);
        Assert.Equal([a], _app.Window.Open); // the value is typed in A: B goes
    }

    /// <summary>Review WP-121: over a VPN that was a read nobody asked for, on a session of its own.</summary>
    [Fact]
    public async Task Showing_a_workspace_in_the_background_leaves_the_tab_of_the_one_active_there_alone()
    {
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        var (first, second) = (b.Workspaces.Open[0], await b.Workspaces.CreateAsync());
        b.Workspaces.Activate(first.Id);
        _app.Pump();
        await _app.OpenAsync(TestApp.Profile("A"));
        var restored = new SqlTab(first.Id, "SQL 1"); // as after connecting in the background: active, never shown
        var tabs = _app.Shell.FindWorkspace(first.Id)!;
        tabs.Add(restored);
        tabs.Activate(restored);
        restored.Visited = false;
        _app.Hub.Changed += _app.Pump; // the shell follows each event at once, as on the UI thread
        b.Workspaces.Changed += _app.Pump;

        _app.Window.ShowWorkspace(b, second.Id);

        Assert.Same(b, _app.Window.Current);
        Assert.Equal(second.Id, _app.Shell.ActiveWorkspace?.WorkspaceId);
        Assert.False(restored.Visited);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
