using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>The agent tools of WP-99: who may be reached, how names resolve, what the C# model adds, where lists stop.</summary>
public sealed class AgentToolboxTests
{
    private const string Owner = "APP";

    private static readonly TableSummary Kunden = new(Owner, "KUNDEN", TableKind.Table);
    private static readonly TableSummary Auftrag = new(Owner, "AUFTRAG", TableKind.Table);
    private static readonly TableSummary OtherKunden = new("OTHER", "KUNDEN", TableKind.Table, new SynonymInfo(SynonymInfo.PublicOwner, "KUNDEN"));
    private static readonly TableSummary ArtikelA = new("STOCK", "ARTIKEL", TableKind.Table, new SynonymInfo(Owner, "ARTIKEL"));
    private static readonly TableSummary ArtikelB = new("SHOP", "ARTIKEL", TableKind.Table, new SynonymInfo(SynonymInfo.PublicOwner, "ARTIKEL"));
    private static readonly PlSqlObjectSummary Package = new(Owner, "PKG_KUNDE", PlSqlKind.Package, "VALID", "VALID");

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();
    private readonly List<AgentConnection> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ColumnInfo Column(string name, string type, int position, int? length = null, bool nullable = false) =>
        new(name, type, length, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, nullable, false, null, position);

    private static readonly ColumnInfo[] KundenColumns =
        [Column("ID", "NUMBER", 1), Column("STATUS", "VARCHAR2", 2, 1), Column("NAME", "VARCHAR2", 3, 100, nullable: true)];

    private static ConnectionProfile Profile(string name, AgentAccess access, ConnectionKind? kind = null) =>
        new(Guid.NewGuid(), name, kind ?? ConnectionKind.Dev, new HostPortAddress("db", 1521, "APP", null), "app", null, false, AgentAccess: access);

    private AgentToolbox Box => new(new Connections(_open));

    private async Task<SchemaCache> SchemaAsync(params TableSummary[] more)
    {
        TableSummary[] all = [Kunden, Auftrag, OtherKunden, ArtikelA, ArtikelB, .. more];
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns(all.Where(t => t.Synonym is null).ToList());
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([.. all.Where(t => t.Synonym is not null)], []));
        _reader.GetPlSqlObjectsAsync(Owner, Arg.Any<CancellationToken>()).Returns([Package]);
        _reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(
        [
            new ForeignKeyInfo("FK_AUFTRAG_KUNDE", Auftrag.Ref, ["KUNDE_ID"], Kunden.Ref, ["ID"], FkSource.Declared) { Enforced = true },
        ]);
        _reader.GetPrimaryKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([new PrimaryKeyInfo(Kunden.Ref, ["ID"])]);
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>>
        {
            ["KUNDEN"] = KundenColumns,
            ["AUFTRAG"] = [Column("ID", "NUMBER", 1), Column("KUNDE_ID", "NUMBER", 2), Column("LIEFER_ID", "NUMBER", 3, nullable: true)],
        });
        _reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>())
            .Returns(call => new TableDetails(call.Arg<TableSummary>(), KundenColumns, ["ID"], [], false));
        _reader.GetObjectInfoAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>())
            .Returns(new ObjectInfo("VALID", null, null, "Customers", 4711, null, null, false, false));
        _reader.GetIndexesAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>())
            .Returns([new IndexInfo(Owner, "IX_KUNDEN_NAME", "NORMAL", false, "VALID", [new IndexColumn("NAME", false, true)], null, false, true)]);
        _reader.GetDdlAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>())
            .Returns(call => $"CREATE TABLE {call.Arg<TableSummary>().Owner}.{call.Arg<TableSummary>().Name}");
        var schema = new SchemaCache(_reader, Owner);
        await schema.LoadAsync(Ct);
        return schema;
    }

    /// <summary>Kunde on KUNDEN with an enum Status stored as a letter; a navigation Auftrag.Lieferkunde without constraint.</summary>
    private static async Task<ClrModelMapping> ModelAsync(SchemaCache schema)
    {
        PropertyExport Prop(string name, string column, string type, IReadOnlyList<ValueMapping>? values = null) =>
            new(name, type, false, false, column, null, values is null ? null : "EnumToString", null, false, values);
        var kunde = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Prop("Id", "ID", "int"), Prop("Status", "STATUS", "KundenStatus", [new("Aktiv", "1", "A"), new("Gesperrt", "2", "2", "Locked")]), Prop("Name", "NAME", "string")],
            ["Id"], [], "Kunden");
        var auftrag = new EntityExport("Shop.Auftrag", "Shop.Auftrag", false, null, "AUFTRAG", null, null, null,
            [Prop("Id", "ID", "int"), Prop("KundeId", "KUNDE_ID", "int"), Prop("LieferId", "LIEFER_ID", "int")],
            ["Id"], [new ForeignKeyExport(["LieferId"], "Shop.Kunde", ["Id"], "Lieferkunde", null, false)], "Auftraege");
        var firma = new EntityExport("Shop.Firma", "Shop.Firma", false, "Shop.Kunde", "KUNDEN", null, null, null, [Prop("Id", "ID", "int")], ["Id"], []);
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(4, "8.0.11", "Shop.AppDbContext", "options", null, [firma, kunde, auftrag]), schema, Ct);
        schema.SetForeignKeys(FkSource.ClrModel, mapping.ForeignKeys);
        return mapping;
    }

    private async Task<AgentConnection> OpenAsync(string name = "erp-dev", bool model = true, AgentAccess access = AgentAccess.Schema)
    {
        var schema = await SchemaAsync();
        var connection = new AgentConnection(Profile(name, access), schema, "19.0", model ? await ModelAsync(schema) : null, null, null);
        _open.Add(connection);
        return connection;
    }

    [Fact]
    public async Task Only_connections_open_and_released_reach_the_agent_and_a_closed_one_reads_like_an_unknown_one()
    {
        await OpenAsync("erp-dev");
        _open.Add(new AgentConnection(Profile("erp-prod", AgentAccess.Off, ConnectionKind.Prod), await SchemaAsync(), "19.0", null, null, null));

        var listed = Assert.Single(Box.ListConnections());
        Assert.Equal(("erp-dev", "Dev", Owner, true, (int?)3), (listed.Name, listed.Environment, listed.Schema, listed.Connected, listed.CSharpEntities));
        var off = Assert.Throws<AgentException>(() => Box.Resolve("erp-prod"));
        var unknown = Assert.Throws<AgentException>(() => Box.Resolve("nowhere"));
        Assert.Equal(unknown.Message.Replace("nowhere", "erp-prod", StringComparison.Ordinal), off.Message);
    }

    /// <summary>Review 3.75.0, C8: the id from list_connections reaches a released connection; a closed one by id reads like an unknown one too.</summary>
    [Fact]
    public async Task A_connection_is_reached_by_its_id_and_one_not_released_by_id_reads_like_an_unknown_one()
    {
        var dev = await OpenAsync("erp-dev");
        var prod = new AgentConnection(Profile("erp-prod", AgentAccess.Off, ConnectionKind.Prod), await SchemaAsync(), "19.0", null, null, null);
        _open.Add(prod);
        var nowhere = Guid.NewGuid().ToString();

        Assert.Same(dev, Box.Resolve($" {dev.Profile.Id} ").Connection);
        var off = Assert.Throws<AgentException>(() => Box.Resolve(prod.Profile.Id.ToString()));
        var unknown = Assert.Throws<AgentException>(() => Box.Resolve(nowhere));
        Assert.Equal(unknown.Message.Replace(nowhere, prod.Profile.Id.ToString(), StringComparison.Ordinal), off.Message);
    }

    [Theory]
    [InlineData("twice", "Several open connections are named")] // two released connections of one name: the id decides
    [InlineData("connecting", "is open but not connected")]
    [InlineData(" ", "Name the connection")]
    public async Task A_connection_that_cannot_be_used_says_why(string name, string expected)
    {
        await OpenAsync("twice");
        await OpenAsync("twice");
        _open.Add(new AgentConnection(Profile("connecting", AgentAccess.Schema), null, null, null, null, null));

        Assert.Contains(expected, Assert.Throws<AgentException>(() => Box.Resolve(name)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kunden", "CREATE TABLE APP.KUNDEN")] // case ignored, the connection's own schema before a public synonym
    [InlineData("\"KUNDEN\"", "CREATE TABLE APP.KUNDEN")]
    [InlineData("Kunde", "CREATE TABLE APP.KUNDEN")] // the C# entity
    [InlineData("Firma", "CREATE TABLE APP.KUNDEN")] // derived from Kunde, in its table (code review of R21, 6)
    [InlineData("other.kunden", "CREATE TABLE OTHER.KUNDEN")]
    [InlineData("PUBLIC.KUNDEN", "CREATE TABLE OTHER.KUNDEN")] // by its synonym
    public async Task A_table_is_found_by_name_owner_synonym_or_entity(string name, string ddl)
    {
        await OpenAsync();

        Assert.Equal(ddl, (await Box.GetDdlAsync("erp-dev", name, Ct)).Text);
    }

    [Theory]
    [InlineData("ARTIKEL", "is ambiguous: SHOP.ARTIKEL, STOCK.ARTIKEL")] // two synonyms, neither in the own schema
    [InlineData("pkg_kunde", "is PL/SQL: plsql_source")]
    [InlineData("NOWHERE", "was not found")]
    public async Task A_name_that_is_no_single_table_says_so(string name, string expected)
    {
        await OpenAsync();

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.GetDdlAsync("erp-dev", name, Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_table_is_described_with_the_c_sharp_model_laid_over_its_columns()
    {
        await OpenAsync();

        var table = await Box.DescribeTableAsync("erp-dev", "KUNDEN", Ct);

        Assert.Equal(("APP.KUNDEN", "table", "Customers", "Kunde", "Kunden"), (table.Name, table.Kind, table.Comment, table.Entity, table.DbSet));
        var status = table.Columns.Single(c => c.Name == "STATUS");
        Assert.Equal(("VARCHAR2(1)", "Status", "KundenStatus"), (status.Type, status.Property, status.ClrType));
        // The value stored only where a converter changes it.
        Assert.Equal([("Aktiv", "1", "A", null), ("Gesperrt", "2", null, "Locked")],
            status.EnumValues!.Select(v => (v.Name, v.Value, v.Database, v.Display)));
        Assert.Equal([("APP.AUFTRAG", FkSource.Declared, true), ("APP.AUFTRAG", FkSource.ClrModel, false)],
            table.ReferencedBy.Select(r => (r.From, r.Source, r.Enforced)));
        Assert.Equal(["NAME DESC"], Assert.Single(table.Indexes).Columns);
    }

    [Fact]
    public async Task Objects_are_found_by_entity_name_and_as_pl_sql_within_the_limit()
    {
        await OpenAsync();

        var byEntity = Box.FindObjects("erp-dev", "Kunde", 50);
        var limited = Box.FindObjects("erp-dev", "KUNDE", 1);

        Assert.Equal([("APP.KUNDEN", "table", "Kunde"), ("OTHER.KUNDEN", "table", null), ("APP.PKG_KUNDE", "package", null)],
            byEntity.Objects.Select(o => (o.Name, o.Kind, o.Entity)));
        Assert.Equal((1, 3), (limited.Objects.Count, limited.Found));
        Assert.Equal([("APP.KUNDEN", "Kunde")], Box.FindObjects("erp-dev", "Firma", 50).Objects.Select(o => (o.Name, o.Entity))); // a derived type
    }

    [Fact]
    public async Task Paths_go_over_constraints_and_c_sharp_navigations_shortest_first()
    {
        await OpenAsync();

        var paths = Box.PathsBetween("erp-dev", "Auftrag", "KUNDEN", 5, Ct);

        Assert.Equal(
            [("APP.AUFTRAG.KUNDE_ID → APP.KUNDEN.ID", FkSource.Declared), ("APP.AUFTRAG.LIEFER_ID → APP.KUNDEN.ID", FkSource.ClrModel)],
            paths.Paths.Select(p => (Assert.Single(p.Steps).Text, p.Steps[0].Source)));
        Assert.True(paths.Complete);
    }

    /// <summary>Deep review 3.84.0 relations, A13: the end of the time is an answer that is not complete, the caller's cancel stays one.</summary>
    [Fact]
    public async Task The_time_for_paths_ends_the_search_not_the_call()
    {
        await OpenAsync();
        var box = new AgentToolbox(new Connections(_open)) { PathSearchTime = TimeSpan.Zero };

        Assert.False(box.PathsBetween("erp-dev", "Auftrag", "KUNDEN", 5, Ct).Complete);
        Assert.ThrowsAny<OperationCanceledException>(() => Box.PathsBetween("erp-dev", "Auftrag", "KUNDEN", 5, new CancellationToken(canceled: true)));
    }

    /// <summary>Deep review 3.84.0 outside input, OA3, for the tools that read no rows: DDL, source and structure stay here too.</summary>
    [Theory]
    [InlineData("describe_table")]
    [InlineData("get_ddl")]
    [InlineData("plsql_source")]
    [InlineData("search_plsql")]
    [InlineData("column_usage")]
    public async Task What_was_read_while_the_release_was_taken_back_is_not_handed_out(string tool)
    {
        var connection = await OpenAsync();
        T Closed<T>(T read)
        {
            _open.Clear();
            return read;
        }

        _open[0] = connection with { CodeUsage = _ => Task.FromResult<CodeUsageResult?>(Closed(new CodeUsageResult(null, [], CodeUsageIndex.Build(connection.Mapping!.Model, [])))) };
        _reader.GetIndexesAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns(_ => Closed<IReadOnlyList<IndexInfo>>([]));
        _reader.GetDdlAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(_ => Closed("CREATE TABLE KUNDEN"));
        _reader.GetSourceAsync(Package, PlSqlPart.Spec, Arg.Any<CancellationToken>()).Returns(_ => Closed(new PlSqlSource(["PACKAGE PKG_KUNDE"])));
        _reader.SearchSourceAsync(Owner, "kunde", 5, Arg.Any<CancellationToken>()).Returns(_ => Closed<IReadOnlyList<SourceHit>>([]));

        var error = await Assert.ThrowsAsync<AgentException>(() => tool switch
        {
            "describe_table" => Box.DescribeTableAsync("erp-dev", "KUNDEN", Ct),
            "get_ddl" => Box.GetDdlAsync("erp-dev", "KUNDEN", Ct),
            "plsql_source" => Box.PlSqlSourceAsync("erp-dev", "PKG_KUNDE", null, body: false, Ct),
            "search_plsql" => Box.SearchPlSqlAsync("erp-dev", "kunde", 5, Ct),
            _ => (Task)Box.ColumnUsageAsync("erp-dev", "KUNDEN", "NAME", Ct),
        });

        Assert.Contains("while the call ran", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Source_longer_than_the_limit_is_cut_and_says_so()
    {
        await OpenAsync();
        _reader.GetSourceAsync(Package, PlSqlPart.Body, Arg.Any<CancellationToken>())
            .Returns(new PlSqlSource([.. Enumerable.Repeat(new string('x', 999), AgentToolbox.MaxText / 1000 + 5)]));

        var source = await Box.PlSqlSourceAsync("erp-dev", "PKG_KUNDE", null, body: true, Ct);

        Assert.Equal((true, AgentToolbox.MaxText, "APP.PKG_KUNDE (PACKAGE BODY)"), (source.Truncated, source.Text.Length, source.Name));
    }

    [Fact]
    public async Task Pl_sql_is_searched_for_three_characters_at_least()
    {
        await OpenAsync();

        Assert.Contains("at least 3", (await Assert.ThrowsAsync<AgentException>(() => Box.SearchPlSqlAsync("erp-dev", " ab ", 10, Ct))).Message,
            StringComparison.Ordinal);
        await _reader.DidNotReceive().SearchSourceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Review 3.75.0, C8: a hit names unit, part and line; a long line is cut.</summary>
    [Fact]
    public async Task Pl_sql_hits_name_unit_part_and_line_and_a_long_line_is_cut()
    {
        await OpenAsync();
        _reader.SearchSourceAsync(Owner, "kunde", 5, Arg.Any<CancellationToken>()).Returns(
        [
            new SourceHit(new PlSqlRef(Owner, "PKG_KUNDE", PlSqlKind.Package), PlSqlPart.Body, 12, "UPDATE KUNDEN SET X = 1; -- " + new string('x', 600)),
            new SourceHit(new PlSqlRef(Owner, "PKG_KUNDE", PlSqlKind.Package), PlSqlPart.Spec, 3, "PROCEDURE KUNDE_AN;"),
        ]);

        var hits = await Box.SearchPlSqlAsync("erp-dev", " kunde ", 5, Ct);

        Assert.Equal(2, hits.Found);
        Assert.Equal(
            [("APP.PKG_KUNDE", "package", "body", 12, 501), ("APP.PKG_KUNDE", "package", "spec", 3, 19)],
            hits.Hits.Select(h => (h.Object, h.Kind, h.Part, h.Line, h.Text.Length)));
    }

    /// <summary>Review 3.75.0, C8: the code use of a column, test code marked, with the projects whose uses are missing.</summary>
    [Fact]
    public async Task Code_use_of_a_column_names_the_methods_and_the_projects_not_built()
    {
        var schema = await SchemaAsync();
        var mapping = await ModelAsync(schema);
        // Deep review 3.84.0 outside-input, OA9: the PDB's path names the Windows user.
        var home = Path.Combine(Path.GetTempPath(), "Users", "Jane Doe");
        CodeUse Use(string caller, CodeUseKind kind, params string[] folders) =>
            new("Shop.Kunde", "Name", kind, "Shop." + caller, "Run", Path.Combine([home, .. folders, caller + ".cs"]), 7);
        var index = CodeUsageIndex.Build(mapping.Model,
        [
            new AssemblyUses(AssemblyUses.CurrentFormatVersion, Guid.NewGuid(), "Shop", [], false, true, [], [Use("Import", CodeUseKind.Write, "repo", "Shop")]),
            new AssemblyUses(AssemblyUses.CurrentFormatVersion, Guid.NewGuid(), "Shop.Tests", [], true, true, [], [Use("KundeTests", CodeUseKind.Read)]),
        ]);
        var usage = new CodeUsageResult(Path.Combine(home, "repo", "Shop.slnx"), [new CodeUsageProject("src/Shop.Web/Shop.Web.csproj", null, null, null)], index);
        _open.Add(new AgentConnection(Profile("erp-dev", AgentAccess.Schema), schema, "19.0", mapping, _ => Task.FromResult<CodeUsageResult?>(usage), null));

        var uses = await Box.ColumnUsageAsync("erp-dev", "Kunde", "name", Ct);

        Assert.Equal(("APP.KUNDEN.NAME", "Kunde", "Name", 2), (uses.Column, uses.Entity, uses.Property, uses.Uses.Total));
        Assert.Equal(
            [("Shop.Import.Run", "write", "Shop/Import.cs", false), ("Shop.KundeTests.Run", "read", "KundeTests.cs", true)],
            uses.Uses.Items.Select(u => (u.Method, u.Kind, u.File, u.Test)).OrderBy(u => u.Method));
        Assert.Equal(["Shop.Web"], uses.ProjectsNotBuilt);
        Assert.Null(uses.Note);

        // Deep review 3.84.0 clr-model, MD4: no type of the entity was read, so an empty list says nothing.
        Assert.Contains("outside the projects read", (await Box.ColumnUsageAsync("erp-dev", "Kunde", "status", Ct)).Note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("/_/src/Shop/Import.cs", "/_/src/Shop/Import.cs")]
    [InlineData("../generated/Import.cs", "Import.cs")]
    [InlineData(@"\\host\share\Import.cs", "Import.cs")]
    public void A_source_path_of_another_form_names_no_folder_of_the_machine(string? document, string? expected) =>
        Assert.Equal(expected, AgentToolbox.SourcePath(document, new CodeUsageResult(Path.Combine(Path.GetTempPath(), "Shop.slnx"), [], null!)));

    [Theory]
    [InlineData(false, "No C# model is loaded")]
    [InlineData(true, "links a model file, not a project")]
    public async Task Code_use_without_a_project_says_why(bool model, string expected)
    {
        await OpenAsync(model: model);

        var error = await Assert.ThrowsAsync<AgentException>(() => Box.ColumnUsageAsync("erp-dev", "KUNDEN", "name", Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_report_cuts_each_list_and_keeps_the_total()
    {
        var many = Enumerable.Range(1, AgentToolbox.MaxReportItems + 20).Select(i => new TableSummary(Owner, $"T{i:000}", TableKind.Table)).ToArray();
        var schema = await SchemaAsync(many);
        _open.Add(new AgentConnection(Profile("erp-dev", AgentAccess.Schema), schema, "19.0", await ModelAsync(schema), null, null));

        var report = Box.ModelReport("erp-dev");

        Assert.Equal((AgentToolbox.MaxReportItems + 20, AgentToolbox.MaxReportItems), (report.TablesWithoutEntity.Total, report.TablesWithoutEntity.Items.Count));
        Assert.Equal("APP.AUFTRAG.LIEFER_ID", Assert.Single(report.RelationsOnlyInModel.Items).From + "." + report.RelationsOnlyInModel.Items[0].FromColumns[0]);
    }

    private sealed class Connections(List<AgentConnection> open) : IAgentConnections
    {
        public IReadOnlyList<AgentConnection> Open => open;

        public event Action? Changed
        {
            add { }
            remove { }
        }
    }

    /// <summary>WP-103: an agent sees the name of an own environment and whether it is production (the limits follow the flag).</summary>
    [Fact]
    public async Task An_own_environment_is_listed_by_its_name_with_its_production_flag()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", IsProduction: true);
        _open.Add(new AgentConnection(Profile("erp-staging", AgentAccess.Schema, staging.Kind).InEnvironment(staging), await SchemaAsync(), "19.0", null, null, null));
        await OpenAsync("erp-dev");

        var listed = Box.ListConnections().ToDictionary(c => c.Name);

        Assert.Equal(("Staging", true), (listed["erp-staging"].Environment, listed["erp-staging"].Production));
        Assert.Equal(("Dev", false), (listed["erp-dev"].Environment, listed["erp-dev"].Production));
    }

    /// <summary>Review WP-103 (#5): an environment id the list does not hold (an imported file, unchecked) reads as Unknown – and as production.</summary>
    [Fact]
    public async Task An_environment_the_list_does_not_hold_is_listed_as_unknown_production()
    {
        _open.Add(new AgentConnection(Profile("erp-x", AgentAccess.Schema, ConnectionKind.FromId("env-gone")), await SchemaAsync(), "19.0", null, null, null));

        var listed = Assert.Single(Box.ListConnections());

        Assert.Equal(("Unknown", true), (listed.Environment, listed.Production));
    }
}
