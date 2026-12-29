using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// What the shell's controller needs of the component that hosts it: the UI thread and a render. The shell runs on Blazor's
/// dispatcher; the tests on a queue they work off themselves (<c>TestApp</c>).
/// </summary>
public interface IShellHost
{
    /// <summary>
    /// Runs <paramref name="work"/> on the UI thread – at once if called there –, not waited for: an exception is logged and
    /// shown, a cancel ends quietly (review 3.31.0, A23; review 3.54.0, A18).
    /// </summary>
    void Run(Func<Task> work);

    /// <summary>Runs <paramref name="work"/> on the UI thread and waits for it: calls from another thread (the window closing).</summary>
    Task InvokeAsync(Func<Task> work);

    /// <summary>Renders the shell again; called on the UI thread.</summary>
    void Render();
}

/// <summary>
/// The shell's wiring, out of <c>Shell.razor</c> so the tests run the same (review 3.76.0 structure, A14): editing and
/// lifecycle of the workspaces, reconnecting by itself and the work after a connect; the open connections followed and the
/// shell's tabs aligned with their workspaces; the exit guard. Rendering, keys and JS stay with the component.
/// </summary>
public sealed class ShellController : IDisposable
{
    private readonly ShellState _state;
    private readonly ConnectionHub _hub;
    private readonly ShellWindow _window;
    private readonly ConnectionManager _connections;
    private readonly AppSettingsService _settings;
    private readonly IShellHost _host;
    private readonly ExitGuard? _exitGuard;
    private readonly SchemaAfterConnect? _afterConnect;
    private readonly ILogger<ShellController> _logger;

    /// <summary>Per open connection: the handler for its connection and workspaces, and the one for its model.</summary>
    private readonly Dictionary<ConnectionScope, (Action Scope, Action Model)> _subscribed = [];

    /// <summary>Per open connection: whether a C# project is linked ("+ LINQ"), the only model state the shell renders.</summary>
    private readonly Dictionary<ConnectionScope, bool> _linked = [];

    private bool _started;

    /// <param name="sinceLastVisit">The work after a connect (WP-47); none without it (tests that do not need it).</param>
    /// <param name="exitGuard">The host's veto on closing the window; none in tests.</param>
    public ShellController(
        ShellState state,
        ConnectionHub hub,
        ShellWindow window,
        ConnectionManager connections,
        AppSettingsService settings,
        SqlHistoryStore sqlHistory,
        ConditionHistoryStore conditionHistory,
        RecentObjectStore recentObjects,
        IShellHost host,
        ILoggerFactory loggers,
        TimeProvider? time = null,
        SchemaStateStore? schemaStates = null,
        Func<bool>? schemaRunRunning = null,
        SinceLastVisitService? sinceLastVisit = null,
        ExitGuard? exitGuard = null,
        FerretSharp.Core.Quality.QualityStore? quality = null,
        FerretSharp.Core.Compare.SchemaHistoryStore? schemaHistory = null)
    {
        _state = state;
        _hub = hub;
        _window = window;
        _connections = connections;
        _settings = settings;
        _host = host;
        _exitGuard = exitGuard;
        _logger = loggers.CreateLogger<ShellController>();
        state.CurrentSettings = () => settings.Current;
        state.IsDown = id => hub.Find(id) is { } scope && (scope.Lost is not null || scope.Active.Status is ConnectionStatus.Connecting or ConnectionStatus.Failed);
        state.ProfileOf = id => hub.Find(id)?.Profile ?? connections.Profiles.FirstOrDefault(p => p.Id == id);
        Editing = new WorkspaceEditing(state, hub, settings, loggers.CreateLogger<WorkspaceEditing>(), time, window);
        Lifecycle = new WorkspaceLifecycle(
            state, hub, window, connections, sqlHistory, conditionHistory, recentObjects, Editing, loggers.CreateLogger<WorkspaceLifecycle>(), time,
            schemaStates, schemaRunRunning, quality, schemaHistory)
        {
            DdlRan = sinceLastVisit is null ? null : sinceLastVisit.NoteOwnDdl,
            ConnectionDeleted = sinceLastVisit is null ? null : sinceLastVisit.Forget,
        };
        _afterConnect = sinceLastVisit is null ? null : new SchemaAfterConnect(Lifecycle, sinceLastVisit);
        Reconnect = new AutoReconnect(state, hub, Editing, settings, Lifecycle.ReconnectByItselfAsync, host.Run, loggers.CreateLogger<AutoReconnect>(), time, Lifecycle.IsTypingInAsync);
    }

    public WorkspaceEditing Editing { get; }

    public WorkspaceLifecycle Lifecycle { get; }

    public AutoReconnect Reconnect { get; }

    internal ShellState State => _state;

    internal ConnectionHub Hub => _hub;

    /// <summary>The window this shell is the controller of (WP-112).</summary>
    public ShellWindow Window => _window;

    /// <summary>The workspaces in the bar, in the order of Ctrl+1 … 9.</summary>
    internal IReadOnlyList<WorkspacePlace> Places => WorkspacePlaces.Of(_window, _settings.Current);

    /// <inheritdoc cref="IShellHost.Run"/>
    internal void Run(Func<Task> work) => _host.Run(work);

    /// <summary>What decides whether a global action can run now (<see cref="ShellActions"/>).</summary>
    public ShellActionContext ActionContext()
    {
        var shown = _window.Shown;
        return new(
            InExplorer: _state.Page == ShellPage.Explorer,
            Connected: shown.Active.IsConnected,
            ActiveTab: _state.ActiveTab,
            Writable: _state.ActiveWorkspace is { } workspace && shown.Workspaces.IsWritable(workspace.WorkspaceId),
            LinkedProject: shown.Models.State.Link is not null,
            CanGoBack: _state.BackTarget() is not null,
            CanGoForward: _state.ForwardTarget() is not null,
            PreviousConnection: _window.Previous is { } previous && _window.Owns(previous),
            WorkspacePlaces: Places.Count,
            CanReopenClosedTab: _state.CanReopenClosedTab);
    }

    /// <summary>
    /// Runs a global action from its shortcut or the command palette (WP-38); one that cannot run now does nothing – the
    /// same rule greys it out in the palette –, Ctrl+F in a view without a search says so (<see cref="ShellActions.ToldWhenPressed"/>).
    /// </summary>
    /// <param name="cellEditing">A grid cell of the visible tab is being edited: closing the tab would lose the value.</param>
    public void RunAction(ShortcutAction action, bool cellEditing = false)
    {
        var context = ActionContext();
        if (ShellActions.Unavailable(action, context) is not null)
        {
            if (ShellActions.ToldWhenPressed(action, context) is { } reason)
            {
                _state.Notify(reason);
            }

            return;
        }

        // Review of WP-38: an action through its key while the box is open acts on what is behind it – the box closes
        // first (its own keys toggle it, the switcher replaces it).
        if (_state.Palette is not null && action is not (ShortcutAction.QuickOpen or ShortcutAction.CommandPalette))
        {
            _state.ClosePalette();
        }

        ShellActions.Run(action, this, context, cellEditing);
    }

    /// <summary>
    /// Follows the services and takes over the connections already open. After the page was loaded anew (WebViewCrashGuard),
    /// the connections are still open in the singleton hub and report no change: without taking them over the new state had
    /// no workspace, and "+ SQL" or opening a table did nothing. Call it before the shell's first await: Blazor renders there,
    /// and the explorer (drawn from <see cref="ConnectionHub.Open"/>) would take clicks without an active workspace. The page
    /// shows the explorer again, the new state starts on the connections. On a normal start the hub is empty.
    /// </summary>
    public void Start()
    {
        // WP-112: what belongs to a connection of another window goes there; the window comes forward on request.
        _window.Controller = this;
        // By its controller, not the window: work that outlives a page loaded anew reports to the new one (review 3.83.0 windows, A26).
        _state.OtherWindowOf = id => _hub.WindowOf(id)?.Controller is { } owner && owner != this ? owner.State : null;
        _state.Focus = () => _hub.RequestFocus(_window);
        // WP-115: tabs opened from its tab – not from a waiting one, its tab is not in a workspace now
        _state.FocusedSatellite = () => _state.Work.Satellites.FocusedIn(_window, _hub) is { IsWaiting: false } focused ? focused : null;
        _state.ShowWorkspaceOf = id =>
        {
            if (_hub.OwnerOf(id) is { } scope)
            {
                _window.ShowWorkspace(scope, id);
            }
        };
        _state.ConnectInRememberedWindow = ConnectInRememberedWindow;
        _state.HandOverLink = HandOverLink;

        // Exiting is the main window's business (WP-112): its lifecycle asks about the workspaces of every window.
        if (_exitGuard is { } guard && _window.IsMain)
        {
            guard.Shell = this;
            guard.CanExit = () => Lifecycle.CanExit;
            guard.OpenWork = Lifecycle.DescribeOpenWork;
            guard.WatchWork = Lifecycle.WatchOpenWork;
            guard.RequestExit = () => _host.Run(async () =>
            {
                try
                {
                    await Lifecycle.RequestExitAsync(guard.ApproveExit);
                }
                catch (Exception ex) when (Lifecycle.CanExit)
                {
                    _logger.LogError(ex, "Asking before quitting failed; nothing is open");
                    guard.ApproveExit(); // the window must not stay open for good
                }
            });
            guard.CommitAll = async () =>
            {
                var committed = false;
                await _host.InvokeAsync(async () => committed = await Lifecycle.CommitAllAsync());
                return committed;
            };
        }

        _state.Dirty += Lifecycle.SaveTabs;
        _state.ConnectRequested += OnConnectRequested;
        _connections.Changed += OnConnectionsSaved;
        _hub.Changed += OnHubChanged;
        _started = true;

        if (_window.Current is not null)
        {
            _state.ShowExplorer();
        }

        OnHubChanged();
        Reconnect.TakeOver(_window.Open);

        // "Open in new window" of a connection that was not open (WP-112): it connects here, with this window's dialogs.
        foreach (var action in _window.TakeWhenShown())
        {
            action(_state);
        }
    }

    /// <summary>
    /// An agent's request to the window (WP-99 M3), taken by whichever shell heard of it first: it goes to the lifecycle of
    /// the window its connection is in (WP-112), else to this one.
    /// </summary>
    public void HandleAgentRequest(AgentUiRequest request)
    {
        var target = WorkspaceLifecycle.ConnectionOf(request) is { } id && _hub.WindowOf(id)?.Controller is { } owner ? owner : this;
        target.Lifecycle.HandleAgentRequest(request);
    }

    /// <summary>
    /// WP-112, decision of the user 2026-12-10: only the main window starts; connecting there a connection that was last in
    /// another window opens that window again at its place, and a second connection of it joins it. Connecting in another
    /// window connects there.
    /// </summary>
    private bool ConnectInRememberedWindow(ConnectionProfile profile)
    {
        if (!_window.IsMain || _hub.Find(profile.Id) is not null || _hub.RememberedWindowOf(profile.Id) is not { } id)
        {
            return false;
        }

        var target = _hub.OpenWindow(id); // the host opens it at its place, its shell connects
        if (!_hub.IsOpen(target))
        {
            return false; // the native window did not open (the log says why): here, not nowhere (review 3.83.0 windows, A24)
        }

        target.WhenShown(state =>
        {
            _state.GiveWaitingTo(state, profile.Id);
            state.Connect(profile);
        });
        _hub.RequestFocus(target);
        return true;
    }

    /// <summary>
    /// A link from outside (WP-37) for a connection not open: it opens in the window the connection was in last (opened
    /// again if need be), else in the window used last (decision of the user 2026-12-10); false if that is this one.
    /// </summary>
    private bool HandOverLink(ConnectionProfile profile, Core.Links.TableLink link)
    {
        if (_hub.Find(profile.Id) is not null)
        {
            return false; // open: the link goes to its window (OtherWindowOf)
        }

        var target = _hub.RememberedWindowOf(profile.Id) is { } id ? _hub.OpenWindow(id) : _hub.LastFocused;
        if (target is null || target == _window || !_hub.Windows.Contains(target))
        {
            return false;
        }

        target.WhenShown(state =>
        {
            state.OpenLinkIn(profile.Id, link);
            state.Connect(profile);
        });
        _hub.RequestFocus(target);
        return true;
    }

    private void OnConnectRequested(ConnectionProfile profile) => _host.Run(() => Lifecycle.ConnectHereAsync(profile));

    /// <summary>Open connections take what applies at once from their saved profile (review of WP-66).</summary>
    private void OnConnectionsSaved() => _hub.UseSaved(_connections.Profiles);

    private void Run(Action work) => _host.Run(() =>
    {
        work();
        return Task.CompletedTask;
    });

    /// <summary>
    /// A connection was opened, closed or shown (WP-24): follow its events, and on a switch let the tabs follow the shown
    /// connection (the lost banner reads the shown connection's own state).
    /// </summary>
    private void OnHubChanged() => Run(() =>
    {
        var open = _window.Open; // WP-112: a window follows its own connections; one moved away is the other window's

        foreach (var scope in open.Where(s => !_subscribed.ContainsKey(s)))
        {
            Action handler = () => OnScopeChanged(scope);
            Action model = () => OnModelChanged(scope);
            _subscribed[scope] = (handler, model);
            _linked[scope] = scope.Models.State.Link is not null;
            scope.Active.Changed += handler;
            scope.Workspaces.Changed += handler;
            // Not every loading step, not the presentation: the shell renders every mounted tab of every workspace
            // (ADR 0016). The status bar, model page and the views follow model and presentation themselves.
            scope.Models.Changed += model;

            // It connects in the background and may have reported before this handler was attached.
            OnScopeChanged(scope);
        }

        foreach (var (scope, handlers) in _subscribed.Where(e => !open.Contains(e.Key)).ToList())
        {
            Unsubscribe(scope, handlers);
        }

        if (_state.CurrentConnection != _window.Current?.Id)
        {
            _state.ShowConnection(_window.Current?.Id);
        }

        _host.Render();
    });

    /// <summary>
    /// Linked tabs restored with a relationship of the C# model wait until it is loaded (review WP-113). A failed load or no
    /// project leaves them waiting (saved with the link): the next load decides. Those of an inferred relationship or an audit table
    /// wait for what these are worked out from.
    /// </summary>
    private void ConfirmLinks(ConnectionScope scope)
    {
        if (scope.Active.Schema is { } schema)
        {
            _state.ConfirmLinks(scope.Id, schema, scope.Models.State.Phase == ClrModelPhase.Loaded);
        }
    }

    private void Unsubscribe(ConnectionScope scope, (Action Scope, Action Model) handlers)
    {
        scope.Active.Changed -= handlers.Scope;
        scope.Workspaces.Changed -= handlers.Scope;
        scope.Models.Changed -= handlers.Model;
        Reconnect.Stop(scope);
        _subscribed.Remove(scope);
        _linked.Remove(scope);
    }

    /// <summary>
    /// The model manager reports every loading step; the shell renders only when a project gets linked or unlinked
    /// ("+ LINQ", the empty state's text).
    /// </summary>
    private void OnModelChanged(ConnectionScope scope) => Run(() =>
    {
        ConfirmLinks(scope);
        var linked = scope.Models.State.Link is not null;
        if (_linked.TryGetValue(scope, out var before) && before != linked)
        {
            _linked[scope] = linked;
            _host.Render();
        }
    });

    /// <summary>A connection (shown or not) connected, failed or its workspaces changed: align its tabs.</summary>
    private void OnScopeChanged(ConnectionScope scope) => Run(() =>
    {
        if (!_window.Owns(scope))
        {
            return; // closed or moved to another window meanwhile
        }

        if (scope.Active.ConnectCancelled)
        {
            _state.DropPendingFor(scope.Id); // cancelled, not failed: a link or script opened when the user connected again later (A21)
        }

        _state.ReportConnectionFailure(
            scope.Id, scope.Lost ?? (object?)(scope.Active.Status == ConnectionStatus.Failed ? scope.Active.Error : null), Reconnect.RunOf(scope) is not null);
        if (scope.Active.IsConnected && scope.Active.Schema is { } schema && scope.Workspaces.Profile?.Id == scope.Id)
        {
            _state.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active?.Id, schema);
            ConfirmLinks(scope); // a workspace opened after the model loaded

            // Once per connect (WP-47): a schema from the cache is checked, then the changes since the last visit.
            if (_afterConnect?.Next(scope) is { } afterConnect)
            {
                _host.Run(afterConnect);
            }
        }
        else if (_state.AllWorkspaces.Any(w => w.ConnectionId == scope.Id))
        {
            _state.ClearWorkspaces(scope.Id);
        }

        Reconnect.Check(scope); // a loss starts reconnecting by itself, if switched on
        _host.Render();
    });

    public void Dispose()
    {
        if (_window.Controller == this)
        {
            _window.Controller = null;
        }

        if (_exitGuard is { } guard && guard.Shell == this)
        {
            guard.Shell = null; // its answers stay until the window's next page has started
        }

        if (_started)
        {
            _state.Dirty -= Lifecycle.SaveTabs;
            _state.ConnectRequested -= OnConnectRequested;
            _connections.Changed -= OnConnectionsSaved;
            _hub.Changed -= OnHubChanged;
        }

        Reconnect.Dispose(); // first: what it still runs is left to the window's next page
        foreach (var (scope, handlers) in _subscribed.ToList())
        {
            Unsubscribe(scope, handlers);
        }
    }
}
