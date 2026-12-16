using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// Review 3.75.0, A8: the agents' chip in the status bar opened their dock unseen – it lives beside the tabs, hidden on the
/// other pages and without a connection.
/// </summary>
public sealed class AgentStatusTests : ComponentTest
{
    public AgentStatusTests() => Services.AddSingleton(new AgentCallLog());

    private IRenderedComponent<AgentStatus> RenderChip(ActiveConnection active) =>
        Render<AgentStatus>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(active));

    [Fact]
    public async Task With_a_connection_the_chip_shows_the_calls_beside_the_tabs_from_any_page()
    {
        await App.Settings.UpdateAsync(s => s with { AgentServer = true }, Ct);
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        App.Shell.ShowSettings();
        var chip = RenderChip(scope.Active);

        await chip.Find("button.agent-status").ClickAsync(new MouseEventArgs());

        Assert.Equal((ShellPage.Explorer, DockPanel.Agents), (App.Shell.Page, App.Shell.Dock));
        await chip.Find("button.agent-status").ClickAsync(new MouseEventArgs());
        Assert.Equal(DockPanel.None, App.Shell.Dock); // seen there: a second click closes it
    }

    [Fact]
    public async Task Without_a_connection_the_chip_only_tells_and_follows_the_connection()
    {
        await App.Settings.UpdateAsync(s => s with { AgentServer = true }, Ct);
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var chip = RenderChip(scope.Active);
        Assert.Single(chip.FindAll("button.agent-status"));

        await scope.Active.DisconnectAsync();

        await chip.WaitForAssertionAsync(() => Assert.Empty(chip.FindAll("button.agent-status")));
        Assert.Single(chip.FindAll("span.agent-status"));
    }
}
