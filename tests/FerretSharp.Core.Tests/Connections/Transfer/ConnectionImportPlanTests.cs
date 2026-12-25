using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Connections.Transfer;
using static FerretSharp.Core.Tests.Connections.Transfer.ImportSamples;

namespace FerretSharp.Core.Tests.Connections.Transfer;

public class ConnectionImportPlanTests
{
    private static readonly ConnectionProfile ExistingTest = new(
        Guid.NewGuid(), "Mein ERP-Test", ConnectionKind.Test, new HostPortAddress("DB-TEST.example.com", 1532, "erpt.example.com", null),
        "ERP_APP", null, false, "Eigene", new ClrProjectLink(@"C:\src\Erp\Erp.Data.csproj"), @"C:\src\Erp\sql", AgentAccess: AgentAccess.Schema, AgentUi: true);

    [Fact]
    public void New_connections_start_selected_duplicates_and_unsupported_ones_do_not()
    {
        var plan = Plan(ReadContent(DbeaverExport("General")), ExistingTest);

        Assert.Equal(["erp-live", "kasse"], plan.SelectedRows.Select(r => r.Candidate.Name).Order());
        var duplicate = Row(plan, "erp-test");
        Assert.Same(ExistingTest, duplicate.Duplicate);
        Assert.False(duplicate.Selected);
        Assert.False(Row(plan, "reporting").CanImport);
    }

    [Fact]
    public void Guessed_kinds_stay_read_only_until_the_user_picks_one()
    {
        var plan = Plan(ReadContent(Utf8(SqlDeveloperExport)));
        var row = Assert.Single(plan.Rows);

        Assert.Equal(ConnectionKind.Test, row.Kind);
        Assert.True(row.KindGuessed);
        Assert.True(row.ReadOnly);

        row.SetKind(ConnectionKind.Dev);

        Assert.False(row.KindGuessed);
        Assert.False(row.ReadOnly);
        Assert.False(Assert.Single(plan.Build()).ReadOnly);
    }

    [Fact]
    public void Prod_is_always_read_only_and_so_is_what_the_source_marks_read_only()
    {
        var plan = Plan(ReadContent(Utf8(DbeaverDataSources)));
        var live = Row(plan, "erp-live");

        Assert.True(live.ReadOnly);
        live.SetKind(ConnectionKind.Dev);
        Assert.True(live.ReadOnly); // DBeaver marks it read-only

        var ferret = Plan(ReadContent(Utf8(FerretSharpConnections.Export(
            [new ConnectionProfile(Guid.NewGuid(), "P\u202E", ConnectionKind.Prod, new HostPortAddress("h", 1521, "S", null), "u", null, ReadOnly: false)],
            includeLocalPaths: false))));
        Assert.True(Assert.Single(ferret.Rows).ReadOnly);
        Assert.Equal("P", Assert.Single(ferret.File.Candidates).Profile!.Name); // review 3.83.0 windows, A31
    }

    [Fact]
    public void Missing_users_are_typed_in_and_block_the_import_until_then()
    {
        var plan = Plan(ReadContent(Utf8(DbeaverDataSources)));
        var kasse = Row(plan, "kasse");

        Assert.True(kasse.UserMissing);
        Assert.Equal("Bei 3 gewählten Verbindungen fehlt der Benutzer – in der Liste eintragen.", plan.Problem);
        Assert.Throws<InvalidOperationException>(() => plan.Build());

        foreach (var row in plan.SelectedRows)
        {
            row.User = " app ";
        }

        Assert.Null(plan.Problem);
        Assert.All(plan.Build(), p => Assert.Equal("app", p.User));
    }

    [Fact]
    public void Nothing_selected_is_a_problem()
    {
        var plan = Plan(ReadContent(Utf8(SqlDeveloperExport)));
        plan.Rows[0].Selected = false;

        Assert.Equal("Keine Verbindung ausgewählt.", plan.Problem);
    }

    [Fact]
    public void Group_from_the_source_wins_otherwise_the_default_group_or_none()
    {
        var plan = Plan(ReadContent(DbeaverExport("General", "Werk Süd")));
        Assert.Equal("DBeaver", plan.DefaultGroup);
        foreach (var row in plan.Rows)
        {
            row.Selected = row.CanImport && !row.UserMissing;
        }

        var groups = plan.Build().Where(p => p.Name == "erp-live").Select(p => p.Group).ToList();
        Assert.Equal(["DBeaver", "Werk Süd"], groups);

        plan.DefaultGroup = "  ";
        Assert.Equal([null, "Werk Süd"], plan.Build().Where(p => p.Name == "erp-live").Select(p => p.Group));
    }

    [Fact]
    public void Overwriting_a_duplicate_keeps_its_id_and_local_paths()
    {
        var plan = Plan(ReadContent(DbeaverExport("General")), ExistingTest);
        var row = Row(plan, "erp-test");
        Row(plan, "kasse").Selected = false; // no user in the file
        row.Selected = true;

        var saved = plan.Build().Single(p => p.Name == "erp-test");

        Assert.Equal(ExistingTest.Id, saved.Id);
        Assert.Equal(ExistingTest.ClrProject, saved.ClrProject);
        Assert.Equal(ExistingTest.ScriptFolder, saved.ScriptFolder);
        Assert.Equal((AgentAccess.Schema, true), (saved.AgentAccess, saved.AgentUi)); // released on this computer (WP-99)
        Assert.Equal("ERP", saved.Group);
        Assert.Equal(ConnectionKind.Dev, saved.Kind);
    }

    [Fact]
    public void Overwriting_keeps_the_existing_group_when_the_source_brings_none()
    {
        var existing = new ConnectionProfile(
            Guid.NewGuid(), "Alt", ConnectionKind.Test, new HostPortAddress("db-test.example.com", 1521, "ERPT.example.com", null),
            "erp_app", null, false, "Bestand");
        var plan = Plan(ReadContent(Utf8(SqlDeveloperExport)), existing);
        var row = Assert.Single(plan.Rows);
        row.Selected = true;

        var saved = Assert.Single(plan.Build());

        Assert.Equal(existing.Id, saved.Id);
        Assert.Equal("Bestand", saved.Group);
        Assert.Equal("ERP - Testsystem", saved.Name);

        row.Action = DuplicateAction.Copy;
        Assert.Equal("SQL Developer", Assert.Single(plan.Build()).Group);
    }

    [Fact]
    public void A_copy_of_a_duplicate_is_a_new_connection()
    {
        var plan = Plan(ReadContent(DbeaverExport("General")), ExistingTest);
        var row = Row(plan, "erp-test");
        Row(plan, "kasse").Selected = false; // no user in the file
        row.Selected = true;
        row.Action = DuplicateAction.Copy;

        var saved = plan.Build().Single(p => p.Name == "erp-test");

        Assert.NotEqual(ExistingTest.Id, saved.Id);
        Assert.Null(saved.ClrProject);
        Assert.Equal((AgentAccess.Off, false), (saved.AgentAccess, saved.AgentUi));
    }

    [Fact]
    public void Duplicates_need_the_same_address_and_user()
    {
        var a = new HostPortAddress("db01", 1521, "ERP", null);

        Assert.True(a.SameAs(new HostPortAddress(" DB01 ", 1521, "erp", "")));
        Assert.False(a.SameAs(new HostPortAddress("db01", 1522, "ERP", null)));
        Assert.False(a.SameAs(new HostPortAddress("db01", 1521, null, "ERP")));
        Assert.True(new TnsAliasAddress("erp", null).SameAs(new TnsAliasAddress("ERP", @"C:\tns")));
        Assert.False(a.SameAs(new TnsAliasAddress("ERP", null)));

        var plan = Plan(ReadContent(DbeaverExport("General")), ExistingTest with { User = "other" });
        Assert.Null(Row(plan, "erp-test").Duplicate);
    }

    [Fact]
    public void Export_leaves_out_local_paths_unless_asked_and_never_has_passwords()
    {
        var withoutPaths = FerretSharpConnections.Export([ExistingTest], includeLocalPaths: false);
        var withPaths = FerretSharpConnections.Export([ExistingTest], includeLocalPaths: true);

        Assert.Contains("\"format\": \"ferretsharp-connections\"", withoutPaths);
        Assert.DoesNotContain("Erp.Data.csproj", withoutPaths);
        Assert.DoesNotContain("scriptFolder", withoutPaths);
        Assert.Contains("Erp.Data.csproj", withPaths);
        Assert.DoesNotContain("password", withPaths, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Export_reads_back_with_new_ids()
    {
        var file = ReadContent(Utf8(FerretSharpConnections.Export([ExistingTest], includeLocalPaths: true)));

        Assert.Equal(ConnectionImportSource.FerretSharp, file.Source);
        var imported = Assert.Single(file.Candidates).Profile!;
        Assert.NotEqual(ExistingTest.Id, imported.Id);
        // A file never releases a connection for agents (WP-99): that is up to this computer – the export leaves it out
        // (review WP-99: it told which connections were released), the import sets it off for files of older versions.
        Assert.Equal(ExistingTest with { Id = imported.Id, AgentAccess = AgentAccess.Off, AgentUi = false }, imported);
        var older = file with { Candidates = [file.Candidates[0] with { Profile = imported with { AgentAccess = AgentAccess.Data, AgentUi = true } }] };
        Assert.Equal((AgentAccess.Off, false), Assert.Single(Plan(older).Build()) is var built ? (built.AgentAccess, built.AgentUi) : default);
    }

    [Fact]
    public void Another_installations_connections_json_is_read_too_but_not_one_from_a_newer_version()
    {
        const string ConnectionsJson = """
            { "version": 1, "connections": [ { "id": "3f1c3c55-2a3c-4c1f-9a51-0c1f8d6f0a11", "name": "Alt", "kind": "dev",
              "address": { "type": "tnsAlias", "alias": "ERP_DEV" }, "user": "app", "readOnly": false } ] }
            """;

        var file = ReadContent(Utf8(ConnectionsJson));
        var newer = Assert.Throws<ConnectionImportException>(() => ReadContent(Utf8(ConnectionsJson.Replace("\"version\": 1", "\"version\": 9"))));

        Assert.Equal(new TnsAliasAddress("ERP_DEV", null), Assert.Single(file.Candidates).Profile!.Address);
        Assert.Equal("Die Datei stammt aus einer neueren Version von FerretSharp (Format 9).", newer.Message);
    }

    /// <summary>
    /// WP-103: an export carries the own environments its connections use; a computer that does not know one takes it along,
    /// and its connections arrive read-only when the source defines it as production – an import never loosens protection.
    /// </summary>
    [Fact]
    public void An_own_production_environment_of_the_file_comes_along_and_keeps_its_connections_read_only()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);
        var source = ConnectionEnvironments.Default.With([staging, new ConnectionEnvironment(ConnectionKind.FromId("env-unused"), "Unused")]);
        var exported = FerretSharpConnections.Export(
            [new ConnectionProfile(Guid.NewGuid(), "S", staging.Kind, new HostPortAddress("h", 1521, "S", null), "u", null, ReadOnly: false)],
            includeLocalPaths: false, source);

        var plan = Plan(ReadContent(Utf8(exported)));
        var row = Assert.Single(plan.Rows);

        Assert.Contains("\"version\": 2", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("env-unused", exported, StringComparison.Ordinal);
        Assert.Equal(staging.Kind, row.Kind);
        Assert.True(row.ReadOnly);
        Assert.Equal([staging], plan.NewEnvironments);
        Assert.True(Assert.Single(plan.Build()).ReadOnly);
    }

    /// <summary>WP-103: the same id here without the flag keeps this computer's definition, but not less protection.</summary>
    [Fact]
    public void An_environment_known_here_keeps_its_definition_but_the_files_production_flag_still_protects()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", IsProduction: true);
        var exported = FerretSharpConnections.Export(
            [new ConnectionProfile(Guid.NewGuid(), "S", staging.Kind, new HostPortAddress("h", 1521, "S", null), "u", null, ReadOnly: false)],
            includeLocalPaths: false, ConnectionEnvironments.Default.With([staging]));
        var local = ConnectionEnvironments.Default.With([staging with { Name = "Abnahme", IsProduction = false }]);

        var plan = new ConnectionImportPlan(ReadContent(Utf8(exported)), [], local);

        Assert.Equal("Abnahme", plan.Environments.Of(staging.Kind).Name);
        Assert.Empty(plan.NewEnvironments);
        Assert.True(Assert.Single(plan.Rows).ReadOnly);
    }

    /// <summary>
    /// Review WP-103: a built-in environment this computer deleted comes back with a connection that uses it (a guess from the
    /// name, an export, which brings only the own ones) – a connection outside the list blocked the environments dialog.
    /// </summary>
    [Fact]
    public void A_deleted_built_in_environment_a_connection_uses_comes_back_with_the_import()
    {
        var withoutTest = ConnectionEnvironments.From(ConnectionEnvironments.Default.All.Where(e => e.Kind != ConnectionKind.Test));
        var guessed = new ConnectionProfile(Guid.NewGuid(), "ERP Test", ConnectionKind.Test, new HostPortAddress("h", 1521, "S", null), "u", null, ReadOnly: false);
        var file = new ImportFile(ConnectionImportSource.DBeaver, [new ImportCandidate("ERP Test", "h:1521/S", guessed, KindGuessed: true)]);

        var plan = new ConnectionImportPlan(file, [], withoutTest);

        Assert.Equal(ConnectionKind.Test, Assert.Single(plan.Rows).Kind);
        Assert.Equal([ConnectionEnvironments.BuiltIn(ConnectionKind.Test)], plan.NewEnvironments);
    }

    /// <summary>
    /// Review WP-103: two computers that both created "Staging" have two ids. The same name and flag is this computer's
    /// environment; with another flag the file's comes as its own under a numbered name – never one name twice. Two without a
    /// name stay apart (second review of WP-103: the name put in their place was the same).
    /// </summary>
    [Theory]
    [InlineData(true, "env-local", null, false)]
    [InlineData(false, "env-colleague", "staging (2)", false)]
    [InlineData(true, "env-colleague", "Umgebung ohne Namen (ague)", true)]
    public void An_unknown_environment_of_the_same_name_is_this_computers_when_the_flag_matches(bool production, string kind, string? added, bool nameless)
    {
        var local = ConnectionEnvironments.Default.With([new ConnectionEnvironment(ConnectionKind.FromId("env-local"), nameless ? null : "Staging", IsProduction: true)]);
        var colleague = new ConnectionEnvironment(ConnectionKind.FromId("env-colleague"), nameless ? null : "staging", Color: 4, IsProduction: production);
        var exported = FerretSharpConnections.Export(
            [new ConnectionProfile(Guid.NewGuid(), "S", colleague.Kind, new HostPortAddress("h", 1521, "S", null), "u", null, ReadOnly: false)],
            includeLocalPaths: false, ConnectionEnvironments.Default.With([colleague]));

        var plan = new ConnectionImportPlan(ReadContent(Utf8(exported)), [], local);

        Assert.Equal(ConnectionKind.FromId(kind), Assert.Single(plan.Rows).Kind);
        Assert.Equal(added, plan.NewEnvironments.SingleOrDefault()?.Name);
        Assert.Empty(ConnectionEnvironments.Problems(plan.Environments.All, []));
    }

    private static ConnectionImportPlan Plan(ImportFile file, params ConnectionProfile[] existing) => new(file, existing);

    private static ImportFile ReadContent(byte[] content) => ConnectionImportReader.Read(content, TestContext.Current.CancellationToken);

    private static ImportRow Row(ConnectionImportPlan plan, string name) => plan.Rows.Single(r => r.Candidate.Name == name);
}
