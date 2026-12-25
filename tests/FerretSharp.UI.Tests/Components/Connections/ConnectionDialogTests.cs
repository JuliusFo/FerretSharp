using Bunit;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Connections;

public sealed class ConnectionDialogTests : ComponentTest
{
    /// <summary>A dialog left open in one window while another made the connection read-only and took it back from agents wrote both back.</summary>
    [Fact]
    public async Task Saving_keeps_what_another_window_changed_meanwhile()
    {
        var profile = TestApp.Profile("ERP") with { AgentAccess = AgentAccess.Data, AgentUi = true };
        await App.Connections.SaveAsync(profile, "pw", Ct);
        var dialog = Dialog(profile);
        await App.Connections.SaveAsync(profile with { ReadOnly = true, AgentAccess = AgentAccess.Off, AgentUi = false }, null, Ct);

        await dialog.Find("input.field").InputAsync(new() { Value = "ERP neu" });
        await dialog.Find("footer button.primary").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.Equal("ERP neu", App.Connections.Profiles.Single().Name));
        Assert.Equal((true, AgentAccess.Off, false), App.Connections.Profiles.Single() is var saved ? (saved.ReadOnly, saved.AgentAccess, saved.AgentUi) : default);
    }

    /// <summary>As SQL*Plus takes it, the password would stand in connections.json.</summary>
    [Theory]
    [InlineData("app_a/geheim", false)]
    [InlineData("app_a@db01", false)]
    [InlineData("\"app@a\"", true)]
    [InlineData("/", true)] // the login of the operating system
    public void A_user_with_a_password_is_refused(string user, bool allowed)
    {
        var form = ConnectionForm.FromProfile(TestApp.Profile("ERP"), App.Connections.Environments);
        form.User = user;

        Assert.Equal(allowed, !form.ToProfile().Errors.ContainsKey(ConnectionField.User));
    }

    private IRenderedComponent<ConnectionDialog> Dialog(ConnectionProfile profile)
    {
        Services.AddSingleton(Substitute.For<IFileOpenService>());
        Services.AddSingleton(Substitute.For<IConnectionTester>());
        return Render<ConnectionDialog>(p => p.AddCascadingValue(App.Shell).Add(d => d.Request, new ConnectionDialogRequest(ConnectionDialogMode.Edit, profile)));
    }
}
