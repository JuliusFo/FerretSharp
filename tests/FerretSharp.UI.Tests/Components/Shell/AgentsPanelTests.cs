using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The agents' panel and its button in the dock bar (WP-99) follow what changes outside them: the MCP server setting, a
/// connection connecting, a release withdrawn in the connection dialog (review WP-99: both stayed as they were).
/// </summary>
public sealed class AgentsPanelTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public AgentsPanelTests()
    {
        Services.AddSingleton(new AgentCallLog());
        Services.AddSingleton<IAgentConnections>(new AgentConnections(
            App.Hub, App.Connections, new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json"))));
    }

    [Fact]
    public async Task The_bar_shows_the_agents_button_once_the_server_is_switched_on()
    {
        var label = DockPanels.LabelOf(DockPanel.Agents);
        var rail = Render<DockRail>(p => p.AddCascadingValue(App.Shell).Add(r => r.Lifecycle, App.Lifecycle));
        Assert.Empty(rail.FindAll($"button[aria-label='{label}']"));

        await App.Settings.UpdateAsync(s => s with { AgentServer = true }, Ct);

        await rail.WaitForAssertionAsync(() => Assert.Single(rail.FindAll($"button[aria-label='{label}']")));
    }

    [Fact]
    public async Task A_connection_shows_as_released_once_connected_and_no_more_once_withdrawn()
    {
        var profile = TestApp.Profile("erp-test") with { AgentAccess = AgentAccess.Schema };
        await App.Connections.SaveAsync(profile, null, Ct);
        var panel = Render<AgentsPanel>(p => p.AddCascadingValue(App.Shell));
        Assert.Contains(ShellText.Agents_NoneReleased, panel.Markup, StringComparison.Ordinal);

        await App.OpenAsync(profile);
        await panel.WaitForAssertionAsync(() => Assert.Equal($"erp-test ({ConnectionViewText.ConnectionDialog_AgentsSchema})", panel.Find(".agents-released").TextContent));

        await App.Connections.SaveAsync(profile with { AgentAccess = AgentAccess.Off }, null, Ct);
        await panel.WaitForAssertionAsync(() => Assert.Empty(panel.FindAll(".agents-released")));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }
}
