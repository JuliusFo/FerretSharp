using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

public sealed class ConnectionProfileTests
{
    /// <summary>R5b: the rule that keeps values of Prod out of log, history and error dialogs, in one place.</summary>
    [Theory]
    [InlineData("prod", true)]
    [InlineData("test", false)]
    [InlineData("dev", false)]
    [InlineData("other", false)]
    public void Only_prod_masks_values(string kind, bool masks) =>
        Assert.Equal(masks, (TestProfiles.HostPort() with { Kind = ConnectionKind.FromId(kind) }).MasksValues);

    /// <summary>WP-51: the connection's audit template is a path of this computer – an export leaves it out unless asked.</summary>
    [Fact]
    public void The_audit_template_is_a_local_path()
    {
        var profile = TestProfiles.HostPort() with { AuditTemplatePath = @"C:\repo\audit.sql" };

        Assert.Contains(@"C:\repo\audit.sql", profile.LocalPaths());
        Assert.Null(profile.WithoutLocalPaths().AuditTemplatePath);
    }

    /// <summary>
    /// WP-103: open sessions keep the protection they were made with – another environment or another production flag needs a
    /// new connection; a new name or color of the environment applies at once.
    /// </summary>
    [Theory]
    [InlineData("flag", true)]
    [InlineData("kind", true)]
    [InlineData("name", false)]
    public void A_session_differs_when_environment_or_production_change_not_with_the_name(string change, bool differs)
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", Color: 3);
        var open = TestProfiles.HostPort().InEnvironment(staging);

        var saved = change switch
        {
            "flag" => open.InEnvironment(staging with { IsProduction = true }),
            "kind" => open.InEnvironment(ConnectionEnvironments.BuiltIn(ConnectionKind.Test)),
            _ => open.InEnvironment(staging with { Name = "Abnahme", Color = 5 }),
        };

        Assert.Equal(differs, open.SessionDiffers(saved));
    }
}
