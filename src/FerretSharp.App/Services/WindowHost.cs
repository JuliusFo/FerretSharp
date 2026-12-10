using System.Windows;
using FerretSharp.App.Views;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FerretSharp.App.Services;

/// <summary>
/// The native windows of the shell (WP-112): one <see cref="ShellHostWindow"/> per <see cref="ShellWindow"/> of the hub. A
/// window the UI opens (a connection moved to a new window, a window opened again for its connection) gets its native
/// window here, a window asked to come forward comes forward, and every title follows the window's connections. Where the
/// windows are and which connections the other windows show is remembered in <see cref="WindowLayout"/>: whenever a
/// connection changes window, and when the app ends. Runs on the UI thread.
/// </summary>
internal sealed class WindowHost(IServiceProvider services, ConnectionHub hub, ConnectionManager connections, WindowLayout layout,
    ILogger<WindowHost> logger)
{
    /// <summary>How far a new window opens below and right of the main window, so both stay visible.</summary>
    private const double NewWindowOffset = 48;

    /// <summary>How long ending the app waits for the layout to be written.</summary>
    private static readonly TimeSpan SaveOnExit = TimeSpan.FromSeconds(2);

    private readonly Dictionary<ShellWindow, ShellHostWindow> _open = [];

    /// <summary>The main window is closing: the app ends, no window opens any more and nothing moves back to it.</summary>
    private bool _ending;

    /// <summary>Which window each open connection was in when the layout was saved last; saved again only when that changes.</summary>
    private string? _savedConnections;

    /// <summary>Creates the main window (not shown yet) at its last place and starts following the hub.</summary>
    public ShellHostWindow OpenMain()
    {
        hub.RememberedWindowOf = id => layout.WindowOf(id)?.Id;
        hub.Changed += OnChanged;
        hub.FocusRequested += OnFocusRequested;
        connections.Changed += OnChanged; // a renamed connection renames its window
        var main = Create(hub.MainWindow);
        if (layout.Main is { } place && IsOnScreen(place))
        {
            Apply(main, place);
        }
        else
        {
            main.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        // After the window's own handler, which may cancel to ask about uncommitted work first.
        main.Closing += (_, e) =>
        {
            if (!e.Cancel)
            {
                SaveOnEnd();
            }
        };
        return main;
    }

    private ShellHostWindow Create(ShellWindow window)
    {
        var native = ActivatorUtilities.CreateInstance<ShellHostWindow>(services, window);
        native.Title = WindowTitle.Of(window);
        native.Closed += (_, _) => _open.Remove(window);
        native.Activated += (_, _) => hub.LastFocused = window; // a link for a connection not open goes there (WP-112)
        _open[window] = native;
        return native;
    }

    private void OnChanged()
    {
        if (Application.Current?.Dispatcher is not { } dispatcher || _ending)
        {
            return;
        }

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(OnChanged);
            return;
        }

        foreach (var window in hub.Windows.Where(w => !_open.ContainsKey(w)).ToList())
        {
            try
            {
                var native = Create(window);
                Place(native, layout.Windows.FirstOrDefault(w => w.Id == window.Id)?.Place);
                native.Show();
            }
            catch (Exception ex)
            {
                // Inside the hub's Changed: a throw would end it before the shells hear of the change, and a connection
                // moved there would be in a window nobody sees (review WP-112). Its connections go back to the main window.
                logger.LogError(ex, "A window could not be opened; its connections go back to the main window");
                _open.Remove(window);
                hub.CloseWindow(window);
            }
        }

        foreach (var (window, native) in _open)
        {
            native.Title = WindowTitle.Of(window);
        }

        SaveIfMoved();
    }

    /// <summary>
    /// A window opens at its remembered place; without one, or when its monitor is gone, as large as the main window (or as
    /// it was), a little below and right of it – on the main window's monitor (decision of the user 2026-12-10).
    /// </summary>
    private void Place(ShellHostWindow native, WindowPlace? remembered)
    {
        if (remembered is not null && IsOnScreen(remembered))
        {
            Apply(native, remembered);
            return;
        }

        if (!_open.TryGetValue(hub.MainWindow, out var main))
        {
            return;
        }

        var bounds = NormalBounds(main);
        native.Left = bounds.Left + NewWindowOffset;
        native.Top = bounds.Top + NewWindowOffset;
        native.Width = remembered?.Width ?? bounds.Width;
        native.Height = remembered?.Height ?? bounds.Height;
    }

    private static void Apply(Window native, WindowPlace place)
    {
        native.WindowStartupLocation = WindowStartupLocation.Manual;
        native.Left = place.Left;
        native.Top = place.Top;
        native.Width = place.Width;
        native.Height = place.Height;
        if (place.Maximized)
        {
            native.WindowState = WindowState.Maximized; // on the monitor of its normal bounds
        }
    }

    /// <summary>
    /// The window's title bar would be on a screen: the middle of its top edge lies in the virtual screen (all monitors).
    /// Proposal (not confirmed by the user): the bounding box of the monitors, not each monitor, decides – a gap between monitors of
    /// different sizes counts as on screen.
    /// </summary>
    private static bool IsOnScreen(WindowPlace place)
    {
        var x = place.Left + place.Width / 2;
        var y = place.Top + 8;
        return x >= SystemParameters.VirtualScreenLeft && x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            && y >= SystemParameters.VirtualScreenTop && y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
    }

    private static Rect NormalBounds(Window window) =>
        window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;

    private static WindowPlace? PlaceOf(Window window) =>
        NormalBounds(window) is { IsEmpty: false } bounds
            ? new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height, window.WindowState == WindowState.Maximized)
            : null;

    private void OnFocusRequested(ShellWindow window)
    {
        if (_open.TryGetValue(window, out var native))
        {
            native.BringForward();
        }
    }

    /// <summary>A connection opened, closed or changed window: remember it (and where the windows are now).</summary>
    private void SaveIfMoved()
    {
        var key = string.Join(";", hub.Windows.Select(w => w.Id + ":" + string.Join(",", w.Open.Select(s => s.Id))));
        if (key == _savedConnections)
        {
            return;
        }

        _savedConnections = key;
        _ = SaveAsync();
    }

    /// <summary>The app ends: the places of all windows are written before the other windows close (they would give their connections back).</summary>
    private void SaveOnEnd()
    {
        _ending = true;
        try
        {
            if (!Write(Snapshot()).Wait(SaveOnExit))
            {
                logger.LogWarning("Window layout not written within {Seconds} s at exit", SaveOnExit.TotalSeconds);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Window layout not written at exit");
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            if (!await Write(Snapshot()))
            {
                logger.LogWarning("Window layout could not be written");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Window layout not written");
        }
    }

    /// <summary>The last write queued: each waits for the one before.</summary>
    private Task<bool> _saving = Task.FromResult(true);

    /// <summary>
    /// Writes a snapshot taken here on the UI thread, off it and after the writes before it (second pass of the review of
    /// WP-112): on the UI thread, SaveOnEnd would wait for a gate held by a continuation posted back to it; on the pool
    /// without an order, an older snapshot could be written over a newer one.
    /// </summary>
    private Task<bool> Write((WindowPlace? Main, IReadOnlyList<WindowSlot> Open, IReadOnlyCollection<Guid> InMain, IReadOnlySet<Guid>? Known) save) =>
        _saving = _saving.ContinueWith(
            _ => layout.SaveAsync(save.Main, save.Open, save.InMain, save.Known, CancellationToken.None),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();

    private (WindowPlace? Main, IReadOnlyList<WindowSlot> Open, IReadOnlyCollection<Guid> InMain, IReadOnlySet<Guid>? Known) Snapshot() =>
    (
        _open.TryGetValue(hub.MainWindow, out var main) ? PlaceOf(main) : null,
        [
            .. hub.Windows.Where(w => !w.IsMain)
                .Select(w => new WindowSlot(w.Id, _open.TryGetValue(w, out var native) ? PlaceOf(native) : null, [.. w.Open.Select(s => s.Id)])),
        ],
        [.. hub.MainWindow.Open.Select(s => s.Id)],
        // Not read yet (the main window closed before its page started) or not readable: nothing is forgotten (review WP-112).
        connections is { IsLoaded: true, LoadError: null } ? connections.Profiles.Select(p => p.Id).ToHashSet() : null
    );
}
