using System.Windows;
using FerretSharp.App.Services;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace FerretSharp.App.Views;

/// <summary>
/// The native window of a tab shown in a window of its own (WP-115): one tab in its own WebView on the shared WebView2
/// environment, without <c>Owner</c> (a taskbar button of its own, it may stand on another monitor). Closing it gives the tab
/// back to the bar of its connection's window – unless work runs on its workspace (it stays open and says so). When the tab
/// leaves its workspace, <see cref="WindowHost"/> closes it without giving anything back.
/// </summary>
public partial class SatelliteHostWindow : Window
{
    private readonly TabSatellite _satellite;
    private CoreWebView2? _core;

    public SatelliteHostWindow(IServiceProvider services, TabSatellite satellite, ConnectionHub hub, AppWork work, WindowTheme theme,
        ExitGuard exitGuard, WebViewCrashGuard crashes, ILogger<SatelliteHostWindow> logger)
    {
        _satellite = satellite;
        theme.PrepareWebViewBackground();
        InitializeComponent();

        WebView.Services = services;
        WebView.RootComponents[0].Parameters = new Dictionary<string, object?> { [nameof(UI.SatelliteShell.SatelliteId)] = satellite.Id };
        theme.Attach(this);
        WebView.BlazorWebViewInitialized += (_, e) =>
        {
            theme.AttachWebView(this, e.WebView);
            _core = e.WebView.CoreWebView2;
            crashes.Attach(_core);
        };
        // Only web links leave the app, as in the shell's windows (review 3.31.0, A39).
        WebView.UrlLoading += (_, e) =>
        {
            if (e.UrlLoadingStrategy == Microsoft.AspNetCore.Components.WebView.UrlLoadingStrategy.OpenExternally
                && e.Url.Scheme != Uri.UriSchemeHttps)
            {
                e.UrlLoadingStrategy = Microsoft.AspNetCore.Components.WebView.UrlLoadingStrategy.CancelLoad;
            }
        };
        Activated += (_, _) => satellite.Focused = true;
        Deactivated += (_, _) => satellite.Focused = false;

        Closing += (_, e) =>
        {
            if (ClosedByHost || exitGuard.IsExiting || !satellite.IsOpen)
            {
                return;
            }

            // The view is built anew in the bar: work running on its workspace finishes first (decision of the user 2026-12-10).
            var shell = hub.OwnerOf(satellite.Tab.WorkspaceId) is { } scope ? hub.WindowOf(scope).Controller : null;
            if (!crashes.IsPageDead(_core) && shell?.Lifecycle.SatelliteCloseRefused(satellite) == true)
            {
                e.Cancel = true;
                logger.LogInformation("Tab window not closing: work runs on its workspace, or a form value is not valid");
                return;
            }

            logger.LogInformation("Tab window closing, its tab goes back to the bar");
            work.Return(satellite, hub);
        };
        Closed += (_, _) =>
        {
            satellite.Focused = false;
            if (_core is { } core)
            {
                crashes.Detach(core);
            }

            // Its page ends with it (BlazorWebView does not on its own; review WP-112).
            _ = crashes.Logged(async () => await WebView.DisposeAsync());
        };
    }

    /// <summary>The satellite shown here.</summary>
    public TabSatellite Satellite => _satellite;

    /// <summary>Set when the host closes the window because the satellite ended (its tab left): nothing is given back or asked.</summary>
    public bool ClosedByHost { get; set; }

    /// <summary>Brings the window to the front, out of the taskbar if it was minimized.</summary>
    public void BringForward()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }
}
