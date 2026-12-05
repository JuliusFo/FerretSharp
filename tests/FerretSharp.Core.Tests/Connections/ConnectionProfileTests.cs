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
    /// WP-103: open sessions keep the protection they were made with – another environment or taking the production flag away
    /// needs a new connection; setting the flag applies at once (review WP-103), as do a new name or color of the environment.
    /// </summary>
    [Theory]
    [InlineData("flag set", true, true)]
    [InlineData("flag taken", true, false)]
    [InlineData("kind", true, false)]
    [InlineData("name", false, true)]
    public void A_session_takes_more_protection_and_the_name_at_once_less_protection_only_after_reconnecting(string change, bool differs, bool atOnce)
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", Color: 3);
        var open = TestProfiles.HostPort().InEnvironment(change == "flag taken" ? staging with { IsProduction = true } : staging);

        var saved = change switch
        {
            "flag set" => open.InEnvironment(staging with { IsProduction = true }),
            "flag taken" => open.InEnvironment(staging),
            "kind" => open.InEnvironment(ConnectionEnvironments.BuiltIn(ConnectionKind.Test)),
            _ => open.InEnvironment(staging with { Name = "Abnahme", Color = 5 }),
        };

        Assert.Equal((differs, atOnce), (open.SessionDiffers(saved), open.AppliesAtOnce(saved)));
    }
}
