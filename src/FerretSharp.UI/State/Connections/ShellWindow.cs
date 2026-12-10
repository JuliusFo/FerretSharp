using FerretSharp.Core.Connections;

namespace FerretSharp.UI.State;

/// <summary>
/// One window of the app (WP-112) and the open connections that belong to it: which one it shows (<see cref="Current"/>)
/// and which one it showed before (<see cref="Previous"/>, Alt+O). A connection belongs to exactly one window (decision of
/// the user 2026-12-07); the list of open connections and who owns them are the <see cref="ConnectionHub"/>'s. Each
/// window's shell gets its own as a cascading value; its tabs and their work are the whole app's (<see cref="AppWork"/>).
/// </summary>
public sealed class ShellWindow
{
    private readonly ConnectionHub _hub;

    /// <param name="id">The id of a window remembered from before (<see cref="Core.Workspaces.WindowLayout"/>); null for a new one.</param>
    internal ShellWindow(ConnectionHub hub, bool isMain, Guid? id = null)
    {
        _hub = hub;
        IsMain = isMain;
        Id = id ?? Guid.NewGuid();
    }

    /// <summary>The window's id, also across restarts: a window opened again for its connections keeps it.</summary>
    public Guid Id { get; }

    /// <summary>The controller of the shell shown in this window; null until its shell started, and after it ended.</summary>
    public ShellController? Controller { get; internal set; }

    /// <summary>The window the app starts with: closing it ends the app, the connections of a closed window go back to it.</summary>
    public bool IsMain { get; }

    /// <summary>The connection this window shows; null if none.</summary>
    public ConnectionScope? Current { get; private set; }

    /// <summary>The scope the window's bars and pages show: <see cref="Current"/>, or <see cref="ConnectionHub.Idle"/>.</summary>
    public ConnectionScope Shown => Current ?? _hub.Idle;

    /// <summary>The connection shown before <see cref="Current"/>, if it is still open here.</summary>
    public ConnectionScope? Previous { get; private set; }

    /// <summary>The open connections of this window, in the order they were opened.</summary>
    public IReadOnlyList<ConnectionScope> Open => _hub.Open.Where(s => _hub.WindowOf(s) == this).ToList();

    /// <summary>The connection is open and belongs to this window.</summary>
    public bool Owns(ConnectionScope scope) => _hub.WindowOf(scope) == this && _hub.Open.Contains(scope);

    /// <summary>
    /// Shows the connection, opening it in this window first if needed. Synchronous and meant for the UI thread (R3b).
    /// Connecting is the caller's next step, in the background, if <see cref="ConnectionHub.NeedsConnect"/>. A connection
    /// open in another window is shown there, and that window comes to the front.
    /// </summary>
    public ConnectionScope Show(ConnectionProfile profile)
    {
        var scope = OpenInBackground(profile);
        Show(scope);
        return scope;
    }

    /// <summary>
    /// Opens the connection in this window without showing it (WP-105: the targets of a designer change connect where they
    /// are), or returns the open one, which stays in its window.
    /// </summary>
    public ConnectionScope OpenInBackground(ConnectionProfile profile) => _hub.OpenIn(this, profile);

    /// <summary>
    /// Shows an open connection; the one shown before becomes <see cref="Previous"/>. One of another window is shown there,
    /// and that window comes to the front (WP-112: "in window ‹title›" jumps there).
    /// </summary>
    public void Show(ConnectionScope scope)
    {
        var owner = _hub.WindowOf(scope);
        if (owner != this)
        {
            owner.ShowOwn(scope);
            _hub.RequestFocus(owner);
            return;
        }

        ShowOwn(scope);
    }

    /// <summary>Shows a workspace, switching to its connection first if needed (changes panel, a lock holder of ours).</summary>
    public void ShowWorkspace(ConnectionScope scope, Guid workspaceId)
    {
        Show(scope);
        scope.Workspaces.Activate(workspaceId);
    }

    /// <summary>Back to the connection shown before (Alt+O); false if there is none.</summary>
    public bool ShowPrevious()
    {
        if (Previous is not { } previous || !Open.Contains(previous))
        {
            return false;
        }

        Show(previous);
        return true;
    }

    /// <summary>
    /// Connections to connect once this window's shell has started ("Open in new window" of one not open, a window opened
    /// again for its connections – a second may come before the shell is there).
    /// </summary>
    private readonly List<ConnectionProfile> _connectWhenShown = [];

    internal void ConnectWhenShown(ConnectionProfile profile)
    {
        if (!_connectWhenShown.Any(p => p.Id == profile.Id))
        {
            _connectWhenShown.Add(profile);
        }
    }

    /// <summary>The connections to connect now that the shell has started, once.</summary>
    internal IReadOnlyList<ConnectionProfile> TakeConnectWhenShown()
    {
        var profiles = _connectWhenShown.ToList();
        _connectWhenShown.Clear();
        return profiles;
    }

    internal void ShowOwn(ConnectionScope scope)
    {
        if (Current == scope)
        {
            return;
        }

        if (Current is { } before)
        {
            before.HiddenSince = _hub.Now;
            Previous = before;
        }

        scope.HiddenSince = null;
        Current = scope;
        _hub.RaiseChanged();
    }

    internal void Leave(ConnectionScope scope) => Leave([scope]);

    /// <summary>
    /// Connections leave this window (closed, or moved to another): if one was shown, the previous one (or the last opened
    /// of the others) is shown instead – or none.
    /// </summary>
    internal void Leave(IReadOnlyCollection<ConnectionScope> scopes)
    {
        if (Previous is { } previous && scopes.Contains(previous))
        {
            Previous = null;
        }

        if (Current is not { } current || !scopes.Contains(current))
        {
            return;
        }

        current.HiddenSince = _hub.Now;
        Current = null;
        var next = Previous ?? Open.LastOrDefault(s => !scopes.Contains(s));
        Previous = null;
        if (next is not null)
        {
            ShowOwn(next);
        }
    }

    /// <summary>The window closes or the app ends: it shows nothing any more.</summary>
    internal void Forget() => (Current, Previous) = (null, null);
}
