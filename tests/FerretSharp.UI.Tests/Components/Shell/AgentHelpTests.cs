using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Settings;
using FerretSharp.Mcp;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The help on agents (WP-99) names every tool of the MCP server exactly once – a new tool without a place in the help fails
/// here – and its links lead to the settings and to the agents' calls.
/// </summary>
public sealed class AgentHelpTests : ComponentTest
{
    [Fact]
    public void The_help_names_every_tool_of_the_server_once()
    {
        var help = Render<AgentHelp>(p => p.AddCascadingValue(App.Shell));
        var tools = AgentTools.All(new AgentToolbox(Substitute.For<IAgentConnections>())).Select(t => t.Name).Order().ToList();

        Assert.Equal(tools, help.FindAll(".help-tools code").Select(c => c.TextContent).Order().ToList());
    }

    [Fact]
    public async Task Its_links_open_the_agent_settings_and_the_agents_calls()
    {
        var help = Render<AgentHelp>(p => p.AddCascadingValue(App.Shell));
        var links = help.FindAll("button.link-btn");

        await links[0].ClickAsync(new MouseEventArgs());
        Assert.Equal(SettingsPart.Agents, App.Shell.RequestedSettingsPart);

        await help.FindAll("button.link-btn")[1].ClickAsync(new MouseEventArgs());
        Assert.Equal(DockPanel.Agents, App.Shell.Dock);
    }

    [Fact]
    public void Show_agent_help_opens_the_help_dock_on_agents()
    {
        App.Shell.ShowPlSqlHelp();

        App.Shell.ShowAgentHelp();

        Assert.Equal((DockPanel.Help, HelpTopic.Agents), (App.Shell.Dock, App.Shell.HelpTopic));
    }
}
