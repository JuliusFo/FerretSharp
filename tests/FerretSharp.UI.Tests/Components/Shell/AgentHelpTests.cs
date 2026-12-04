using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Settings;
using FerretSharp.Mcp;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The help on agents (WP-99) names every tool of the MCP server exactly once – a new tool without a place in the help fails
/// here – and its links lead to the settings and, with a connection, to the agents' calls (the help also shows without one,
/// decision of the user 2026-12-04; the agents' dock does not).
/// </summary>
public sealed class AgentHelpTests : ComponentTest
{
    private IRenderedComponent<AgentHelp> RenderHelp(ActiveConnection active) =>
        Render<AgentHelp>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(active));

    [Fact]
    public void The_help_names_every_tool_of_the_server_once()
    {
        var help = RenderHelp(App.Hub.Shown.Active);
        var tools = AgentTools.All(new AgentToolbox(Substitute.For<IAgentConnections>())).Select(t => t.Name).Order().ToList();

        Assert.Equal(tools, help.FindAll(".help-tools code").Select(c => c.TextContent).Order().ToList());
    }

    [Fact]
    public async Task With_a_connection_its_links_open_the_agent_settings_with_the_help_and_the_agents_calls_beside_the_tabs()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        App.Shell.ShowExplorer();
        App.Shell.ShowAgentHelp();
        var help = RenderHelp(scope.Active);

        // Second review of the help: the help went away as the reader followed its own link.
        await help.FindAll("button.link-btn")[0].ClickAsync(new MouseEventArgs());
        Assert.Equal((ShellPage.Settings, SettingsPart.Agents), (App.Shell.Page, App.Shell.RequestedSettingsPart));
        Assert.True(App.Shell.HelpBesidePage(workareaShown: false));

        await help.FindAll("button.link-btn")[1].ClickAsync(new MouseEventArgs());
        Assert.Equal((ShellPage.Explorer, DockPanel.Agents), (App.Shell.Page, App.Shell.Dock));
    }

    /// <summary>Review of the help: without parameters of its own the help did not render when the connection went.</summary>
    [Fact]
    public async Task The_way_to_the_agents_calls_goes_when_the_connection_goes()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var help = RenderHelp(scope.Active);
        Assert.Equal(2, help.FindAll("button.link-btn").Count);

        await scope.Active.DisconnectAsync();

        help.WaitForAssertion(() => Assert.Single(help.FindAll("button.link-btn")));
    }

    [Fact]
    public void Without_a_connection_it_offers_no_way_to_the_agents_calls()
    {
        var help = RenderHelp(App.Hub.Shown.Active);

        Assert.False(App.Hub.Shown.Active.IsConnected);
        Assert.Single(help.FindAll("button.link-btn")); // only the settings
    }
}
