using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.Core.Connections;
using FerretSharp.Testing;
using NSubstitute;
using System.IO.Compression;
using System.Text;
using static FerretSharp.Core.Tests.Connections.Transfer.ImportSamples;

namespace FerretSharp.Core.Tests.Connections.Transfer;

/// <summary>What an import takes over, and what of a saved connection it leaves: duplicates, protection, local paths (WP-35 and its reviews).</summary>
public class ImportOverwriteTests
{
    private static readonly ConnectionProfile Saved = new(
        Guid.NewGuid(), "ERP", ConnectionKind.Test, new HostPortAddress("db01", 1521, "ERP", null), "erp_app", "ERP", ReadOnly: false);

    /// <summary>erp-test of <see cref="ImportSamples.DbeaverDataSources"/>, saved already (as Prod, read-only, with own settings).</summary>
    private static readonly ConnectionProfile SavedProd = new(
        Guid.NewGuid(), "ERP (gespeichert)", ConnectionKind.Prod, new HostPortAddress("db-test.example.com", 1532, "ERPT.example.com", null),
        "erp_app", "ERP", true, "Eigene", new ClrProjectLink(@"C:\mein\Erp.Data.csproj"), @"C:\mein\sql", "erp-prod");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionImportPlan PlanOf(ConnectionProfile colleague, params ConnectionProfile[] existing) =>
        new(ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague with { Id = Guid.NewGuid() }], includeLocalPaths: true)), Ct), existing);

    [Fact]
    public void Select_all_leaves_out_duplicates_and_repeats_none_clears_everything()
    {
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(DbeaverExport("General", "Werk Süd"), Ct), [SavedProd]);
        foreach (var row in plan.Rows.Where(r => r.UserMissing))
        {
            row.User = "app";
        }

        plan.SelectAll(true);

        Assert.All(plan.Rows.Where(r => r.Duplicate is not null || r.SameAsEarlier is not null), r => Assert.False(r.Selected));
        Assert.Equal(2, plan.SelectedRows.Count()); // erp-live and kasse of the first project; the second repeats them
        plan.SelectAll(false);
        Assert.Empty(plan.SelectedRows);
    }

    [Fact]
    public void A_typed_user_that_makes_a_row_a_duplicate_deselects_it()
    {
        var existing = SavedProd with { Address = new HostPortAddress("kasse-db", 1522, "KQS", null), User = "kasse" };
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(DbeaverDataSources), Ct), [existing]);
        var kasse = plan.Rows.Single(r => r.Candidate.Name == "kasse");
        Assert.True(kasse.Selected);

        kasse.User = "KASSE";

        Assert.Same(existing, kasse.Duplicate);
        Assert.False(kasse.Selected);
    }

    /// <summary>OI13: two users apart only in quotes were one, one user written both ways was two.</summary>
    [Theory]
    [InlineData("\"App_a\"", "\"APP_A\"", false)]
    [InlineData("app_a", "\"APP_A\"", true)]
    [InlineData("app_a", "APP_A", true)]
    public void A_duplicate_has_the_same_user_as_Oracle_sees_it(string existing, string imported, bool duplicate) =>
        Assert.Equal(duplicate, Assert.Single(PlanOf(Saved with { User = imported }, Saved with { User = existing }).Rows).Duplicate is not null);

    [Fact]
    public void Two_rows_overwriting_the_same_connection_block_the_import()
    {
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(DbeaverExport("General", "Werk Süd"), Ct), [SavedProd]);
        var both = plan.Rows.Where(r => r.Candidate.Name == "erp-test").ToList();
        plan.SelectAll(false);
        both.ForEach(r => r.Selected = true);

        Assert.Equal("„erp-test“ und „erp-test“ würden beide „ERP (gespeichert)“ überschreiben – eine abwählen oder als Kopie anlegen.", plan.Problem);
        Assert.Throws<InvalidOperationException>(() => plan.Build());

        both[1].Action = DuplicateAction.Copy;
        Assert.Null(plan.Problem);
        Assert.Equal(2, plan.Build().Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public async Task Saving_the_same_id_twice_is_refused()
    {
        var manager = new ConnectionManager(Substitute.For<IConnectionStore>(), new InMemorySecretStore());
        var profile = TestProfiles.HostPort();

        var error = await Assert.ThrowsAsync<ArgumentException>(() => manager.SaveManyAsync([profile, profile with { Name = "Zwei" }], Ct));

        Assert.DoesNotContain("Parameter", error.Message);
        Assert.Empty(manager.Profiles);
    }

    [Fact]
    public void Overwriting_never_loosens_protection_and_keeps_schema_and_local_settings()
    {
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(DbeaverDataSources), Ct), [SavedProd]);
        var row = plan.Rows.Single(r => r.Candidate.Name == "erp-test");
        plan.SelectAll(false);
        row.User = "erp_app"; // now a duplicate of the saved one …
        row.Selected = true; // … picked on purpose

        Assert.Equal(ConnectionKind.Prod, row.Kind); // DBeaver says dev, but the saved one is Prod (review 3.31.0, A5) …
        Assert.False(row.KindGuessed);
        Assert.True(row.ReadOnly); // … and read-only

        var saved = Assert.Single(plan.Build());
        Assert.Equal(SavedProd.Id, saved.Id);
        Assert.True(saved.ReadOnly);
        Assert.Equal(ConnectionKind.Prod, saved.Kind);
        Assert.Equal("ERP", saved.DefaultSchema);
        Assert.Equal(SavedProd.ClrProject, saved.ClrProject);
        Assert.Equal(SavedProd.ScriptFolder, saved.ScriptFolder);
        Assert.Equal("erp-prod", saved.AppEnvironment);

        row.Action = DuplicateAction.Copy; // a copy is a connection of its own: Dev as DBeaver says
        Assert.Equal(ConnectionKind.Dev, row.Kind);
        Assert.False(row.ReadOnly);
    }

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

    /// <summary>Review 3.31.0, A5: overwriting made a saved Prod connection Dev – only "read-only" was kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // unlocked by the user: that was for Prod, not for what the import makes of it
    public void Overwriting_a_prod_connection_changes_its_kind_only_when_picked_on_purpose(bool readOnly)
    {
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(DbeaverDataSources), Ct), [SavedProd with { ReadOnly = readOnly }]);
        var row = plan.Rows.Single(r => r.Candidate.Name == "erp-test");
        plan.SelectAll(false);
        row.User = "erp_app";
        row.Selected = true;

        row.SetKind(ConnectionKind.Test);

        Assert.Equal(ConnectionKind.Test, row.Kind);
        Assert.True(row.ReadOnly); // still never loosened
        Assert.Equal(ConnectionKind.Test, Assert.Single(plan.Build()).Kind);
    }

    [Fact]
    public void A_guessed_kind_can_be_confirmed_as_it_is()
    {
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(Utf8(SqlDeveloperExport), Ct), []);
        var row = Assert.Single(plan.Rows);

        row.SetKind(row.Kind);

        Assert.False(row.KindGuessed);
        Assert.False(row.ReadOnly);
    }

    /// <summary>Review 3.31.0, A4: an import took the C# project, script folder and TNS_ADMIN of the source's computer unseen.</summary>
    [Fact]
    public void Local_paths_are_taken_only_when_asked_for()
    {
        var colleague = SavedProd with
        {
            Id = Guid.NewGuid(), Name = "Neu", Address = new TnsAliasAddress("ERP_NEU", @"\\server\tns"),
            ClrProject = new ClrProjectLink(@"\\server\share\Erp.Data.csproj"), ScriptFolder = @"D:\kollege\sql",
        };
        var file = Utf8(FerretSharpConnections.Export([colleague], includeLocalPaths: true));
        var plan = new ConnectionImportPlan(ConnectionImportReader.Read(file, Ct), []);
        var row = Assert.Single(plan.Rows);

        Assert.True(plan.HasLocalPaths);
        Assert.Equal([@"\\server\share\Erp.Data.csproj", @"D:\kollege\sql", @"\\server\tns"], row.LocalPaths);
        var plain = Assert.Single(plan.Build());
        Assert.Null(plain.ClrProject);
        Assert.Null(plain.ScriptFolder);
        Assert.Equal(new TnsAliasAddress("ERP_NEU", null), plain.Address);

        plan.TakeLocalPaths = true; // moving one's own connections
        var moved = Assert.Single(plan.Build());
        Assert.Equal(colleague.ClrProject, moved.ClrProject);
        Assert.Equal(colleague.Address, moved.Address);
    }

    [Fact]
    public void An_export_without_local_paths_leaves_out_tns_admin_too_an_overwrite_keeps_the_own()
    {
        var own = SavedProd with { Address = new TnsAliasAddress("ERP", @"C:\oracle\network\admin") };
        var exported = FerretSharpConnections.Export([own with { Id = Guid.NewGuid() }], includeLocalPaths: false);
        Assert.DoesNotContain("network", exported, StringComparison.Ordinal);

        var colleague = own with { Id = Guid.NewGuid(), Address = new TnsAliasAddress("ERP", @"\\server\tns") };
        var plan = new ConnectionImportPlan(
            ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague], includeLocalPaths: true)), Ct), [own]);
        Assert.Single(plan.Rows).Selected = true;
        plan.TakeLocalPaths = true;

        Assert.Equal(own.Address, Assert.Single(plan.Build()).Address);
    }

    /// <summary>
    /// Review 3.44.0, A30: an overwritten TNS connection without a TNS_ADMIN of its own (the environment's) took the one of
    /// the file – a tnsnames.ora on a foreign share would have sent the saved password to another listener.
    /// </summary>
    [Fact]
    public void An_overwrite_keeps_the_environment_s_tns_admin_too()
    {
        var own = SavedProd with { Address = new TnsAliasAddress("ERP", null) };
        var colleague = own with { Id = Guid.NewGuid(), Address = new TnsAliasAddress("ERP", @"\\fremd\tns") };
        var plan = new ConnectionImportPlan(
            ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague], includeLocalPaths: true)), Ct), [own]);
        Assert.Single(plan.Rows).Selected = true;
        plan.TakeLocalPaths = true;

        var saved = Assert.Single(plan.Build());

        Assert.Equal(own.Id, saved.Id);
        Assert.Equal(new TnsAliasAddress("ERP", null), saved.Address);
    }

    [Fact]
    public void Local_paths_of_another_computer_do_not_replace_the_own_ones()
    {
        var colleague = SavedProd with
        {
            Id = Guid.NewGuid(), ClrProject = new ClrProjectLink(@"D:\kollege\Erp.Data.csproj"), ScriptFolder = @"D:\kollege\sql",
            AuditTemplatePath = @"D:\kollege\audit.json",
        };
        var own = SavedProd with { AuditTemplatePath = @"C:\mein\audit.json" };
        var plan = new ConnectionImportPlan(
            ConnectionImportReader.Read(Utf8(FerretSharpConnections.Export([colleague], includeLocalPaths: true)), Ct), [own]) { TakeLocalPaths = true };
        Assert.Single(plan.Rows).Selected = true;

        var saved = Assert.Single(plan.Build());

        Assert.Equal(@"C:\mein\Erp.Data.csproj", saved.ClrProject!.ProjectFile);
        Assert.Equal(@"C:\mein\sql", saved.ScriptFolder);
        Assert.Equal(@"C:\mein\audit.json", saved.AuditTemplatePath);
    }

    /// <summary>
    /// WP-64: the C# model is one setting – a project or a model file. An own one stays as a whole (never project and file
    /// at once); without one, the imported model file comes along like a project path.
    /// </summary>
    [Fact]
    public void An_own_C_sharp_model_stays_as_a_whole_and_an_imported_model_file_fills_in()
    {
        var colleague = SavedProd with { Id = Guid.NewGuid(), ClrProject = null, ClrModelFile = @"\\server\modelle\Erp.Data.ferretmodel.json" };
        var file = Utf8(FerretSharpConnections.Export([colleague], includeLocalPaths: true));

        var kept = new ConnectionImportPlan(ConnectionImportReader.Read(file, Ct), [SavedProd]) { TakeLocalPaths = true };
        Assert.Single(kept.Rows).Selected = true;
        var own = Assert.Single(kept.Build());
        Assert.Equal((SavedProd.ClrProject, null), (own.ClrProject, own.ClrModelFile));

        var without = new ConnectionImportPlan(ConnectionImportReader.Read(file, Ct), [SavedProd with { ClrProject = null }]) { TakeLocalPaths = true };
        Assert.Single(without.Rows).Selected = true;
        var filled = Assert.Single(without.Build());
        Assert.Equal((null, colleague.ClrModelFile), (filled.ClrProject, filled.ClrModelFile));
        Assert.Contains(colleague.ClrModelFile, colleague.LocalPaths());
        Assert.Null(colleague.WithoutLocalPaths().ClrModelFile);
    }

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
}
