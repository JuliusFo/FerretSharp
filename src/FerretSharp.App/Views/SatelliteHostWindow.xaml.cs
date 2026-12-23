using System.Windows;
using FerretSharp.App.Services;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;

namespace FerretSharp.App.Views;

/// <summary>
/// The native window of a tab shown in a window of its own (WP-115): one tab in its own WebView on the shared WebView2
/// environment, without <c>Owner</c> (a taskbar button of its own, it may stand on another monitor). Closing it gives the tab
/// back to the bar of its connection's window – unless work runs on its workspace (it stays open and says so). When the tab
/// leaves its workspace, <see cref="WindowHost"/> closes it without giving anything back.
/// </summary>
public partial class SatelliteHostWindow : Window
{
    public SatelliteHostWindow(IServiceProvider services, TabSatellite satellite, ConnectionHub hub, AppWork work, WindowTheme theme,
        ExitGuard exitGuard, WebViewCrashGuard crashes, ILogger<SatelliteHostWindow> logger)
    {
        theme.PrepareWebViewBackground();
        InitializeComponent();

        WebView.Services = services;
        WebView.RootComponents[0].Parameters = new Dictionary<string, object?> { [nameof(UI.SatelliteShell.SatelliteId)] = satellite.Id };
        var page = HostPage.Attach(this, WebView, theme, crashes);
        Activated += (_, _) => satellite.Focused = true;
        Deactivated += (_, _) => satellite.Focused = false;

        Closing += (_, e) =>
        {
            if (ClosedByHost || exitGuard.IsExiting || exitGuard.SessionEnds || !satellite.IsOpen)
            {
                return;
            }

            var shell = hub.OwnerOf(satellite.Tab.WorkspaceId) is { } scope ? hub.WindowOf(scope).Controller : null;
            if (crashes.IsPageDead(page.Core) || shell is null)
            {
                logger.LogInformation("Tab window closing, its tab goes back to the bar");
                work.Return(satellite, hub);
                return;
            }

            // The view is built anew in the bar: its page is asked first whether a value is being typed (review WP-115), and
            // work running on its workspace finishes first (proposal, not confirmed). Asking is asynchronous, so this close
            // waits: giving the tab back ends the satellite, and the host closes the window then (ClosedByHost).
            e.Cancel = true;
            _ = crashes.Logged(async () =>
            {
                if (!await shell.Lifecycle.ReturnFromSatelliteAsync(satellite))
                {
                    logger.LogInformation("Tab window not closing: a value is typed, work runs on its workspace, or a form value is not valid");
                }
            });
        };
        Closed += (_, _) =>
        {
            satellite.Focused = false;
            // Its page ends with it (BlazorWebView does not on its own; review WP-112).
            _ = crashes.Logged(async () => await WebView.DisposeAsync());
        };
    }

    /// <summary>Set when the host closes the window because the satellite ended (its tab left): nothing is given back or asked.</summary>
    public bool ClosedByHost { get; set; }

    /// <inheritdoc cref="HostPage.BringForward"/>
    public void BringForward() => HostPage.BringForward(this);
}
