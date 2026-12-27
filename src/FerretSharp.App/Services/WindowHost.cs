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
/// connection changes window, and when the app ends. Tabs shown in a window of their own (WP-115) get theirs here too, and
/// the place of the last one is remembered when it closes. Runs on the UI thread.
/// </summary>
internal sealed class WindowHost(IServiceProvider services, ConnectionHub hub, ConnectionManager connections, WindowLayout layout,
    AppWork work, LinkInbox links, ILogger<WindowHost> logger)
{
    /// <summary>How far a new window opens below and right of the main window, so both stay visible.</summary>
    private const double NewWindowOffset = 48;

    private readonly Dictionary<ShellWindow, ShellHostWindow> _open = [];

    /// <summary>The native windows of the tabs shown in a window of their own (WP-115), until they have closed.</summary>
    private readonly Dictionary<TabSatellite, SatelliteHostWindow> _satellites = [];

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
        links.BringForward(hub, forward => Application.Current?.Dispatcher.BeginInvoke(forward));
        // A renamed connection renames the window of a tab waiting for it (not open: the hub does not know it). One that is
        // open takes the new name only after this ran (ShellController.OnConnectionsSaved); the hub reports it then.
        connections.Changed += OnChanged;
        work.Satellites.Opened += OnSatelliteOpened;
        work.Satellites.Closed += OnSatelliteClosed;
        work.Satellites.FocusRequested += OnSatelliteFocusRequested;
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
            ShellHostWindow? native = null;
            try
            {
                native = Create(window);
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
                CloseHalfOpen(native);
            }
        }

        foreach (var (window, native) in _open)
        {
            native.Title = WindowTitle.Of(window);
        }

        foreach (var satellite in _satellites.Keys)
        {
            satellite.SetTitle(TitleOf(satellite)); // its connection renamed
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
        PlaceBeside(native, main, remembered?.Width ?? bounds.Width, remembered?.Height ?? bounds.Height);
    }

    /// <summary>A little below and right of <paramref name="owner"/>, on its monitor.</summary>
    private static void PlaceBeside(Window native, Window owner, double width, double height)
    {
        // With different scales Left and Top of the owner mean other pixels for a window not on its monitor yet (code review of R32, 1).
        if (WindowPlacement.ScalesDiffer(NativePlacement.Monitors()) && NativePlacement.Of(owner) is var (pixels, _))
        {
            NativePlacement.Set(native, WindowPlacement.Beside(pixels, NewWindowOffset, width, height));
            return;
        }

        var bounds = NormalBounds(owner);
        native.Left = bounds.Left + NewWindowOffset;
        native.Top = bounds.Top + NewWindowOffset;
        native.Width = width;
        native.Height = height;
    }

    private static void Apply(Window native, WindowPlace place)
    {
        native.WindowStartupLocation = WindowStartupLocation.Manual;
        if (PixelsOn(place, out var pixels) && pixels is not null)
        {
            NativePlacement.Set(native, pixels);
        }
        else
        {
            native.Left = place.Left;
            native.Top = place.Top;
            native.Width = place.Width;
            native.Height = place.Height;
        }

        if (place.Maximized)
        {
            native.WindowState = WindowState.Maximized; // on the monitor of its normal bounds
        }
    }

    /// <summary>
    /// The window's title bar would be on a screen: the middle of its top edge lies in the virtual screen (all monitors).
    /// Proposal (not confirmed by the user): the bounding box of the monitors, not each monitor, decides – a gap between monitors of
    /// different sizes counts as on screen. With monitors of different scales each monitor decides (<see cref="WindowPlacement"/>).
    /// </summary>
    private static bool IsOnScreen(WindowPlace place)
    {
        if (PixelsOn(place, out var pixels))
        {
            return pixels is not null;
        }

        var x = place.Left + place.Width / 2;
        var y = place.Top + 8;
        return x >= SystemParameters.VirtualScreenLeft && x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            && y >= SystemParameters.VirtualScreenTop && y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
    }

    /// <summary>
    /// The place counts in physical pixels: the monitors have different scales, and it was remembered so. <paramref name="pixels"/> is where
    /// it is then, null for no screen.
    /// </summary>
    private static bool PixelsOn(WindowPlace place, out PixelBounds? pixels)
    {
        pixels = null;
        if (place.Pixels is not { IsUsable: true } remembered || NativePlacement.Monitors() is not { Count: > 1 } monitors || !WindowPlacement.ScalesDiffer(monitors))
        {
            return false;
        }

        pixels = WindowPlacement.On(remembered, monitors);
        return true;
    }

    private static Rect NormalBounds(Window window) =>
        window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;

    private static WindowPlace? PlaceOf(Window window) =>
        NormalBounds(window) is { IsEmpty: false } bounds
            ? NativePlacement.Of(window) is var (pixels, maximized)
                ? new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized, pixels)
                : new WindowPlace(bounds.Left, bounds.Top, bounds.Width, bounds.Height, window.WindowState == WindowState.Maximized)
            : null;

    private string TitleOf(TabSatellite satellite) =>
        WindowTitle.OfTab(satellite.Tab.Caption, satellite.ConnectionName(hub, connections)); // also while it waits (second review WP-115)

    /// <summary>A tab goes into a window of its own (WP-115): its native window opens, at the place of the last one.</summary>
    private void OnSatelliteOpened(TabSatellite satellite)
    {
        if (_ending)
        {
            return;
        }

        SatelliteHostWindow? opened = null;
        try
        {
            var native = opened = ActivatorUtilities.CreateInstance<SatelliteHostWindow>(services, satellite);
            satellite.SetTitle(TitleOf(satellite));
            native.Title = satellite.Title;
            satellite.TitleChanged += () => native.Title = satellite.Title;
            // After the window's own handler, which may cancel while work runs on the tab's workspace.
            native.Closing += (_, e) =>
            {
                if (!e.Cancel && !_ending && PlaceOf(native) is { } place)
                {
                    Queue(() => layout.SaveSatelliteAsync(place, CancellationToken.None));
                }
            };
            native.Closed += (_, _) => _satellites.Remove(satellite);
            _satellites[satellite] = native;
            PlaceSatellite(native, satellite);
            native.Show();
        }
        catch (Exception ex)
        {
            // The tab would be out of its bar and on no screen: it goes back.
            logger.LogError(ex, "A tab's window could not be opened; the tab stays in its bar");
            _satellites.Remove(satellite);
            work.Return(satellite, hub);
            CloseHalfOpen(opened);
        }
    }

    /// <summary>A window whose opening failed after it was created: its WebView and events would stay (review 3.83.0 windows, A24).</summary>
    private void CloseHalfOpen(Window? native)
    {
        try
        {
            native?.Close();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "A window that did not open could not be closed either");
        }
    }

    /// <summary>
    /// The satellite ended: its tab came back to the bar (its window is closing already) or left its workspace (closed,
    /// disconnected) – then its window closes here, after the event, without giving anything back.
    /// </summary>
    private void OnSatelliteClosed(TabSatellite satellite)
    {
        if (!_satellites.TryGetValue(satellite, out var native))
        {
            return;
        }

        native.ClosedByHost = true;
        // Not inside the window's own Closing (closing it gave the tab back): WPF refuses a Close while a window closes.
        native.Dispatcher.BeginInvoke(() =>
        {
            if (_satellites.ContainsKey(satellite))
            {
                native.Close();
            }
        });
    }

    private void OnSatelliteFocusRequested(TabSatellite satellite)
    {
        if (_satellites.TryGetValue(satellite, out var native))
        {
            native.BringForward();
        }
    }

    /// <summary>
    /// A tab's window opens where the last one was; without that place, or when its monitor is gone, a little below and right
    /// of the window of its connection, smaller than it (proposal, not confirmed by the user).
    /// </summary>
    private void PlaceSatellite(SatelliteHostWindow native, TabSatellite satellite)
    {
        var remembered = layout.Satellite is { } place && IsOnScreen(place) ? place : null;
        if (satellite.At is not null && NativePlacement.Monitors() is { } monitors && WindowPlacement.ScalesDiffer(monitors))
        {
            // The page names the place in the scale of its own window; Windows knows where the pointer is (code review of WP-115, K2).
            if (NativePlacement.Pointer() is var (x, y)
                && WindowPlacement.Under(x, y, DropGrip, remembered?.Width ?? native.Width, remembered?.Height ?? native.Height, monitors) is { } under)
            {
                NativePlacement.Set(native, under);
                return;
            }
        }
        else if (satellite.At is { } at)
        {
            // Dragged out of its window: the size of the last one, its title bar under the pointer.
            var dropped = new WindowPlace(at.X - DropGrip, at.Y - DropGrip / 2,
                remembered?.Width ?? native.Width, remembered?.Height ?? native.Height);
            if (IsOnScreen(dropped))
            {
                Apply(native, dropped);
                return;
            }
        }

        if (remembered is not null)
        {
            Apply(native, remembered);
            return;
        }

        var owner = hub.OwnerOf(satellite.Tab.WorkspaceId) is { } scope ? hub.WindowOf(scope) : hub.MainWindow;
        if (!_open.TryGetValue(owner, out var beside) && !_open.TryGetValue(hub.MainWindow, out beside))
        {
            return;
        }

        var bounds = NormalBounds(beside);
        PlaceBeside(native, beside, Math.Max(native.MinWidth, bounds.Width * 0.6), Math.Max(native.MinHeight, bounds.Height * 0.7));
    }

    /// <summary>How far left of the pointer a tab's window opens when its tab was dropped outside: the tab's caption under it.</summary>
    private const double DropGrip = 40;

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
            if (!Write(Snapshot()).Wait(ExitLimits.WindowLayout))
            {
                logger.LogWarning("Window layout not written within {Seconds} s at exit", ExitLimits.WindowLayout.TotalSeconds);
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
        Queue(() => layout.SaveAsync(save.Main, save.Open, save.InMain, save.Known, CancellationToken.None));

    /// <summary>A write of the layout after the ones before it, off the UI thread (see <see cref="Write"/>); failures go to the log.</summary>
    private Task<bool> Queue(Func<Task<bool>> write) =>
        _saving = _saving.ContinueWith(
            async _ =>
            {
                try
                {
                    return await write();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Window layout not written");
                    return false;
                }
            },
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
