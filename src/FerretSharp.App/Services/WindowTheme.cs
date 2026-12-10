using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FerretSharp.Core.Settings;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ThemeMode = FerretSharp.Core.Settings.ThemeMode;

namespace FerretSharp.App.Services;

/// <summary>
/// Light/dark for every window (WP-112: the main window and the others): native chrome (title bar, background behind the WebView) and the WebView's
/// <c>prefers-color-scheme</c>, which the CSS and the grid follow. The mode comes from the settings and can change at
/// runtime; <c>--theme=dark|light</c> overrides it for the session (tests, screenshots).
/// </summary>
public sealed class WindowTheme
{
    private const int DwmUseImmersiveDarkMode = 20;
    private static readonly Color DarkBackground = Color.FromRgb(0x14, 0x15, 0x18);
    private static readonly Color LightBackground = Color.FromRgb(0xf4, 0xf4, 0xf6);

    /// <summary>The open windows with their WebView control once it is there (UI thread only).</summary>
    private readonly Dictionary<Window, Microsoft.Web.WebView2.Wpf.WebView2?> _windows = [];

    private WindowTheme(bool? sessionOverride, ThemeMode mode)
    {
        SessionOverride = sessionOverride;
        Mode = mode;
    }

    /// <summary>true/false when forced via <c>--theme=dark|light</c>; null otherwise.</summary>
    public bool? SessionOverride { get; }

    /// <summary>The saved choice (System follows Windows).</summary>
    public ThemeMode Mode { get; private set; }

    public bool IsDark => SessionOverride ?? Mode switch
    {
        ThemeMode.Dark => true,
        ThemeMode.Light => false,
        _ => IsSystemDark(),
    };

    public static WindowTheme Create(IEnumerable<string> args, ThemeMode mode)
    {
        return new WindowTheme(CommandLine.ValueOf(args, CommandLine.Theme)?.ToLowerInvariant() switch
        {
            "dark" => true,
            "light" => false,
            _ => null,
        }, mode);
    }

    /// <summary>Must run before the WebView2 environment is created to avoid a white flash on startup.</summary>
    public void PrepareWebViewBackground()
    {
        var c = IsDark ? DarkBackground : LightBackground;
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", $"FF{c.R:X2}{c.G:X2}{c.B:X2}");
    }

    public void Attach(Window window)
    {
        _windows[window] = null;
        ApplyWindow(window);
        window.SourceInitialized += (_, _) => ApplyWindow(window);

        // In System mode the title bar follows Windows; the WebView does so by itself (PreferredColorScheme.Auto).
        UserPreferenceChangedEventHandler handler = (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
            {
                window.Dispatcher.Invoke(() =>
                {
                    ApplyWindow(window);
                    ApplyWebView(window); // the background behind the page follows Windows too (System mode)
                });
            }
        };
        SystemEvents.UserPreferenceChanged += handler;
        window.Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= handler;
            _windows.Remove(window);
            // If the WebView never came up (runtime missing or broken), AttachWebView did not clear it: other programs
            // started while the app ends would still inherit it (code review of WP-95).
            Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", null);
        };
    }

    /// <summary>The control, not only its <see cref="CoreWebView2"/>: its background follows a mode chosen at runtime.</summary>
    public void AttachWebView(Window window, Microsoft.Web.WebView2.Wpf.WebView2 webView)
    {
        _windows[window] = webView;
        // Read once, when the environment was created: every program started afterwards would inherit it – the code editor,
        // the ModelHost, a terminal opened from the app (as in RepoBoard, review 1.3.0, A20). From here on
        // DefaultBackgroundColor sets it.
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", null);
        ApplyWebView(window);
    }

    /// <summary>Switches every window immediately (UI thread). With a session override the windows keep the forced theme.</summary>
    public void SetMode(ThemeMode mode)
    {
        Mode = mode;
        foreach (var window in _windows.Keys.ToList())
        {
            ApplyWindow(window);
            ApplyWebView(window);
        }
    }

    private void ApplyWindow(Window window)
    {
        var dark = IsDark;
        window.Background = new SolidColorBrush(dark ? DarkBackground : LightBackground);

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var value = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref value, sizeof(int));
        }
    }

    /// <summary>
    /// Also from a change of Windows' settings, which may come while the app ends: a WebView already gone (or whose browser
    /// process crashed) is left alone – the exception would go back into the thread of <see cref="SystemEvents"/>.
    /// </summary>
    private void ApplyWebView(Window window)
    {
        try
        {
            if (_windows.GetValueOrDefault(window) is not { CoreWebView2: { } core } webView)
            {
                return;
            }

            // The background behind the page (ADR 0054: the HWND control shows it until the first frame after it was hidden)
            // in the mode shown now: WEBVIEW2_DEFAULT_BACKGROUND_COLOR is read once, at the start.
            var c = IsDark ? DarkBackground : LightBackground;
            webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
            core.Profile.PreferredColorScheme = SessionOverride switch
            {
                true => CoreWebView2PreferredColorScheme.Dark,
                false => CoreWebView2PreferredColorScheme.Light,
                null => Mode switch
                {
                    ThemeMode.Dark => CoreWebView2PreferredColorScheme.Dark,
                    ThemeMode.Light => CoreWebView2PreferredColorScheme.Light,
                    _ => CoreWebView2PreferredColorScheme.Auto,
                },
            };
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or COMException)
        {
            Serilog.Log.Warning(ex, "Applying the theme to the WebView failed");
        }
    }

    private static bool IsSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
