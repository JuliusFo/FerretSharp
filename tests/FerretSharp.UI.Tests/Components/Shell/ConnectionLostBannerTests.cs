using Bunit;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>Review 3.83.0, A2: with reconnecting by itself off (the default), the banner said only that everything comes back.</summary>
public sealed class ConnectionLostBannerTests : ComponentTest
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_banner_says_what_reconnecting_drops(bool withWork)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        if (withWork)
        {
            App.AddPendingWork(scope);
        }

        scope.Active.ReportLost(TestApp.LostError());
        using var reconnect = new AutoReconnect(App.Shell, App.Hub, App.Editing, App.Settings, App.Lifecycle.ReconnectByItselfAsync, _ => { },
            NullLogger<AutoReconnect>.Instance, App.Time);

        var banner = Render<ConnectionLostBanner>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(scope)
            .AddCascadingValue(reconnect).Add(b => b.Lifecycle, App.Lifecycle));

        Assert.Equal(withWork, banner.Markup.Contains(ShellText.LostBanner_ReconnectDrops, StringComparison.Ordinal));
        await banner.Find("button.primary").ClickAsync(new());
        Assert.Equal(withWork, App.Lifecycle.ConfirmDrop is not null);
    }
}
