using System.Windows;
using FerretSharp.App.Services;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Web.WebView2.Core;

namespace FerretSharp.App.Views;

/// <summary>
/// What every native window with a page does the same way – the shell's windows and those of single tabs: theme, crash guard,
/// and which links may leave the app. Once, so that another window cannot miss the last one (review 3.83.0, B2).
/// </summary>
internal sealed class HostPage
{
    private HostPage()
    {
    }

    /// <summary>The page's WebView2; null until it is initialized.</summary>
    public CoreWebView2? Core { get; private set; }

    public static HostPage Attach(Window window, BlazorWebView webView, WindowTheme theme, WebViewCrashGuard crashes)
    {
        var page = new HostPage();
        theme.Attach(window);
        webView.BlazorWebViewInitialized += (_, e) =>
        {
            theme.AttachWebView(window, e.WebView);
            MinimizedPage.Follow(window, e.WebView);
            page.Core = e.WebView.CoreWebView2;
            crashes.Attach(page.Core);
        };
        // Only web links leave the app (release notes, GitHub): BlazorWebView opens every other URL with the system's default
        // handler – a file dropped on the window would be opened or run (review 3.31.0, A39).
        webView.UrlLoading += (_, e) =>
        {
            if (e.UrlLoadingStrategy == UrlLoadingStrategy.OpenExternally && e.Url.Scheme != Uri.UriSchemeHttps)
            {
                e.UrlLoadingStrategy = UrlLoadingStrategy.CancelLoad;
            }
        };
        window.Closed += (_, _) =>
        {
            if (page.Core is { } core)
            {
                crashes.Detach(core);
            }
        };
        return page;
    }

    /// <summary>Brings the window to the front, out of the taskbar if it was minimized (WP-112: "in window ‹title›").</summary>
    public static void BringForward(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }
}
