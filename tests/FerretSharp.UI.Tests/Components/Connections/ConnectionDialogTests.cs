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

    /// <summary>
    /// The chosen environment lost its production flag in another window (review of the last fixes, C2). The dialog says so; if the
    /// click is faster than that, nothing is saved.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_environment_chosen_as_production_that_no_longer_is_does_not_pass_unnoticed(bool drawnAgain)
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct);
        await App.Connections.SaveAsync(Erp, "pw", Ct);
        var dialog = Dialog(Erp);
        await dialog.FindAll("button.seg").First(b => b.TextContent.Contains("Staging", StringComparison.Ordinal)).ClickAsync(new());
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging with { IsProduction = false }], Ct);

        if (drawnAgain)
        {
            dialog.Render(p => p.Add(d => d.Request, dialog.Instance.Request));
            Assert.Contains("Staging“ gilt nicht mehr als Produktion", dialog.Find(".test-result.error").TextContent, StringComparison.Ordinal);
        }

        await SaveAsync(dialog, name: "ERP neu");

        if (!drawnAgain)
        {
            await dialog.WaitForAssertionAsync(() => Assert.Contains("Ein anderes Fenster", dialog.Find(".test-result.error").TextContent, StringComparison.Ordinal));
        }

        await dialog.WaitForAssertionAsync(() => Assert.Equal(drawnAgain ? ("ERP neu", staging.Kind) : ("ERP", Erp.Kind), (Saved.Name, Saved.Kind)));
    }

    /// <summary>A new one has nothing to compare with; it went into the environment as if that still were production.</summary>
    [Fact]
    public async Task A_duplicate_does_not_go_unnoticed_into_an_environment_that_is_no_longer_production()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct);
        await App.Connections.SaveAsync(Erp with { Kind = staging.Kind }, "pw", Ct);
        var dialog = Dialog(Erp, ConnectionDialogMode.Duplicate);
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging with { IsProduction = false }], Ct);

        await SaveAsync(dialog, name: "ERP 2");

        await dialog.WaitForAssertionAsync(() => Assert.Contains("Staging“ gilt nicht mehr als Produktion", dialog.Find(".test-result.error").TextContent, StringComparison.Ordinal));
        Assert.Equal("ERP", Saved.Name);
        await dialog.Find("footer button.primary").ClickAsync(new());
        await dialog.WaitForAssertionAsync(() => Assert.Equal(2, App.Connections.Profiles.Count));
    }

    /// <summary>Told that its environment is no longer production, the user may make the connection writable: not refused once more.</summary>
    [Fact]
    public async Task After_the_notice_about_the_environment_the_protection_can_be_changed()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct);
        await App.Connections.SaveAsync(Erp with { Kind = staging.Kind, ReadOnly = true }, "pw", Ct);
        var dialog = Dialog(Erp);
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging with { IsProduction = false }], Ct);
        dialog.Render(p => p.Add(d => d.Request, dialog.Instance.Request));

        await ReadOnlyBox(dialog).ChangeAsync(new() { Value = false });
        await dialog.Find("footer button.primary").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.False(Saved.ReadOnly));
    }

    /// <summary>Typed for the user before, it is not stored for the one another window put there, and the dialog says it is gone.</summary>
    [Theory]
    [InlineData("APP_B", "alt")]
    [InlineData(null, "neu")]
    public async Task A_typed_password_stays_only_for_the_same_login(string? userThere, string stored)
    {
        await App.Connections.SaveAsync(Erp, "alt", Ct);
        var dialog = Dialog(Erp);
        await App.Connections.SaveAsync(Erp with { AgentAccess = AgentAccess.Off, AgentUi = false, User = userThere ?? Erp.User }, null, Ct);
        await dialog.Find("input[type=password]").InputAsync(new() { Value = "neu" });
        await ReadOnlyBox(dialog).ChangeAsync(new() { Value = true });

        await SaveAsync(dialog, name: "ERP");

        await dialog.WaitForAssertionAsync(() => Assert.NotNull(dialog.Find(".test-result.error")));
        Assert.Equal(userThere is not null, dialog.Find(".test-result.error").TextContent.Contains("Passwort", StringComparison.Ordinal));
        Assert.Equal("alt", App.Secrets.GetPassword(Erp.Id));

        await ReadOnlyBox(dialog).ChangeAsync(new() { Value = true });
        await dialog.Find("footer button.primary").ClickAsync(new());

        await dialog.WaitForAssertionAsync(() => Assert.True(Saved.ReadOnly));
        Assert.Equal(stored, App.Secrets.GetPassword(Erp.Id));
    }

    /// <summary>Handed the profile of an open session, which keeps its old settings until connected again, it showed those – and saving left the others.</summary>
    [Theory]
    [InlineData(ConnectionDialogMode.Edit)]
    [InlineData(ConnectionDialogMode.Duplicate)]
    [InlineData(ConnectionDialogMode.NewTemplate)]
    public async Task It_opens_with_the_connection_as_it_is_saved(ConnectionDialogMode mode)
    {
        await App.Connections.SaveAsync(Erp with { ReadOnly = true }, "pw", Ct);

        Assert.True(ReadOnlyBox(Dialog(Erp, mode)).HasAttribute("checked"));
    }

    private ConnectionProfile Saved => App.Connections.Profiles.Single();

    private static AngleSharp.Dom.IElement ReadOnlyBox(IRenderedComponent<ConnectionDialog> dialog) =>
        dialog.FindAll("label.check").First(l => l.TextContent.Contains("Schreibgeschützt", StringComparison.Ordinal)).QuerySelector("input")!;

    private static async Task SaveAsync(IRenderedComponent<ConnectionDialog> dialog, string name)
    {
        await dialog.Find("input.field").InputAsync(new() { Value = name });
        await dialog.Find("footer button.primary").ClickAsync(new());
    }

    private IRenderedComponent<ConnectionDialog> Dialog(ConnectionProfile profile, ConnectionDialogMode mode = ConnectionDialogMode.Edit)
    {
        Services.AddSingleton(Substitute.For<IFileOpenService>());
        Services.AddSingleton(Substitute.For<IConnectionTester>());
        return Render<ConnectionDialog>(p => p.AddCascadingValue(App.Shell).Add(d => d.Request, new ConnectionDialogRequest(mode, profile)));
    }
}
