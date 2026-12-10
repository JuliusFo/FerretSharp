using System.Windows;
using FerretSharp.App.Views;
using FerretSharp.Core.Connections;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.App.Services;

/// <summary>
/// The native windows of the shell (WP-112): one <see cref="ShellHostWindow"/> per <see cref="ShellWindow"/> of the hub. A
/// window the UI opens (a connection moved to a new window) gets its native window here, a window asked to come forward
/// comes forward, and every title follows the window's connections. Runs on the UI thread.
/// </summary>
internal sealed class WindowHost(IServiceProvider services, ConnectionHub hub, ConnectionManager connections)
{
    /// <summary>How far a new window opens below and right of the main window, so both stay visible.</summary>
    private const double NewWindowOffset = 48;

    private readonly Dictionary<ShellWindow, ShellHostWindow> _open = [];

    /// <summary>The main window has closed: the app ends, no window opens any more.</summary>
    private bool _ended;

    /// <summary>Creates the main window (not shown yet) and starts following the hub.</summary>
    public ShellHostWindow OpenMain()
    {
        hub.Changed += OnChanged;
        hub.FocusRequested += OnFocusRequested;
        connections.Changed += OnChanged; // a renamed connection renames its window
        var main = Create(hub.MainWindow);
        main.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        main.Closed += (_, _) => _ended = true;
        return main;
    }

    private ShellHostWindow Create(ShellWindow window)
    {
        var native = ActivatorUtilities.CreateInstance<ShellHostWindow>(services, window);
        native.Title = WindowTitle.Of(window);
        native.Closed += (_, _) => _open.Remove(window);
        _open[window] = native;
        return native;
    }

    private void OnChanged()
    {
        if (Application.Current?.Dispatcher is not { } dispatcher || _ended)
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
            var native = Create(window);
            Place(native);
            native.Show();
        }

        foreach (var (window, native) in _open)
        {
            native.Title = WindowTitle.Of(window);
        }
    }

    /// <summary>A new window opens as large as the main window, a little below and right of it.</summary>
    private void Place(ShellHostWindow native)
    {
        if (!_open.TryGetValue(hub.MainWindow, out var main))
        {
            return;
        }

        var bounds = main.WindowState == WindowState.Normal ? new Rect(main.Left, main.Top, main.Width, main.Height) : main.RestoreBounds;
        native.Left = bounds.Left + NewWindowOffset;
        native.Top = bounds.Top + NewWindowOffset;
        native.Width = bounds.Width;
        native.Height = bounds.Height;
    }

    private void OnFocusRequested(ShellWindow window)
    {
        if (_open.TryGetValue(window, out var native))
        {
            native.BringForward();
        }
    }
}
