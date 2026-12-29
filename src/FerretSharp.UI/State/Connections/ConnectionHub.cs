using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// One open connection with everything that belongs to it (WP-24): its explorer session and schema
/// (<see cref="ActiveConnection"/>), its workspaces with their sessions and transactions, the C# model, how values are
/// shown and the LINQ host. A DI scope of its own; components get these through cascading values, not <c>@inject</c>.
/// </summary>
public sealed class ConnectionScope : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private ConnectionProfile? _openedWith;
    private readonly ClrActivityLog? _activity;
    private readonly ConnectActivityLog? _connecting;

    internal ConnectionScope(AsyncServiceScope scope, ConnectionProfile? profile)
    {
        _scope = scope;
        _openedWith = profile;
        Active = scope.ServiceProvider.GetRequiredService<ActiveConnection>();
        Workspaces = scope.ServiceProvider.GetRequiredService<WorkspaceManager>();
        Models = scope.ServiceProvider.GetRequiredService<ClrModelManager>();
        Presentations = scope.ServiceProvider.GetRequiredService<PresentationService>();
        Linq = scope.ServiceProvider.GetRequiredService<LinqConsoleService>();
        Usage = scope.ServiceProvider.GetRequiredService<CodeUsageService>();
        Quality = scope.ServiceProvider.GetRequiredService<QualityService>();
        if (profile is not null && scope.ServiceProvider.GetService<ILoggerFactory>() is { } loggers)
        {
            _activity = new ClrActivityLog(Models, Linq, loggers.CreateLogger<ClrActivityLog>(), profile.Name);
            _connecting = new ConnectActivityLog(Active, loggers.CreateLogger<ConnectActivityLog>(), profile.Name);
        }
    }

    /// <summary>
    /// The profile it is connected with – after an edit and reconnect the new one (Prod masking must follow it) – or the
    /// one it was opened with while not connected; null for <see cref="ConnectionHub.Idle"/>.
    /// </summary>
    /// <remarks>Cancelled while reconnecting there is no session whose protection counts: the profile as saved (review 3.83.0 windows, A32).</remarks>
    public ConnectionProfile? Profile => Active.Profile ?? _saved ?? _openedWith;

    /// <summary>The profile as saved since it was opened; null if not saved again.</summary>
    private ConnectionProfile? _saved;

    public Guid Id => _openedWith?.Id ?? Guid.Empty;

    /// <summary>The profile was saved again: what applies at once, applies (<see cref="ActiveConnection.UseSaved"/>).</summary>
    internal void UseSaved(ConnectionProfile saved)
    {
        if (_openedWith is { } opened && opened.Id == saved.Id)
        {
            _saved = saved;
            if (opened.AppliesAtOnce(saved))
            {
                _openedWith = saved;
            }
        }

        Active.UseSaved(saved);
    }

    public ActiveConnection Active { get; }

    public WorkspaceManager Workspaces { get; }

    public ClrModelManager Models { get; }

    public PresentationService Presentations { get; }

    public LinqConsoleService Linq { get; }

    /// <summary>Uses of the model in the linked solution's code (WP-40), built when a view needs them.</summary>
    public CodeUsageService Usage { get; }

    /// <summary>The data quality check of the connection (WP-43); its run goes on while the report page is closed.</summary>
    public QualityService Quality { get; }

    /// <summary>The session was found gone (query or keep-alive); the banner offers to reconnect once it is shown.</summary>
    public DatabaseException? Lost => Active.Lost;

    /// <summary>When it went to the background; null while shown.</summary>
    public DateTimeOffset? HiddenSince { get; internal set; }

    /// <summary>Workspaces of this connection with an open transaction and their uncommitted writes (for the hint while hidden).</summary>
    public int UncommittedActions => Workspaces.Open.Sum(w => Workspaces.ActionsOf(w.Id).Count);

    /// <summary>Disconnects (saving the workspaces, closing the sessions) and disposes the scope's services.</summary>
    public async ValueTask DisposeAsync()
    {
        _activity?.Dispose();
        _connecting?.Dispose();
        await Active.DisconnectAsync();
        await _scope.DisposeAsync();
    }
}

/// <summary>
/// The connections open at the same time (WP-24, decision of the user: several open, one shown per window) and the
/// windows showing them (WP-112): every open connection belongs to exactly one window, which shows it or keeps it in the
/// background (<see cref="ShellWindow"/>). Opening a connection that is already open only shows it; switching never
/// disconnects. A LINQ host of a connection in the background for <see cref="LinqIdleTime"/> is ended (it holds a .NET
/// process with the model) and starts again when needed.
/// </summary>
public sealed class ConnectionHub(IServiceScopeFactory scopes, TimeProvider? timeProvider = null, ILogger<ConnectionHub>? logger = null, AppWork? work = null)
    : IOpenConnections, IAsyncDisposable
{
    public static readonly TimeSpan LinqIdleTime = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private List<ConnectionScope> _open = [];
    private ITimer? _timer;
    private ConnectionScope? _idle;
    private ShellWindow? _main;
    private List<ShellWindow> _windows = [];

    /// <summary>The window each open connection belongs to; one not in here belongs to <see cref="MainWindow"/>.</summary>
    private readonly Dictionary<ConnectionScope, ShellWindow> _owners = [];

    /// <summary>Opened, closed, moved or switched – in any window; fires on the caller's thread.</summary>
    public event Action? Changed;

    /// <summary>A window should come to the front (WP-112): a connection of it was shown from another window.</summary>
    public event Action<ShellWindow>? FocusRequested;

    /// <summary>
    /// The shell of a window started or ended (<see cref="ShellWindow.Controller"/>): a tab's window of its own (WP-115)
    /// waits for the shell of the window its connection moved to – that window opens and starts after the move was reported.
    /// </summary>
    public event Action<ShellWindow>? ShellChanged;

    /// <summary>
    /// The saved profiles (after a save, review of WP-66): open connections take theirs where nothing the session works
    /// with changed – a renamed group finds its audit template and work clone, the labels show the new name. A change to an
    /// open connection is reported (<see cref="Changed"/>): the window titles name it, and the host reads them only then –
    /// on the save itself it read the old name, before this ran (review of the title change, 2026-12-15).
    /// </summary>
    public void UseSaved(IReadOnlyList<ConnectionProfile> saved)
    {
        var changed = false;
        foreach (var scope in Open)
        {
            if (saved.FirstOrDefault(p => p.Id == scope.Id) is { } profile)
            {
                var before = scope.Profile;
                scope.UseSaved(profile);
                changed |= scope.Profile != before;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>In the order they were opened, in every window.</summary>
    public IReadOnlyList<ConnectionScope> Open
    {
        get
        {
            lock (_lock)
            {
                return _open;
            }
        }
    }

    /// <summary>The window the app starts with; closing it ends the app (WP-112, decision of the user).</summary>
    public ShellWindow MainWindow => _main ??= new ShellWindow(this, isMain: true);

    /// <summary>The main window and the other windows open now, in the order they were opened.</summary>
    public IReadOnlyList<ShellWindow> Windows => [MainWindow, .. _windows];

    /// <summary>A new window without a connection (WP-112); the host opens its native window for it.</summary>
    /// <param name="id">The id of a window remembered from before, opened again (<see cref="RememberedWindowOf"/>).</param>
    public ShellWindow OpenWindow(Guid? id = null)
    {
        if (id is { } known && _windows.FirstOrDefault(w => w.Id == known) is { } open)
        {
            return open;
        }

        var window = new ShellWindow(this, isMain: false, id);
        _windows = [.. _windows, window];
        Changed?.Invoke();
        return window;
    }

    /// <summary>
    /// A window other than the main one closes (WP-112, decision of the user): its connections go back to the main window,
    /// which keeps showing what it shows (or the first of them, if it shows none). Nothing is disconnected, no transaction ends.
    /// </summary>
    public void CloseWindow(ShellWindow window)
    {
        if (window.IsMain || !_windows.Contains(window))
        {
            return;
        }

        var moved = window.Open;
        foreach (var scope in moved)
        {
            _owners.Remove(scope);
        }

        window.Forget();
        _windows = _windows.Where(w => w != window).ToList();
        if (MainWindow.Current is null && moved.Count > 0)
        {
            MainWindow.Show(moved[0]);
        }

        foreach (var scope in moved.Where(s => s != MainWindow.Current))
        {
            scope.HiddenSince ??= Now; // in the background now: its LINQ host ends after a while (review WP-112)
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Moves an open connection with its workspaces, tabs and transactions to another window (WP-112): nothing connects
    /// anew. The window it leaves shows the connection it showed before, or another of its own.
    /// </summary>
    /// <returns>False if nothing moved: already there, not open, or the window has closed meanwhile (a menu left open).</returns>
    public bool Move(ConnectionScope scope, ShellWindow target)
    {
        var source = WindowOf(scope);
        if (source == target || !Open.Contains(scope) || !IsOpen(target))
        {
            return false; // into a closed window the connection would be in none (review WP-112)
        }

        source.Leave(scope);
        if (target.IsMain)
        {
            _owners.Remove(scope);
        }
        else
        {
            _owners[scope] = target;
        }

        target.ShowOwn(scope);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Whether the window is open: the main window always, another until it has closed.</summary>
    public bool IsOpen(ShellWindow window) => window.IsMain || _windows.Contains(window);

    /// <summary>The window an open connection belongs to (the main window for one not open, and for <see cref="Idle"/>).</summary>
    public ShellWindow WindowOf(ConnectionScope scope) => _owners.GetValueOrDefault(scope) ?? MainWindow;

    /// <summary>The window of an open connection by its id; null if it is not open.</summary>
    public ShellWindow? WindowOf(Guid profileId) => Find(profileId) is { } scope ? WindowOf(scope) : null;

    /// <summary>
    /// What components see when no connection is open: a scope that never connects (status Disconnected, no
    /// workspaces, no model), so they always get cascaded values.
    /// </summary>
    public ConnectionScope Idle => _idle ??= new ConnectionScope(scopes.CreateAsyncScope(), null);

    IReadOnlyList<ActiveConnection> IOpenConnections.All => Open.Select(s => s.Active).ToList();

    public ConnectionScope? Find(Guid profileId) => Open.FirstOrDefault(s => s.Id == profileId);

    /// <summary>The connection a workspace belongs to.</summary>
    public ConnectionScope? OwnerOf(Guid workspaceId) => Open.FirstOrDefault(s => s.Workspaces.Find(workspaceId) is not null);

    /// <summary>
    /// The connection of a workspace for an action on it (lifecycle, editing). A workspace closed meanwhile falls back to
    /// <see cref="Idle"/>, where the action then finds no workspace and ends quietly (<see cref="WorkspaceClosedException"/>).
    /// </summary>
    public ConnectionScope ScopeOfWorkspace(Guid workspaceId) => OwnerOf(workspaceId) ?? Idle;

    /// <summary>The connection of a workspace's tabs: by its connection id, without searching every workspace list.</summary>
    public ConnectionScope ScopeOf(WorkspaceTabs workspace) => Find(workspace.ConnectionId) ?? ScopeOfWorkspace(workspace.WorkspaceId);

    public bool IsOpen(Guid profileId) => Find(profileId) is not null;

    /// <summary>The open workspace whose session carries the tag, in whichever connection (a lock holder that is ours, WP-52).</summary>
    public (ConnectionScope Scope, Workspace Workspace)? FindSession(string? tag)
    {
        foreach (var scope in Open)
        {
            if (scope.Workspaces.FindBySessionTag(tag) is { } workspace)
            {
                return (scope, workspace);
            }
        }

        return null;
    }

    /// <summary>
    /// Opens a scope for the connection in <paramref name="window"/> without showing it, or returns the open one (which
    /// stays in its window). Synchronous and meant for the UI thread (R3b): the list of open connections changes only there,
    /// while the UI renders it.
    /// </summary>
    /// <remarks>Never in a window closed meanwhile – the connection would be open and nowhere to be seen (review 3.83.0 windows, A14): then in the main one.</remarks>
    internal ConnectionScope OpenIn(ShellWindow window, ConnectionProfile profile)
    {
        if (!IsOpen(window))
        {
            window = MainWindow;
        }

        ConnectionScope scope;
        bool added;
        lock (_lock)
        {
            if (_open.FirstOrDefault(s => s.Id == profile.Id) is { } open)
            {
                (scope, added) = (open, false);
            }
            else
            {
                (scope, added) = (new ConnectionScope(scopes.CreateAsyncScope(), profile), true);
                _open = [.. _open, scope];
            }
        }

        _timer ??= _time.CreateTimer(_ => _ = StopIdleLinqHostsQuietlyAsync(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        if (added)
        {
            if (!window.IsMain)
            {
                _owners[scope] = window;
            }

            scope.HiddenSince = Now; // hidden until shown (idle LINQ hosts stop by it)
            Changed?.Invoke();
        }

        return scope;
    }

    internal DateTimeOffset Now => _time.GetUtcNow();

    internal void RaiseChanged() => Changed?.Invoke();

    internal void RaiseShellChanged(ShellWindow window) => ShellChanged?.Invoke(window);

    /// <summary>
    /// The id of the window other than the main one that the connection was in last (WP-112, the host's
    /// <see cref="Core.Workspaces.WindowLayout"/>); null if it was in the main window or none.
    /// </summary>
    public Func<Guid, Guid?> RememberedWindowOf { get; set; } = _ => null;

    /// <summary>The window the user worked in last (the host sets it when a window is activated); null before any.</summary>
    public ShellWindow? LastFocused { get; set; }

    /// <summary>Brings the window to the front (the host does it): "Switch to window ‹title›", a connection shown there.</summary>
    public void RequestFocus(ShellWindow window)
    {
        if (IsOpen(window))
        {
            FocusRequested?.Invoke(window);
        }
    }

    /// <summary>Not connected yet, or the last attempt failed: the caller of <see cref="ShellWindow.Show(ConnectionProfile)"/> connects it.</summary>
    public static bool NeedsConnect(ConnectionScope scope) => scope.Active.Status is ConnectionStatus.Failed or ConnectionStatus.Disconnected;

    /// <summary>
    /// Disconnects and forgets a connection; the caller asked about uncommitted changes before. If it was shown, its window
    /// shows the previous one (or the last opened of its own) instead – or none.
    /// </summary>
    public Task CloseAsync(ConnectionScope scope) => CloseAsync([scope]);

    /// <summary>
    /// Disconnects several connections ("Disconnect all" of a group, WP-66): all of them leave <see cref="Open"/> at once,
    /// before any session closes, and close side by side – one after the other, over a silent VPN, the later ones stayed
    /// open and shown for seconds, and what was written there in the meantime was discarded unasked (review 3.54.0, A1).
    /// </summary>
    public async Task CloseAsync(IReadOnlyCollection<ConnectionScope> scopes)
    {
        var windows = scopes.Select(WindowOf).Distinct().ToList();
        lock (_lock)
        {
            _open = _open.Where(s => !scopes.Contains(s)).ToList();
        }

        foreach (var window in windows)
        {
            window.Leave(scopes);
        }

        foreach (var scope in scopes)
        {
            _owners.Remove(scope);
        }

        Changed?.Invoke();
        await Task.WhenAll(scopes.Select(s => s.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// The connections that have been in the background for <see cref="LinqIdleTime"/> – not while a tab's own window shows a
    /// LINQ tab of it (<see cref="TabSatellites.ShowsLinqOf"/>).
    /// </summary>
    internal IReadOnlyList<ConnectionScope> LinqIdle
    {
        get
        {
            var now = Now;
            return Open.Where(s => s.HiddenSince is { } since && now - since >= LinqIdleTime && work?.Satellites.ShowsLinqOf(s, this) != true).ToList();
        }
    }

    /// <summary>Ends the LINQ hosts of <see cref="LinqIdle"/>.</summary>
    public async Task StopIdleLinqHostsAsync()
    {
        foreach (var scope in LinqIdle)
        {
            await scope.Linq.StopIdleAsync();
        }
    }

    /// <summary>The timer's call: a connection closed meanwhile (its services disposed) must not end in an unobserved exception.</summary>
    private async Task StopIdleLinqHostsQuietlyAsync()
    {
        try
        {
            await StopIdleLinqHostsAsync();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
        {
            logger?.LogDebug(ex, "Stopping idle LINQ hosts failed");
        }
    }

    /// <summary>
    /// On exit: saves the workspaces of every connection and closes all of them, side by side. Closing one session can block for
    /// seconds on a VPN that went silent, and so can a file on a share behind it; the app waits only so long, and neither may
    /// wait for the other (deep review 3.86.0 connection-sessions, A5).
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _timer?.Dispose();
        var open = Open;
        await Task.WhenAll([.. open.Select(s => s.Workspaces.SaveWithinAsync(WorkspaceManager.SaveWait)), .. open.Select(s => s.DisposeAsync().AsTask())]);

        lock (_lock)
        {
            _open = [];
        }

        _owners.Clear();
        foreach (var window in Windows)
        {
            window.Forget();
        }

        if (_idle is not null)
        {
            await _idle.DisposeAsync();
        }
    }
}
