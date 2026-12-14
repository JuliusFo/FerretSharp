using System.Windows;

namespace FerretSharp.App.Services;

/// <summary>
/// Hides the page while its window is minimized (WP-109): the HWND-based WebView2 leaves <c>document.visibilityState</c> on
/// <c>visible</c> when the window only goes to the taskbar (measured in the E2E of WP-109), but sets it to <c>hidden</c> when
/// the control itself is hidden – then a watched tab pauses its rounds, and the page stops drawing. Restored, the control
/// shows its background color until Chromium draws again (as after <c>Hide</c>, <c>.claude/rules/app-host.md</c>).
/// </summary>
internal static class MinimizedPage
{
    public static void Follow(Window window, FrameworkElement webView)
    {
        void Update() => webView.Visibility = window.WindowState == WindowState.Minimized ? Visibility.Hidden : Visibility.Visible;
        window.StateChanged += (_, _) => Update();
        Update();
    }
}
