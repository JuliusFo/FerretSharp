using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.Core.Connections;
using FerretSharp.Testing;
using NSubstitute;
using System.IO.Compression;
using System.Text;
using static FerretSharp.Core.Tests.Connections.Transfer.ImportSamples;

namespace FerretSharp.Core.Tests.Connections.Transfer;

/// <summary>Values of another person's file: refused where they are not what they look like, shown in the preview, never with a password (WP-35 and its reviews).</summary>
public class ImportValuesTests
{
    private static readonly ConnectionProfile Saved = new(
        Guid.NewGuid(), "ERP", ConnectionKind.Test, new HostPortAddress("db01", 1521, "ERP", null), "erp_app", "ERP", ReadOnly: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionImportPlan PlanOf(ConnectionProfile colleague, params ConnectionProfile[] existing) =>
        new(ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague with { Id = Guid.NewGuid() }], includeLocalPaths: true)), Ct), existing);

    /// <summary>
    /// OI5: a user with a character nobody sees looked like the saved one and was new; one that turns the direction changes what
    /// the password prompt shows as target; <c>user/password</c> would go to connections.json. What Oracle allows stays.
    /// </summary>
    [Theory]
    [InlineData("APP_A\u200B", false)]
    [InlineData("APP\u202EA", false)]
    [InlineData("APP_A\u3164", false)] // a letter to Unicode (code review R23, 3)
    [InlineData("APP_A\u2800", false)]
    [InlineData("APP_A\uFE0F", false)]
    [InlineData("scott/tiger", false)]
    [InlineData("app_a@db01", false)]
    [InlineData("app_a[client]", true)]
    [InlineData("\"App/a@b\"", true)]
    [InlineData("OPS$APP#1", true)]
    [InlineData(" app_a ", true)]
    public void A_user_that_is_not_what_it_looks_like_is_refused(string user, bool accepted)
    {
        var row = Assert.Single(PlanOf(Saved with { User = user }).Rows);

        Assert.Equal(accepted, row.CanImport);
        Assert.Equal(accepted, row.Unsupported is null);
        Assert.DoesNotContain("tiger", row.User + row.Unsupported, StringComparison.Ordinal);
        Assert.True(VisibleText.IsClean(row.User));
        if (accepted)
        {
            Assert.Equal(user.Trim(), row.User);
        }
    }

    [Theory]
    [InlineData("ERP\u202E", null)]
    [InlineData("ERP\u3164", null)]
    [InlineData("db01\u3164", "ERP")]
    [InlineData("db01", "ERP\u3164")]
    public void An_address_with_invisible_characters_is_refused(string aliasOrHost, string? service)
    {
        OracleAddress address = service is null ? new TnsAliasAddress(aliasOrHost, null) : new HostPortAddress(aliasOrHost, 1521, service, null);

        var row = Assert.Single(PlanOf(Saved with { Address = address }).Rows);

        Assert.False(row.CanImport);
        Assert.True(VisibleText.IsClean(row.Candidate.Address));
    }

    /// <summary>Code review R23, 3: what the preview shows is saved, an emoji included.</summary>
    [Fact]
    public void A_name_with_an_emoji_is_shown_and_saved_as_it_is()
    {
        var plan = PlanOf(Saved with { Name = "❤\uFE0F ERP\u3164", Group = "❤\uFE0F", User = "erp" });

        Assert.Equal("❤\uFE0F ERP", Assert.Single(plan.Rows).Candidate.Name);
        Assert.Equal(("❤\uFE0F ERP", "❤\uFE0F"), Assert.Single(plan.Build()) is var saved ? (saved.Name, saved.Group) : default);
    }

    /// <summary>OI5: the same for a user typed in the preview, where the file has none.</summary>
    [Theory]
    [InlineData("scott/tiger")]
    [InlineData("APP\u200BA")]
    public void A_typed_user_that_is_not_what_it_looks_like_blocks_the_import(string user)
    {
        var plan = PlanOf(Saved with { User = "" });
        var row = Assert.Single(plan.Rows);

        row.User = user;

        Assert.True(row.CanImport); // typed again, not lost
        Assert.StartsWith("ERP: ", plan.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("tiger", plan.Problem, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(plan.Build);
    }

    /// <summary>OI5: what the preview shows of a path is what is taken over.</summary>
    [Fact]
    public void A_path_with_invisible_characters_is_not_taken()
    {
        var plan = PlanOf(Saved with { ClrProject = new ClrProjectLink("C:\\Dev\\\u202EErp.csproj") });
        var row = Assert.Single(plan.Rows);

        Assert.True(row.CanImport);
        plan.TakeLocalPaths = true;

        Assert.False(row.CanImport);
        Assert.True(plan.HasLocalPaths); // the choice can be taken back
    }

    /// <summary>Code review R23, 10: the DbContext of a project went into connections.json at any length, and the preview did not name it.</summary>
    [Theory]
    [InlineData("Shop.ShopContext", true)]
    [InlineData(null, true)]
    [InlineData("Shop.ShopContext\u3164", false)]
    [InlineData("long", false)]
    public void The_DbContext_is_shown_and_judged_with_its_project(string? context, bool accepted)
    {
        context = context == "long" ? new string('x', 100_000) : context;
        var plan = PlanOf(Saved with { User = "erp", ClrProject = new ClrProjectLink("C:\\Dev\\Shop.csproj", "Release", context) });
        var row = Assert.Single(plan.Rows);

        Assert.True(row.CanImport); // left out with its project
        Assert.InRange(Assert.Single(row.ShownPaths).Length, 1, 400);
        Assert.True(VisibleText.IsClean(row.ShownPaths[0]));

        plan.TakeLocalPaths = true;

        Assert.Equal(accepted, row.CanImport);
        if (accepted)
        {
            Assert.Equal($"C:\\Dev\\Shop.csproj (Release{(context is null ? "" : ", " + context)})", row.ShownPaths[0]);
        }
    }

    /// <summary>OI8: only the number of connections was limited – a name of megabytes went to the page and into every start.</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("user")]
    [InlineData("group")]
    [InlineData("alias")]
    [InlineData("schema")]
    public void A_value_longer_than_anyone_needs_is_refused_and_not_shown(string field)
    {
        var huge = new string('x', 100_000);
        var row = Assert.Single(PlanOf(field switch
        {
            "name" => Saved with { Name = huge },
            "user" => Saved with { User = huge },
            "group" => Saved with { Group = huge },
            "alias" => Saved with { Address = new TnsAliasAddress(huge, null) },
            _ => Saved with { DefaultSchema = huge },
        }).Rows);

        Assert.False(row.CanImport);
        Assert.InRange(row.Candidate.Name.Length + row.Candidate.Address.Length + row.User.Length + (row.Candidate.Profile?.Group?.Length ?? 0), 1, 2_000);
    }

    [Fact]
    public void Values_FerretSharp_does_not_accept_show_in_the_preview_instead_of_failing_the_save()
    {
        const string File = """
            { "connections": [ { "info": { "OracleConnectionType": "BASIC", "hostname": "db01", "port": "99999", "serviceName": "S", "user": "u" }, "name": "Falscher Port" } ] }
            """;
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(File), Ct), []);
        var row = Assert.Single(plan.Rows);

        Assert.False(row.CanImport);
        Assert.False(row.Selected);
        Assert.Equal("Port muss zwischen 1 und 65535 liegen.", row.Unsupported);
    }

    /// <summary>OI9: the preview showed the credentials of a URL with a blank before it, and what stands behind the address.</summary>
    [Theory]
    [InlineData(" jdbc:oracle:thin:scott/tiger@REPDB", "jdbc:oracle:thin:@REPDB")]
    [InlineData("jdbc:oracle:thin:@//db01/S?password=tiger", "jdbc:oracle:thin:@//db01/S")]
    [InlineData("jdbc:oracle:thin:@//db01/S?password=a@tiger", "jdbc:oracle:thin:@…")]
    [InlineData("jdbc:oracle:thin:scott/ti?ger@//db01/S", "jdbc:oracle:thin:@…")]
    [InlineData("jdbc:oracle:scott/tiger@REPDB", "jdbc:oracle:@REPDB")]
    [InlineData("jdbc:oracle:scott/ti:ger@REPDB", "jdbc:oracle:@REPDB")]
    [InlineData("scott/tiger@REPDB", "@REPDB")]
    [InlineData("jdbc:oracle:thin:scott/tiger", "jdbc:oracle:thin:…")] // from here on: code review R23, 8
    [InlineData("jdbc:oracle:thin:scott/tiger//db01:1521/S", "jdbc:oracle:thin:…")]
    [InlineData("jdbc:oracle:thin:@db01:1521/S;user=scott;password=tiger", "jdbc:oracle:thin:@db01:1521/S")]
    [InlineData("jdbc:oracle:thin:@db01:1521/S&password=tiger", "jdbc:oracle:thin:@db01:1521/S")]
    [InlineData("jdbc:oracle:thin:@db01:1521/S;password=ti@ger", "jdbc:oracle:thin:@…")]
    [InlineData("jdbc:oracle:thin:@db01:1521/S password=tiger", "jdbc:oracle:thin:@…")]
    [InlineData("jdbc:oracle:thin:scott/ti@ger@REPDB", "jdbc:oracle:thin:@…")] // REPDB may as well be the password's end
    [InlineData("jdbc:oracle:thin:@(DESCRIPTION=(ADDRESS=(HOST=db01))(PASSWORD=tiger))", "jdbc:oracle:thin:@…")]
    [InlineData("jdbc:oracle:thin:@(DESCRIPTION = (ADDRESS = (HOST = [fe80::1])(PORT = 1521)))", "jdbc:oracle:thin:@(DESCRIPTION = (ADDRESS = (HOST = [fe80::1])(PORT = 1521)))")]
    [InlineData("jdbc:oracle:thin:@db01:1521:ERP", "jdbc:oracle:thin:@db01:1521:ERP")]
    [InlineData("jdbc:oracle:thin:@tcps://db01:2484/S?wallet_location=x", "jdbc:oracle:thin:@tcps://db01:2484/S")]
    [InlineData("jdbc:postgresql://scott:tiger@web:5432/shop", "jdbc:postgresql:@web:5432/shop")]
    [InlineData("jdbc:sqlserver://web;password=tiger", "jdbc:sqlserver://web")]
    [InlineData("tiger", "…")]
    public void A_shown_URL_never_has_a_password(string url, string shown) => Assert.Equal(shown, JdbcUrl.ForDisplay(url));

    [Fact]
    public void Credentials_in_a_JDBC_URL_are_never_shown()
    {
        const string File = """
            { "connections": [
              { "info": { "OracleConnectionType": "TNS", "customUrl": "jdbc:oracle:thin:scott/tiger@REPDB", "user": "scott" }, "name": "TNS" },
              { "info": { "OracleConnectionType": "CUSTOM", "customUrl": "jdbc:oracle:thin:scott/tiger@(DESCRIPTION=(ADDRESS=(HOST=db01)))", "user": "scott" }, "name": "Descriptor" } ] }
            """;

        var file = ConnectionImportReader.Read(Utf8(File), Ct);

        Assert.Equal("TNS: REPDB", file.Named("TNS").Address);
        Assert.Equal("jdbc:oracle:thin:@(DESCRIPTION=(ADDRESS=(HOST=db01)))", file.Named("Descriptor").Address);
        Assert.All(file.Candidates, c => Assert.DoesNotContain("tiger", c.Address));
        Assert.Equal("jdbc:oracle:thin:@//db01:1521/S", JdbcUrl.ForDisplay("jdbc:oracle:thin:a/b@//db01:1521/S"));
        Assert.Equal("jdbc:mysql://web", JdbcUrl.ForDisplay("jdbc:mysql://web"));
        Assert.Equal("jdbc:oracle:thin:@//db01:1521/S", JdbcUrl.ForDisplay("jdbc:oracle:thin:scott/p@ss@//db01:1521/S")); // A42
        Assert.Equal("jdbc:oracle:oci:@REPDB", JdbcUrl.ForDisplay("jdbc:oracle:oci:scott/tiger@REPDB"));
    }

    [Fact]
    public async Task The_connection_dialog_sees_only_saved_passwords()
    {
        var manager = new ConnectionManager(Substitute.For<IConnectionStore>(), new InMemorySecretStore());
        var profile = TestProfiles.HostPort();
        await manager.SaveAsync(profile, null, Ct);

        manager.SetPassword(profile.Id, "nur-jetzt", remember: false);

        Assert.Equal("nur-jetzt", manager.GetPassword(profile.Id));
        Assert.Null(manager.GetStoredPassword(profile.Id));
    }
}
