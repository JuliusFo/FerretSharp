using System.Windows;
using FerretSharp.App.Services;
using FerretSharp.UI.State;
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
        webView.BlazorWebViewInitializing += (_, e) =>
        {
            // Crash reports of the WebView2 may hold what the page showed; without this Windows sends them to Microsoft if it is
            // allowed to (decision of the user, R32). The same in every window: they share one browser process.
            e.EnvironmentOptions ??= new CoreWebView2EnvironmentOptions();
            e.EnvironmentOptions.IsCustomCrashReportingEnabled = true;
        };
        webView.BlazorWebViewInitialized += (_, e) =>
        {
            theme.AttachWebView(window, e.WebView);
            MinimizedPage.Follow(window, e.WebView);
            page.Core = e.WebView.CoreWebView2;
            page.Core.Settings.IsGeneralAutofillEnabled = false; // typed values, of Prod too, would be kept in the WebView2 folder (AH9)
            _ = ForgetTypedAsync(page.Core); // what earlier versions let it keep
            crashes.Attach(page.Core);
        };
        // Only web links leave the app (review 3.31.0, A39). This sees navigations of the page only: a new window (target="_blank", a file
        // dropped on the window) the BlazorWebView opens with the default program without asking here – files are refused in the page
        // (pageGuard.js), and a target="_blank" link must have a fixed https address (deep review 3.84.0 app-host, AH1).
        webView.UrlLoading += (_, e) =>
        {
            if (e.UrlLoadingStrategy == UrlLoadingStrategy.OpenExternally && !OutsideLinks.MayOpen(e.Url))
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

    private static async Task ForgetTypedAsync(CoreWebView2 core)
    {
        try
        {
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.GeneralAutofill);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            // the page is gone already; the next start does it
        }
    }

    /// <summary>Brings the window to the front, out of the taskbar if it was minimized (WP-112: "in window ‹title›").</summary>
    public static void BringForward(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal; // maximized again if it was (measured)
        }

        window.Activate();
    }
}
