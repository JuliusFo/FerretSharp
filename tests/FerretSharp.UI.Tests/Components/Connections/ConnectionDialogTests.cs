using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Connections;

/// <summary>A dialog left open in one window while another one changes the same connection.</summary>
public sealed class ConnectionDialogTests : ComponentTest
{
    private static readonly ConnectionProfile Erp = TestApp.Profile("ERP") with { AgentAccess = AgentAccess.Data, AgentUi = true };

    /// <summary>It wrote back what the other had taken away: read-only and the release for agents.</summary>
    [Fact]
    public async Task Saving_keeps_what_another_window_changed_meanwhile()
    {
        await App.Connections.SaveAsync(Erp, "pw", Ct);
        var dialog = Dialog(Erp);
        await App.Connections.SaveAsync(Erp with { ReadOnly = true, AgentAccess = AgentAccess.Off, AgentUi = false }, null, Ct);

        await SaveAsync(dialog, name: "ERP neu");

        await dialog.WaitForAssertionAsync(() => Assert.Equal("ERP neu", Saved.Name));
        Assert.Equal((true, AgentAccess.Off, false), (Saved.ReadOnly, Saved.AgentAccess, Saved.AgentUi));
    }

    [Fact]
    public async Task If_both_changed_the_protection_nothing_is_saved_and_the_current_state_shown()
    {
        await App.Connections.SaveAsync(Erp, "pw", Ct);
        var dialog = Dialog(Erp);
        await App.Connections.SaveAsync(Erp with { AgentAccess = AgentAccess.Off, AgentUi = false }, null, Ct);
        await ReadOnlyBox(dialog).ChangeAsync(new() { Value = true });

        await SaveAsync(dialog, name: "ERP neu");

        await dialog.WaitForAssertionAsync(() => Assert.Contains("Ein anderes Fenster", dialog.Find(".test-result.error").TextContent, StringComparison.Ordinal));
        Assert.Equal(("ERP", false, AgentAccess.Off), (Saved.Name, Saved.ReadOnly, Saved.AgentAccess));
        Assert.Equal("ERP neu", dialog.Find("input.field").GetAttribute("value")); // the other changes of the user stay in the fields
        Assert.False(ReadOnlyBox(dialog).HasAttribute("checked"));

        await ReadOnlyBox(dialog).ChangeAsync(new() { Value = true });
        await dialog.Find("footer button.primary").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.Equal(("ERP neu", true, AgentAccess.Off), (Saved.Name, Saved.ReadOnly, Saved.AgentAccess)));
    }

    /// <summary>Handed the profile of an open session, which keeps its old settings until connected again, it showed those – and saving left the others.</summary>
    [Fact]
    public async Task It_opens_with_the_connection_as_it_is_saved()
    {
        await App.Connections.SaveAsync(Erp with { ReadOnly = true }, "pw", Ct);

        Assert.True(ReadOnlyBox(Dialog(Erp)).HasAttribute("checked"));
    }

    private ConnectionProfile Saved => App.Connections.Profiles.Single();

    private static AngleSharp.Dom.IElement ReadOnlyBox(IRenderedComponent<ConnectionDialog> dialog) =>
        dialog.FindAll("label.check").First(l => l.TextContent.Contains("Schreibgeschützt", StringComparison.Ordinal)).QuerySelector("input")!;

    private static async Task SaveAsync(IRenderedComponent<ConnectionDialog> dialog, string name)
    {
        await dialog.Find("input.field").InputAsync(new() { Value = name });
        await dialog.Find("footer button.primary").ClickAsync(new());
    }

    private IRenderedComponent<ConnectionDialog> Dialog(ConnectionProfile profile)
    {
        Services.AddSingleton(Substitute.For<IFileOpenService>());
        Services.AddSingleton(Substitute.For<IConnectionTester>());
        return Render<ConnectionDialog>(p => p.AddCascadingValue(App.Shell).Add(d => d.Request, new ConnectionDialogRequest(ConnectionDialogMode.Edit, profile)));
    }
}
