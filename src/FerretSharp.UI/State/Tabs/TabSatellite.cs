namespace FerretSharp.UI.State;

/// <summary>
/// A tab shown in a window of its own (WP-115, decisions of the user 2026-12-09/10): one tab without explorer, tab bar and
/// dock, e.g. a linked tab on the second monitor. The tab stays in its workspace, with its session and transaction; it only
/// leaves the tab bar of the window of its connection. A connection belongs to exactly one window (WP-112), and the satellite
/// belongs to the window of its tab's connection – it goes along when the connection moves. Closing the satellite puts the
/// tab back into the bar; the tab leaving its workspace (closed) closes the satellite. Disconnected or lost, the satellite
/// stays and waits (<see cref="IsWaiting"/>): the workspace comes back with the connection, and the tab with it.
/// </summary>
/// <remarks>Used on the UI thread only; all windows share the WPF dispatcher.</remarks>
public sealed class TabSatellite
{
    private readonly TabSatellites _all;

    internal TabSatellite(TabSatellites all, WorkspaceTab tab, ScreenPoint? at)
    {
        _all = all;
        Tab = tab;
        At = at;
    }

    /// <summary>Where the tab was dropped when it was dragged out of its window: the window opens there. Null from the menu.</summary>
    public ScreenPoint? At { get; }

    /// <summary>The id the host hands to the satellite's page (its root parameter).</summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>The tab shown; while <see cref="IsWaiting"/> the one shown last, gone with its workspace.</summary>
    public WorkspaceTab Tab { get; private set; }

    /// <summary>
    /// The tab's connection went away – disconnected, lost, connecting again (review WP-115, decision of the user: the satellite
    /// shows the connection's state with a notice and a button to connect). Its tab comes back when its workspace does.
    /// </summary>
    public bool IsWaiting => WaitingAt is not null;

    /// <summary>The connection the satellite waits for; set while <see cref="IsWaiting"/>.</summary>
    public Guid ConnectionId { get; private set; }

    /// <summary>The tab's index in its workspace's saved list (<see cref="WorkspaceLifecycle.SaveTabs"/>): the tab restored there is its tab again.</summary>
    internal int? WaitingAt { get; private set; }

    /// <summary>The connection of its tab: its workspace's; while <see cref="IsWaiting"/> the one it waits for, if open.</summary>
    public ConnectionScope? ScopeIn(ConnectionHub hub) => IsWaiting ? hub.Find(ConnectionId) : hub.OwnerOf(Tab.WorkspaceId);

    /// <summary>The name of its connection, also while that is not open (waiting, disconnected): the window's title says it.</summary>
    public string? ConnectionName(ConnectionHub hub, Core.Connections.ConnectionManager connections) =>
        ScopeIn(hub)?.Profile?.Name ?? (IsWaiting ? connections.Profiles.FirstOrDefault(p => p.Id == ConnectionId)?.Name : null);

    /// <summary>The satellite started or stopped waiting: its page renders.</summary>
    public event Action? Changed;

    /// <summary>The satellite is shown: the tab is out of its bar. False once it closed.</summary>
    public bool IsOpen => Tab.Satellite == this;

    /// <summary>
    /// The satellite's native window has the focus (set by the host): a dialog its tab asks the window of its connection for
    /// brings that window to the front (<see cref="TabSatellites.FocusedIn"/>).
    /// </summary>
    public bool Focused { get; set; }

    /// <summary>
    /// Whether a value is being typed in its page – a grid cell being edited, keys an editor has not reported (shortcuts.js
    /// <c>typing</c>); set by the page. Giving the tab back builds its view anew in the bar: the value would be gone (review WP-115).
    /// </summary>
    public Func<Task<bool>>? Typing { get; set; }

    /// <summary>The title of its native window (<see cref="WindowTitle.OfTab"/>); the page sets it as the tab's caption changes.</summary>
    public string Title { get; private set; } = "";

    /// <summary><see cref="Title"/> changed: the host renames the window.</summary>
    public event Action? TitleChanged;

    public void SetTitle(string title)
    {
        if (title != Title)
        {
            Title = title;
            TitleChanged?.Invoke();
        }
    }

    /// <summary>Brings the satellite's window to the front (the tab was asked for: quick open, a jump to it, the change overview).</summary>
    public void RequestFocus() => _all.RaiseFocusRequested(this);

    /// <summary>The tab's workspace went away with its connection (<see cref="IsWaiting"/>); <paramref name="savedAt"/>: its index in the saved list.</summary>
    internal void Wait(Guid connectionId, int savedAt)
    {
        (ConnectionId, WaitingAt) = (connectionId, savedAt);
        Changed?.Invoke();
    }

    /// <summary>The workspace came back: <paramref name="tab"/>, restored from what was saved, is the satellite's tab again.</summary>
    internal void Resume(WorkspaceTab tab)
    {
        Tab.Satellite = null; // the one shown before, gone with its workspace
        Tab = tab;
        tab.Satellite = this;
        WaitingAt = null;
        Changed?.Invoke();
    }

    /// <summary>The tab left its workspace or came back to its bar: the satellite ends.</summary>
    internal void End()
    {
        if (!IsOpen)
        {
            return;
        }

        Tab.Satellite = null;
        Focused = false;
        _all.Remove(this);
    }
}

/// <summary>
/// The satellites of the app (WP-115): the open ones, and the events the host opens, closes and brings forward their native
/// windows by. Part of <see cref="AppWork"/>: a satellite is the whole app's, not one window's.
/// </summary>
public sealed class TabSatellites
{
    /// <summary>Replaced, never changed: the hub's timer reads it off the UI thread (<see cref="ShowsLinqOf"/>).</summary>
    private IReadOnlyList<TabSatellite> _open = [];

    /// <summary>The satellites shown, in the order they opened.</summary>
    public IReadOnlyList<TabSatellite> Open => _open;

    /// <summary>A satellite opened: the host opens its native window.</summary>
    public event Action<TabSatellite>? Opened;

    /// <summary>A satellite ended (its tab came back to the bar or left its workspace): the host closes its native window.</summary>
    public event Action<TabSatellite>? Closed;

    /// <summary>A satellite's window is to come to the front.</summary>
    public event Action<TabSatellite>? FocusRequested;

    /// <summary>The open satellite with this id; null if there is none (a page of a satellite that closed, loaded again).</summary>
    public TabSatellite? Find(Guid id) => _open.FirstOrDefault(s => s.Id == id);

    /// <summary>
    /// The satellite whose tab belongs to one of <paramref name="window"/>'s connections and that has the focus; null if none.
    /// A dialog that window opens was asked for there, and the window comes to the front to show it; a tab it opens comes
    /// from that satellite's tab (<see cref="ShellState.FocusedSatellite"/>).
    /// </summary>
    /// <remarks>A waiting one (<see cref="TabSatellite.IsWaiting"/>) counts for the window of the connection it waits for (second review WP-115).</remarks>
    public TabSatellite? FocusedIn(ShellWindow window, ConnectionHub hub) =>
        _open.FirstOrDefault(s => s.Focused && s.ScopeIn(hub) is { } scope && hub.WindowOf(scope) == window);

    /// <summary>
    /// A LINQ tab of the connection is on screen in a satellite, whatever its window shows: its LINQ host is not idle
    /// (review 2026-12-21, K3). Any thread.
    /// </summary>
    internal bool ShowsLinqOf(ConnectionScope scope, ConnectionHub hub) =>
        _open.Any(s => s is { IsWaiting: false, Tab: LinqTab } && s.ScopeIn(hub) == scope);

    /// <summary>Shows <paramref name="tab"/> in a satellite of its own (one per tab: an open one is returned).</summary>
    internal TabSatellite Add(WorkspaceTab tab, ScreenPoint? at = null)
    {
        if (tab.Satellite is { } open)
        {
            return open;
        }

        var satellite = new TabSatellite(this, tab, at);
        tab.Satellite = satellite;
        _open = [.. _open, satellite];
        Opened?.Invoke(satellite);
        return satellite;
    }

    internal void Remove(TabSatellite satellite)
    {
        if (_open.Contains(satellite))
        {
            _open = [.. _open.Where(s => s != satellite)];
            Closed?.Invoke(satellite);
        }
    }

    internal void RaiseFocusRequested(TabSatellite satellite)
    {
        if (satellite.IsOpen)
        {
            FocusRequested?.Invoke(satellite);
        }
    }
}

/// <summary>A point on the screen in device-independent pixels (CSS pixels of the page, WPF units of the host).</summary>
public readonly record struct ScreenPoint(double X, double Y);
