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

    /// <summary>Deep review 3.84.0 outside input, OA10: each call of an agent in a loop rendered the panel and the status bar.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Calls_that_come_while_the_window_is_busy_render_once(bool inPanel)
    {
        var log = Services.GetRequiredService<AgentCallLog>();
        IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> shown = inPanel
            ? Render<AgentsPanel>(p => p.AddCascadingValue(App.Shell))
            : Render<AgentStatus>(p => p.AddCascadingValue(App.Shell));
        var before = shown.RenderCount;

        await shown.InvokeAsync(() =>
        {
            var agent = new Thread(() =>
            {
                for (var i = 0; i < 50; i++)
                {
                    log.Add(new AgentCall(DateTimeOffset.UtcNow, "count", null, null, TimeSpan.Zero, null));
                }
            });
            agent.Start();
            agent.Join(); // the window's thread is held: all of them wait for it
        });

        await shown.WaitForAssertionAsync(() => Assert.NotEqual(before, shown.RenderCount));
        Assert.InRange(shown.RenderCount - before, 1, 2);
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
