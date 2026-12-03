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
/// Light/dark for the whole window: native chrome (title bar, background behind the WebView) and the WebView's
/// <c>prefers-color-scheme</c>, which the CSS and the grid follow. The mode comes from the settings and can change at
/// runtime; <c>--theme=dark|light</c> overrides it for the session (tests, screenshots).
/// </summary>
public sealed class WindowTheme
{
    private const int DwmUseImmersiveDarkMode = 20;
    private static readonly Color DarkBackground = Color.FromRgb(0x14, 0x15, 0x18);
    private static readonly Color LightBackground = Color.FromRgb(0xf4, 0xf4, 0xf6);

    private Window? _window;
    private Microsoft.Web.WebView2.Wpf.WebView2? _webView;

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
        _window = window;
        ApplyWindow();
        window.SourceInitialized += (_, _) => ApplyWindow();

        // In System mode the title bar follows Windows; the WebView does so by itself (PreferredColorScheme.Auto).
        UserPreferenceChangedEventHandler handler = (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
            {
                window.Dispatcher.Invoke(() =>
                {
                    ApplyWindow();
                    ApplyWebView(); // the background behind the page follows Windows too (System mode)
                });
            }
        };
        SystemEvents.UserPreferenceChanged += handler;
        window.Closed += (_, _) =>
        {
            SystemEvents.UserPreferenceChanged -= handler;
            // If the WebView never came up (runtime missing or broken), AttachWebView did not clear it: programs started
            // while the app ends (a restart) would still inherit it (code review of WP-95).
            Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", null);
        };
    }

    /// <summary>The control, not only its <see cref="CoreWebView2"/>: its background follows a mode chosen at runtime.</summary>
    public void AttachWebView(Microsoft.Web.WebView2.Wpf.WebView2 webView)
    {
        _webView = webView;
        // Read once, when the environment was created: every program started afterwards would inherit it – the code editor,
        // the ModelHost, a terminal opened from the app (as in RepoBoard, review 1.3.0, A20). From here on
        // DefaultBackgroundColor sets it.
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", null);
        ApplyWebView();
    }

    /// <summary>Switches immediately (UI thread). With a session override the window keeps the forced theme.</summary>
    public void SetMode(ThemeMode mode)
    {
        Mode = mode;
        ApplyWindow();
        ApplyWebView();
    }

    private void ApplyWindow()
    {
        if (_window is not { } window)
        {
            return;
        }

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
    private void ApplyWebView()
    {
        try
        {
            if (_webView?.CoreWebView2 is not { } core)
            {
                return;
            }

            // The background behind the page (ADR 0054: the HWND control shows it until the first frame after it was hidden)
            // in the mode shown now: WEBVIEW2_DEFAULT_BACKGROUND_COLOR is read once, at the start.
            var c = IsDark ? DarkBackground : LightBackground;
            _webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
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
