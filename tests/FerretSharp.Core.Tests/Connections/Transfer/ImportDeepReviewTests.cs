using System.IO.Compression;
using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Connections.Transfer;
using static FerretSharp.Core.Tests.Connections.Transfer.ImportSamples;

namespace FerretSharp.Core.Tests.Connections.Transfer;

/// <summary>The findings of the deep review 3.84.0 outside-input (OI), each pinned by a test.</summary>
public class ImportDeepReviewTests
{
    private static readonly ConnectionProfile Saved = new(
        Guid.NewGuid(), "ERP", ConnectionKind.Test, new HostPortAddress("db01", 1521, "ERP", null), "erp_app", "ERP", ReadOnly: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionImportPlan PlanOf(ConnectionProfile colleague, params ConnectionProfile[] existing) =>
        new(ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague with { Id = Guid.NewGuid() }], includeLocalPaths: true)), Ct), existing);

    /// <summary>OI4: a colleague's default schema replaced the own one; one the saved connection has not is filled in.</summary>
    [Theory]
    [InlineData("ERP", "ERP")]
    [InlineData(null, "ERP_TEST")]
    public void Overwriting_keeps_the_own_default_schema(string? own, string expected)
    {
        var plan = PlanOf(Saved with { DefaultSchema = "ERP_TEST" }, Saved with { DefaultSchema = own });
        Assert.Single(plan.Rows).Selected = true;

        Assert.Equal(expected, Assert.Single(plan.Build()).DefaultSchema);
    }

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

    /// <summary>OI6: one value that is no text (a lone surrogate) cost the whole file.</summary>
    [Fact]
    public void A_value_that_is_no_text_costs_only_itself()
    {
        const string File = """
            { "connections": [
              { "info": { "OracleConnectionType": "BASIC", "hostname": "db01", "serviceName": "S", "user": "\ud800" }, "name": "A" },
              { "info": { "OracleConnectionType": "BASIC", "hostname": "db02", "serviceName": "S", "user": "b" }, "name": "B" } ] }
            """;

        var file = ConnectionImportReader.Read(Utf8(File), Ct);

        Assert.Equal(["", "b"], file.Candidates.Select(c => c.Profile!.User));
    }

    /// <summary>OI6: a file saved as ANSI (Windows-1252) was refused as a whole for one umlaut.</summary>
    [Fact]
    public void A_file_saved_as_ANSI_is_read()
    {
        var ansi = Encoding.Latin1.GetBytes("""{ "connections": [ { "info": { "hostname": "db01", "serviceName": "S", "user": "u" }, "name": "Kasse Süd" } ] }""");

        Assert.Equal("Kasse Süd", Assert.Single(ConnectionImportReader.Read(ansi, Ct).Candidates).Name);
    }

    /// <summary>OI6: a user that is no text threw instead of leaving the users empty.</summary>
    [Fact]
    public void Credentials_with_a_user_that_is_no_text_leave_the_users_empty() =>
        Assert.Empty(DbeaverCredentials.ReadUsers(DbeaverCredentialsFile("""{"a":{"#connection":{"user":"\ud800"}}}""")));

    /// <summary>OI6: the version as text threw an InvalidOperationException; it is read, and a newer one still refused.</summary>
    [Fact]
    public void A_version_that_is_text_is_read_like_the_number()
    {
        static ImportFile Read(string version) => ConnectionImportReader.Read(
            Utf8($$"""{ "format": "ferretsharp-connections", "version": {{version}}, "connections": [] }"""), Ct);

        Assert.Empty(Read("\"1\"").Candidates);
        Assert.Contains("Format 99", Assert.Throws<ConnectionImportException>(() => Read("\"99\"")).Message, StringComparison.Ordinal);
    }

    /// <summary>OI6: one damaged project of an installation kept the connections of all others out.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{ broken")]
    [InlineData("{}")]
    public async Task A_damaged_project_does_not_keep_the_others_out(string damaged)
    {
        using var folder = new TestFolder();
        foreach (var (project, content) in new[] { ("General", DbeaverDataSources), ("Alt", damaged) })
        {
            var dbeaver = Directory.CreateDirectory(folder.Combine(ConnectionInstallations.DbeaverWorkspace, project, ".dbeaver")).FullName;
            await File.WriteAllTextAsync(Path.Combine(dbeaver, "data-sources.json"), content, Ct);
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (project, content) in new[] { ("Alt", damaged), ("General", DbeaverDataSources) })
            {
                using var stream = zip.CreateEntry($"projects/{project}/.dbeaver/data-sources.json").Open();
                stream.Write(Utf8(content));
            }
        }

        var installed = await ConnectionInstallations.ReadAsync(Assert.Single(ConnectionInstallations.Find(folder.Path)), Ct);
        var exported = ConnectionImportReader.Read(buffer.ToArray(), Ct);

        Assert.Equal((4, 4), (installed.Candidates.Count, exported.Candidates.Count));
        Assert.All([installed, exported], file => Assert.Equal("Alt", Assert.Single(file.Skipped!).Name));
    }

    /// <summary>
    /// Code review R23, 9: each damaged entry counted as 16 MB unpacked, so the fifth refused the file. What really unpacks to too
    /// much still does.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_damaged_entries_of_an_export_cost_only_themselves(bool tooLarge)
    {
        static string Entry(string project) => $"projects/{project}/.dbeaver/data-sources.json";
        var projects = Enumerable.Range(1, 6).Select(i => $"Alt{i}").ToList();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var project in projects.Append("General"))
            {
                using var stream = zip.CreateEntry(Entry(project)).Open();
                stream.Write(project == "General" ? Utf8(DbeaverDataSources) : tooLarge ? new byte[ImportLimits.MaxFileBytes] : Utf8("{ }"));
            }
        }

        var bytes = buffer.ToArray();
        foreach (var name in tooLarge ? [] : projects.Select(p => Utf8(Entry(p))))
        {
            bytes[bytes.AsSpan().IndexOf(name) + name.Length] = 0x07; // behind the local header: a kind of block deflate does not have
        }

        if (tooLarge)
        {
            Assert.Throws<ConnectionImportException>(() => ConnectionImportReader.Read(bytes, Ct));
            return;
        }

        var file = ConnectionImportReader.Read(bytes, Ct);

        Assert.Equal(4, file.Candidates.Count);
        Assert.Equal(projects, file.Skipped!.Select(s => s.Name));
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

    /// <summary>
    /// OI10, MG: <c>"clrProject": {}</c> refused the whole file with a null reference, and a path that is not taken over made
    /// its connection unsupported.
    /// </summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "projectFile": "C:\\x\\Erp.sln" }""")]
    public void A_path_that_is_not_taken_does_not_refuse_the_connection(string project)
    {
        var file = $$"""
            { "format": "ferretsharp-connections", "version": 1, "connections": [ { "name": "X", "kind": "dev",
              "address": { "type": "hostPort", "host": "h", "port": 1521, "serviceName": "S" }, "user": "u", "readOnly": false, "clrProject": {{project}} } ] }
            """;
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(file), Ct), []);

        Assert.True(Assert.Single(plan.Rows).CanImport);
        Assert.Null(Assert.Single(plan.Build()).ClrProject);

        plan.TakeLocalPaths = true;
        Assert.False(Assert.Single(plan.Rows).CanImport);
        plan.TakeLocalPaths = false;
        Assert.True(Assert.Single(plan.Rows).CanImport);
    }

    /// <summary>OI13: two users apart only in quotes were one, one user written both ways was two.</summary>
    [Theory]
    [InlineData("\"App_a\"", "\"APP_A\"", false)]
    [InlineData("app_a", "\"APP_A\"", true)]
    [InlineData("app_a", "APP_A", true)]
    public void A_duplicate_has_the_same_user_as_Oracle_sees_it(string existing, string imported, bool duplicate) =>
        Assert.Equal(duplicate, Assert.Single(PlanOf(Saved with { User = imported }, Saved with { User = existing }).Rows).Duplicate is not null);
}
