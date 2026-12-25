using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-40: what the "Usage" view, the columns view, the designer and the editor jump make of the index.</summary>
public sealed class CodeUsageRowsTests : IDisposable
{
    /// <summary>Uses that count: outside tests and mapping code.</summary>
    private static int Counted(ColumnUsageRow row) => row.Uses.Count(u => !u.IsTest && !u.IsMapping);

    private const string Owner = "APP";

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static readonly TableDetails Kunden = new(new TableSummary(Owner, "KUNDEN", TableKind.Table),
        [
            new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new("NAME", "VARCHAR2", 100, true, null, null, false, false, null, 2),
            new("EMAIL", "VARCHAR2", 200, true, null, null, false, false, null, 3),
            new("NOTIZ", "VARCHAR2", 200, true, null, null, false, false, null, 4),
        ],
        ["KUNDE_ID"], [], false);

    private static readonly TableDetails Auftraege = new(new TableSummary(Owner, "AUFTRAEGE", TableKind.Table),
        [
            new("AUFTRAG_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 2),
            new("BETRAG", "NUMBER", null, true, 10, 2, false, false, null, 3),
        ],
        ["AUFTRAG_ID"], [], false);

    private static PropertyExport Property(string name, string column) => new(name, "string", true, false, column, null, null, null, false, null);

    private static readonly ModelExport Model = new(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [Property("KundeId", "KUNDE_ID"), Property("Name", "NAME"), Property("Email", "EMAIL")], ["KundeId"], [], "Kunden"),
    ]);

    private static CodeUse Use(string member, string caller, int line, CodeUseKind kind = CodeUseKind.Read, string type = "Shop.Kunde") =>
        new(type, member, kind, "Shop.Services." + caller, "Run", @"C:\repo\src\Services\" + caller + ".cs", line);

    private static AssemblyUses Assembly(string name, bool isTest, params CodeUse[] uses) =>
        new(AssemblyUses.CurrentFormatVersion, Guid.NewGuid(), name, [], isTest, true, isTest ? [] : Types, uses);

    private static TypeLink Type(string name, string? baseType, params string[] properties) => new(name, baseType ?? "System.Object", [], properties, []);

    private static readonly TypeLink[] Types =
    [
        Type("Shop.Kunde", null, "KundeId", "Name", "Email", "Auftraege", "Adresse"),
        Type("Shop.Auftrag", null, "AuftragId", "KundeId", "Betrag", "Kunde"),
        Type("Shop.Adresse", null, "Ort"),
        Type("Shop.Fahrzeug", null, "Id", "Halter"),
        Type("Shop.Auto", "Shop.Fahrzeug", "Sitze"),
        Type("Shop.Lkw", "Shop.Fahrzeug", "Ladung"),
    ];

    /// <summary>Kunde plus Auftrag with a foreign key to it, both navigations named (<c>Auftrag.Kunde</c>, <c>Kunde.Auftraege</c>).</summary>
    private static readonly ModelExport WithOrders = Model with
    {
        Entities =
        [
            .. Model.Entities,
            new EntityExport("Auftrag", "Shop.Auftrag", false, null, "AUFTRAEGE", null, null, null,
                [Property("AuftragId", "AUFTRAG_ID"), Property("KundeId", "KUNDE_ID"), Property("Betrag", "BETRAG")], ["AuftragId"],
                [new ForeignKeyExport(["KundeId"], "Kunde", ["KundeId"], "Kunde", "Auftraege", false)]),
        ],
    };

    private static async Task<ClrModelMapping> MappingAsync(ModelExport model, params TableDetails[] tables)
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[.. tables.Select(t => t.Table)]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Is<IReadOnlyList<string>>(o => o.Contains(Owner)), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetDetailsAsync(Arg.Any<TableSummary>(), Arg.Any<CancellationToken>()).Returns(c => tables.Single(t => t.Table == c.Arg<TableSummary>()));
        reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)
            tables.ToDictionary(t => t.Table.Name, t => t.Columns));
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        return await ClrModelMapping.BuildAsync(model, schema, TestContext.Current.CancellationToken);
    }

    private static async Task<(ClrModelMapping Mapping, CodeUsageIndex Index)> IndexAsync()
    {
        var mapping = await MappingAsync(Model, Kunden);
        var index = CodeUsageIndex.Build(Model,
        [
            Assembly("Shop", false, Use("Name", "KundenService", 12), Use("Name", "Export", 40, CodeUseKind.Expression), Use("Name", "Import", 7, CodeUseKind.Write),
                Use("Name", "Report", 3), Use("KundeId", "KundenService", 20)),
            Assembly("Shop.Tests", true, Use("Email", "KundenTests", 30, CodeUseKind.Write)),
        ]);
        return (mapping, index);
    }

    [Fact]
    public async Task Columns_come_in_schema_order_with_their_uses_and_whether_code_uses_them()
    {
        var (mapping, index) = await IndexAsync();

        var rows = CodeUsageRows.Columns(mapping, index, Kunden);

        Assert.Equal(["KUNDE_ID", "NAME", "EMAIL", "NOTIZ"], rows.Select(r => r.Column));
        Assert.Equal(4, Counted(rows[1]));
        Assert.False(rows[1].Unused);
        Assert.Equal((0, 1, true), (Counted(rows[2]), rows[2].Uses.Count, rows[2].Unused)); // only a test writes it
        Assert.Null(rows[3].Property);
        Assert.False(rows[3].Unused);
    }

    private static TableDetails Table(string name, params string[] columns) => new(new TableSummary(Owner, name, TableKind.Table),
        [.. columns.Select((c, i) => new ColumnInfo(c, "VARCHAR2", 100, true, null, null, false, false, null, i + 1))], [columns[0]], [], false);

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD2: only the first entity of a table was asked, so a column of an owned type
    /// (<c>kunde.Adresse.Ort</c>) or of another derived type read everywhere was "unused", and the designer dropped it without
    /// a warning.
    /// </summary>
    [Fact]
    public async Task A_column_is_used_through_every_entity_on_its_table()
    {
        EntityExport On(string table, string name, string? baseType, bool owned, params string[] properties) => new(name, "Shop." + name, owned, baseType, table, null, null, null,
            [.. properties.Select(p => Property(p, p.ToUpperInvariant()))], ["Id"], []);
        var model = Model with
        {
            Entities =
            [
                On("KUNDEN", "Adresse", null, true, "Id", "Ort"), On("KUNDEN", "Kunde", null, false, "Id", "Name"),
                On("FAHRZEUG", "Auto", "Fahrzeug", false, "Id", "Halter", "Sitze"), On("FAHRZEUG", "Fahrzeug", null, false, "Id", "Halter"),
                On("FAHRZEUG", "Lkw", "Fahrzeug", false, "Id", "Halter", "Ladung"),
            ],
        };
        var (kunden, fahrzeug) = (Table("KUNDEN", "ID", "NAME", "ORT"), Table("FAHRZEUG", "ID", "HALTER", "SITZE", "LADUNG"));
        var mapping = await MappingAsync(model, kunden, fahrzeug);
        var index = CodeUsageIndex.Build(model,
        [
            Assembly("Shop", false, Use("Ort", "Etikett", 3, type: "Shop.Adresse"), Use("Ladung", "Fracht", 5, type: "Shop.Lkw"), Use("Halter", "Brief", 7, type: "Shop.Fahrzeug"),
                Use("", "Fracht", 9, CodeUseKind.Query, "Shop.Lkw"), Use("", "Brief", 11, CodeUseKind.Query, "Shop.Fahrzeug")),
        ]);

        Assert.Equal([("ID", 0, false), ("NAME", 0, true), ("ORT", 1, false)],
            CodeUsageRows.Columns(mapping, index, kunden).Select(r => (r.Column, r.Uses.Count, r.Unused)));
        // HALTER is found through all three entities, and listed once, as the code names it.
        var rows = CodeUsageRows.Columns(mapping, index, fahrzeug);
        Assert.Equal([("ID", 0, false), ("HALTER", 1, false), ("SITZE", 0, true), ("LADUNG", 1, false)], rows.Select(r => (r.Column, r.Uses.Count, r.Unused)));
        Assert.Null(rows[1].Uses[0].Via);
        Assert.Equal(["Shop.Lkw", "Shop.Fahrzeug"], index.QueriesOf(mapping, fahrzeug.Table.Ref).Select(u => u.Use.Type).OrderDescending());

        using (UiCulture.Use("en"))
        {
            Assert.Equal(["Column ORT (Ort) is used in the code at 1 places (Etikett.Run): the build breaks once the property is removed."],
                CodeUsageRows.DropNotes(mapping, index, kunden.Table.Ref, [("ORT", null)]));
        }
    }

    /// <summary>
    /// Code review of R21, 3: a table that holds only an owned type (<c>OwnsMany</c>) showed no queries, though the navigation of
    /// its owner loads it everywhere. Beside its owner an owned type still adds none.
    /// </summary>
    [Theory]
    [InlineData("POSITIONEN", 1)]
    [InlineData("KUNDEN", 0)]
    public async Task A_table_of_an_owned_type_shows_the_navigations_that_load_it(string table, int expected)
    {
        var positionen = Table("POSITIONEN", "KUNDE_ID", "MENGE");
        var model = Model with
        {
            Entities =
            [
                .. Model.Entities,
                new EntityExport("Position", "Shop.Position", true, null, table, null, null, null, [Property("KundeId", "KUNDE_ID")], ["KundeId"],
                    [new ForeignKeyExport(["KundeId"], "Kunde", ["KundeId"], null, "Positionen", false)]),
            ],
        };
        var mapping = await MappingAsync(model, Kunden, positionen);
        var index = CodeUsageIndex.Build(model, [Assembly("Shop", false, Use("Positionen", "Rechnung", 5))]);

        Assert.Equal(expected, index.NavigationsTo(mapping, new TableRef(Owner, table)).Count);
    }

    /// <summary>MD2 for the report: a second entity on the table reads the column, so it is not offered as an unused one. Tests keep a property in the code.</summary>
    [Fact]
    public async Task The_report_lists_no_column_another_entity_on_the_table_uses()
    {
        var model = Model with
        {
            Entities = [.. Model.Entities, new EntityExport("Adresse", "Shop.Adresse", false, null, "KUNDEN", null, null, null, [Property("Ort", "NAME")], [], [])],
        };
        var mapping = await MappingAsync(model, Kunden);
        var index = CodeUsageIndex.Build(model, [Assembly("Shop", false, Use("Ort", "Etikett", 3, type: "Shop.Adresse")), Assembly("Shop.Tests", true, Use("Email", "KundenTests", 30))]);

        Assert.Equal(["Email", "Name"], index.Unused().Select(u => u.Property.Name).Order());
        Assert.Equal([("Email", true)], ModelReport.Unused(mapping, index).Select(u => (u.Property.Name, u.UsedInTests)));
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS5: after a build the new model is there before the index is read again (or for good, if
    /// reading fails): a property the old index does not know was "unused".
    /// </summary>
    [Fact]
    public async Task A_column_is_not_unused_by_an_index_of_another_build()
    {
        var mapping = await MappingAsync(Model, Kunden);
        var older = CodeUsageIndex.Build(Model with { EfVersion = "8.0.0" }, [Assembly("Shop", false, Use("Name", "Export", 3))]);

        var email = CodeUsageRows.Column(mapping, older, Kunden.Table.Ref, "EMAIL")!;

        Assert.Equal((false, CodeUseState.OtherModel), (email.Unused, email.State));
        Assert.Equal(CodeUseState.Used, CodeUsageRows.Column(mapping, older, Kunden.Table.Ref, "NAME")!.State);
    }

    [Fact]
    public async Task The_filter_splits_reads_with_linq_from_writes_and_counts_tests_apart()
    {
        var (mapping, index) = await IndexAsync();
        var rows = CodeUsageRows.Columns(mapping, index, Kunden);
        var name = rows[1];

        Assert.Equal((3, 1), (name.Count(UsageAccess.Read, tests: false), name.Count(UsageAccess.Write, tests: false)));
        Assert.Equal(["Export.Run", "KundenService.Run", "Report.Run"], name.Matching(UsageAccess.Read).Select(u => CodeUsageRows.Caller(u.Use)).Order());
        Assert.Equal(["Import.Run"], name.Matching(UsageAccess.Write).Select(u => CodeUsageRows.Caller(u.Use)));
        Assert.Equal((0, 1), (rows[2].Count(UsageAccess.Write, tests: false), rows[2].Count(UsageAccess.Write, tests: true)));

        // Rows without such a use drop out; a test's write still shows (the build of the tests breaks too).
        Assert.Equal(["KUNDE_ID", "NAME"], CodeUsageRows.Filter(rows, UsageAccess.Read).Select(r => r.Column));
        Assert.Equal(["NAME", "EMAIL"], CodeUsageRows.Filter(rows, UsageAccess.Write).Select(r => r.Column));
        Assert.Same(rows, CodeUsageRows.Filter(rows, UsageAccess.All));
    }

    private static IndexInfo Index(string column) =>
        new(Owner, "IX_" + column, "NORMAL", false, "VALID", [new IndexColumn(column, false, false)], null, false, true);

    [Fact]
    public async Task Columns_application_code_filters_by_without_an_index_are_found_once_the_indexes_are_known()
    {
        var mapping = await MappingAsync(Model, Kunden);
        var index = CodeUsageIndex.Build(Model,
        [
            Assembly("Shop", false, Use("Name", "Suche", 5, CodeUseKind.Filter), Use("KundeId", "Suche", 6, CodeUseKind.Filter),
                Use("Email", "Export", 9, CodeUseKind.Expression)),
            Assembly("Shop.Tests", true, Use("Email", "KundenTests", 30, CodeUseKind.Filter)),
        ]);
        var rows = CodeUsageRows.Columns(mapping, index, Kunden);

        // KUNDE_ID has its index, EMAIL is filtered only in tests; a filter reads.
        Assert.Equal(["NAME"], CodeUsageRows.FilteredWithoutIndex(rows, [Index("KUNDE_ID")]).Select(r => r.Column));
        Assert.Empty(CodeUsageRows.FilteredWithoutIndex(rows, [Index("KUNDE_ID"), Index("NAME")]));
        Assert.Empty(CodeUsageRows.FilteredWithoutIndex(rows, null));
        Assert.Equal(1, rows[1].Count(UsageAccess.Read, tests: false));
        Assert.Equal(ModelViewText.Usage_KindFilter, CodeUsageRows.Kind(CodeUseKind.Filter));
    }

    [Fact]
    public async Task A_filter_through_a_navigation_is_a_join_not_a_filter_by_the_foreign_key()
    {
        var mapping = await MappingAsync(WithOrders, Kunden, Auftraege);
        var index = CodeUsageIndex.Build(WithOrders, [Assembly("Shop", false, Use("Kunde", "Report", 3, CodeUseKind.Filter, "Shop.Auftrag"))]);
        var row = CodeUsageRows.Column(mapping, index, Auftraege.Table.Ref, "KUNDE_ID")!;

        Assert.Single(row.Uses);
        Assert.False(row.Filtered);
    }

    [Fact]
    public void Mapping_code_is_neither_read_nor_write()
    {
        var configure = new CodeUsage(Use("Email", "KundeConfiguration", 4, CodeUseKind.Expression), "Shop", false, IsMapping: true, null);

        Assert.True(CodeUsageRows.Matches(configure, UsageAccess.All));
        Assert.False(CodeUsageRows.Matches(configure, UsageAccess.Read));
        Assert.False(CodeUsageRows.Matches(configure, UsageAccess.Write));
        Assert.True(CodeUsageRows.Matches(configure with { IsMapping = false }, UsageAccess.Read));
    }

    [Fact]
    public async Task The_sub_tabs_count_unused_columns_and_queries_of_application_code()
    {
        var (mapping, index) = await IndexAsync();
        CodeUsage Query(bool test = false, bool mapping = false) =>
            new(new CodeUse("Shop.Kunde", "", CodeUseKind.Query, "Shop.Services.X", "Run", null, null), "Shop", test, mapping, null);

        Assert.Equal(1, CodeUsageRows.UnusedCount(CodeUsageRows.Columns(mapping, index, Kunden))); // EMAIL: only a test writes it
        Assert.Equal(1, CodeUsageRows.QueryCount([Query(), Query(test: true), Query(mapping: true)]));
    }

    [Fact]
    public async Task Dropping_or_renaming_a_used_column_warns_with_the_first_places_tests_included()
    {
        var (mapping, index) = await IndexAsync();

        using (UiCulture.Use("en"))
        {
            var notes = CodeUsageRows.DropNotes(mapping, index, Kunden.Table.Ref, [("NAME", null), ("EMAIL", "MAIL"), ("NOTIZ", null)]);
            Assert.Equal(
            [
                "Column NAME (Name) is used in the code at 4 places (Export.Run, Import.Run, KundenService.Run, …): the build breaks once the property is removed.",
                "Column EMAIL (Email) is renamed and used in the code at 1 places (KundenTests.Run): the mapping of the property must follow.",
            ], notes);
        }
    }

    /// <summary>
    /// Code review of R21, 12: a concurrency token, a column of a complex type and one whose uses the scan cannot see were
    /// dropped without a word, though the columns view says it. Only a column that is surely unused has nothing to say.
    /// </summary>
    [Fact]
    public async Task Dropping_a_column_only_ef_core_needs_or_nobody_checked_warns_too()
    {
        var model = Model with
        {
            Entities =
            [
                Model.Entities[0] with
                {
                    Properties = [Property("KundeId", "ID"), Property("Version", "VERSION") with { NeededByEf = true }, Property("_note", "NOTE") with { IsShadow = true }, Property("Email", "EMAIL")],
                    OtherColumns = [new OtherColumnExport("Adresse.Ort", "ORT")],
                },
            ],
        };
        var table = Table("KUNDEN", "ID", "VERSION", "NOTE", "EMAIL", "ORT", "FREI");
        var mapping = await MappingAsync(model, table);
        var index = CodeUsageIndex.Build(model, [Assembly("Shop", false)]);

        using (UiCulture.Use("en"))
        {
            Assert.Equal(
            [
                "Column VERSION (Version) is not used in the code itself, but EF Core needs it (key, concurrency token, discriminator or query filter): queries or saves fail at run time without it.",
                "Column NOTE (_note): no use found in the code, but there may be one. " + ModelViewText.Usage_ShadowTitle + ".",
                "Column ORT is mapped as Adresse.Ort: the queries of its entity fail at run time without it.",
            ], CodeUsageRows.DropNotes(mapping, index, table.Table.Ref, table.Columns.Skip(1).Select(c => (c.Name, (string?)null))));
            Assert.Equal(
            [
                "Column VERSION (Version) is renamed: its mapping in the project must follow.",
                "Column ORT (Adresse.Ort) is renamed: its mapping in the project must follow.",
                "Column EMAIL (Email) is renamed: its mapping in the project must follow.", // no code uses it, but EF Core names it in every query
            ], CodeUsageRows.DropNotes(mapping, index, table.Table.Ref, [("VERSION", "V"), ("ORT", "O"), ("EMAIL", "MAIL"), ("FREI", "F")]));
        }
    }

    [Fact]
    public async Task A_foreign_key_column_counts_its_navigations_and_dropping_it_names_them()
    {
        var mapping = await MappingAsync(WithOrders, Kunden, Auftraege);
        var auftrag = WithOrders.Entities.Single(e => e.Name == "Auftrag");
        var navigations = new[] { Use("Kunde", "Rechnung", 5, type: "Shop.Auftrag"), Use("Auftraege", "KundenService", 30, type: "Shop.Kunde") };
        var index = CodeUsageIndex.Build(WithOrders, [Assembly("Shop", false, navigations)]);

        var row = Assert.Single(CodeUsageRows.Columns(mapping, index, Auftraege), r => r.Column == "KUNDE_ID");
        Assert.Equal((2, false), (Counted(row), row.Unused));
        Assert.Equal(["Kunde.Auftraege", "Auftrag.Kunde"], row.Uses.Select(u => CodeUsageRows.Name(u, auftrag, "KundeId")));
        Assert.Equal("Auftrag.Betrag", CodeUsageRows.Name(new CodeUsage(navigations[0], "Shop", false, false, null), auftrag, "Betrag"));

        using (UiCulture.Use("en"))
        {
            // Only navigations: the build does not break, the relationship does.
            Assert.Equal(
            [
                "Column KUNDE_ID is used in the code through Kunde.Auftraege, Auftrag.Kunde at 2 places (KundenService.Run, Rechnung.Run): "
                + "the relationship needs the column, their queries fail at run time without it.",
            ], CodeUsageRows.DropNotes(mapping, index, Auftraege.Table.Ref, [("KUNDE_ID", null)]));

            var both = CodeUsageIndex.Build(WithOrders, [Assembly("Shop", false, [.. navigations, Use("KundeId", "Import", 8, type: "Shop.Auftrag")])]);
            Assert.Equal(
            [
                "Column KUNDE_ID (KundeId) is used in the code at 1 places (Import.Run): the build breaks once the property is removed. "
                + "2 more through Kunde.Auftraege, Auftrag.Kunde: the relationship needs the column, their queries fail at run time without it.",
            ], CodeUsageRows.DropNotes(mapping, both, Auftraege.Table.Ref, [("KUNDE_ID", null)]));
        }
    }

    [Fact]
    public async Task The_project_line_counts_what_is_missing_and_names_it_in_the_tooltip()
    {
        var (_, index) = await IndexAsync();
        var result = new CodeUsageResult("Shop.slnx",
        [
            Project("Shop", built: true),
            Project("Web", built: false),
            Project("Api", built: true, newer: "Changed.cs"),
        ], index);

        using (UiCulture.Use("en"))
        {
            Assert.Equal("3 projects · 1 not built · 1 out of date", CodeUsageRows.Projects(result));
            Assert.Equal(["Web: " + ModelViewText.Usage_NotBuilt, "Api: out of date: Changed.cs changed after the build"], CodeUsageRows.ProjectDetails(result).Split('\n'));
        }
    }

    /// <summary>A project not built leaves "unused" uncertain only if it could use the model; the tooltips say which it is.</summary>
    [Fact]
    public async Task Unused_is_marked_uncertain_only_while_a_project_that_reaches_the_model_is_missing()
    {
        var (_, index) = await IndexAsync();
        var tools = Project("Tools", built: false) with { ReachesModel = false };
        var shop = Project("Shop", built: true) with { Uses = new AssemblyUses(AssemblyUses.CurrentFormatVersion, Guid.NewGuid(), "Shop", ["Shop"], false, true, [], []) };
        var tests = Project("Shop.Tests", built: false);
        tests = tests with { Build = tests.Build! with { IsTestProject = true } };
        var complete = new CodeUsageResult("Shop.slnx", [shop, tools, tests], index);
        var incomplete = complete with { Projects = [.. complete.Projects, Project("Web", built: false)] };
        // Deep review 3.84.0 clr-model, MD5 and MD4: sources newer than their build, or no solution at all, are as uncertain –
        // but not a test project or one that cannot reach the model.
        var read = shop.Uses!;
        var changed = Project("Api", built: true, newer: "Changed.cs") with { Uses = read };
        var stale = complete with
        {
            Projects = [.. complete.Projects, changed, changed with { ReachesModel = false }, changed with { Uses = read with { IsTest = true } }],
        };
        var alone = complete with { Solution = null };

        using (UiCulture.Use("en"))
        {
            Assert.Empty(complete.Missing);
            Assert.Equal(ModelViewText.Usage_UnusedTitle, CodeUsageRows.UnusedTitle(complete));
            Assert.Equal(["Tools: " + ModelViewText.Usage_NotBuiltNoModel, "Shop.Tests: " + ModelViewText.Usage_NotBuiltTest],
                CodeUsageRows.ProjectDetails(complete).Split('\n'));

            Assert.Equal(["Web"], incomplete.Missing.Select(p => p.Name));
            Assert.EndsWith("\n" + ModelViewText.Usage_UnusedUncertain, CodeUsageRows.UnusedTitle(incomplete), StringComparison.Ordinal);
            Assert.Equal(changed, Assert.Single(stale.Stale));
            Assert.EndsWith("\n" + ModelViewText.Usage_UncertainStale, CodeUsageRows.UnusedTitle(stale), StringComparison.Ordinal);
            Assert.EndsWith("\n" + ModelViewText.Usage_UncertainAlone, CodeUsageRows.UnusedTitle(alone), StringComparison.Ordinal);
            Assert.Equal([true, false, false, false], new[] { complete, incomplete, stale, alone }.Select(r => r.IsComplete));
        }
    }

    /// <summary>A project below a temp root, built with Path.Combine (the CI runs the UI tests on Linux too).</summary>
    private static CodeUsageProject Project(string name, bool built, string? newer = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "repo", name);
        var file = Path.Combine(folder, name + ".csproj");
        return new CodeUsageProject(file, new ProjectBuild(file, name, built ? Path.Combine(folder, "bin", name + ".dll") : null,
            built ? DateTime.UtcNow : null, newer is null ? null : Path.Combine(folder, newer)), null, null);
    }

    [Fact]
    public void Caller_location_and_name_read_as_in_the_code()
    {
        var use = Use("Name", "KundenService", 12);

        Assert.Equal("KundenService.Run", CodeUsageRows.Caller(use));
        Assert.Equal("KundenService.cs:12", CodeUsageRows.Location(use));
        Assert.Equal("", CodeUsageRows.Location(use with { Document = null }));
        Assert.Equal("Kunde.Name", CodeUsageRows.Name(Model.Entities[0], "Name"));
    }

    [Fact]
    public async Task A_use_opens_in_the_groups_work_clone_with_the_solution_there()
    {
        var linkedRoot = Clone("test-db");
        var work = Clone("work");
        var link = new ClrProjectLink(Path.Combine(linkedRoot, "src", "Shop.Data", "Shop.Data.csproj"));
        var clones = new WorkClones(_folder.Combine("work-clones.json"));
        await clones.SetActiveAsync("ERP", work, TestContext.Current.CancellationToken);
        var launcher = Substitute.For<ICodeEditorLauncher>();
        launcher.OpenAsync(Arg.Any<CodeEditor>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new CodeOpenResult(CodeOpenOutcome.Opened));
        var settings = new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), new AppSettings());
        var opener = new CodeUsageOpener(launcher, clones, settings);
        var use = new CodeUse("Shop.Kunde", "Name", CodeUseKind.Read, "Shop.Kunde", "Get", Path.Combine(linkedRoot, "src", "Shop.Data", "Kunde.cs"), 7);

        var notice = await opener.OpenAsync(use, link, Path.Combine(linkedRoot, "Server.slnx"), "erp", TestContext.Current.CancellationToken);

        Assert.Null(notice);
        await launcher.Received(1).OpenAsync(CodeEditor.VisualStudio, Path.Combine(work, "src", "Shop.Data", "Kunde.cs"), 7, Path.Combine(work, "Server.slnx"), Arg.Any<CancellationToken>());

        // Another group has no work clone: the linked clone itself.
        launcher.ClearReceivedCalls();
        Assert.Null(await opener.OpenAsync(use, link, Path.Combine(linkedRoot, "Server.slnx"), "Kasse", TestContext.Current.CancellationToken));
        await launcher.Received(1).OpenAsync(CodeEditor.VisualStudio, use.Document!, 7, Path.Combine(linkedRoot, "Server.slnx"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_file_found_by_its_type_opens_without_the_line_and_says_so()
    {
        var linkedRoot = Clone("test-db");
        var work = Clone("work");
        File.Move(Path.Combine(work, "src", "Shop.Data", "Kunde.cs"), Path.Combine(work, "src", "Shop.Data", "Moved.cs"));
        var link = new ClrProjectLink(Path.Combine(linkedRoot, "src", "Shop.Data", "Shop.Data.csproj"));
        var clones = new WorkClones(_folder.Combine("work-clones.json"));
        await clones.SetActiveAsync(null, work, TestContext.Current.CancellationToken);
        var launcher = Substitute.For<ICodeEditorLauncher>();
        launcher.OpenAsync(Arg.Any<CodeEditor>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new CodeOpenResult(CodeOpenOutcome.OpenedElsewhere));
        var opener = new CodeUsageOpener(launcher, clones, new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), new AppSettings()));
        var use = new CodeUse("Shop.Kunde", "Name", CodeUseKind.Read, "Shop.Kunde", "Get", Path.Combine(linkedRoot, "src", "Shop.Data", "Kunde.cs"), 7);

        var notice = await opener.OpenAsync(use, link, null, null, TestContext.Current.CancellationToken);

        Assert.Equal(ModelViewText.Usage_OpenedElsewhere, notice);
        await launcher.Received(1).OpenAsync(CodeEditor.VisualStudio, Path.Combine(work, "src", "Shop.Data", "Moved.cs"), null, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// WP-45: a place of a running app opens in the file it was built from, whatever clone is linked; only without that file
    /// through the project linked to its connection.
    /// </summary>
    [Fact]
    public async Task A_place_of_a_running_app_opens_in_the_file_it_was_built_from()
    {
        var ct = TestContext.Current.CancellationToken;
        var linkedRoot = Clone("test-db");
        var built = Path.Combine(Clone("dev"), "src", "Shop.Data", "Kunde.cs");
        var launcher = Substitute.For<ICodeEditorLauncher>();
        launcher.OpenAsync(Arg.Any<CodeEditor>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(new CodeOpenResult(CodeOpenOutcome.Opened));
        var opener = new CodeUsageOpener(launcher, new WorkClones(_folder.Combine("work-clones.json")), new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), new AppSettings()));
        var profile = TestApp.Profile("Test") with { ClrProject = new ClrProjectLink(Path.Combine(linkedRoot, "src", "Shop.Data", "Shop.Data.csproj")) };
        var frame = new CodeFrame("Shop.Kunde", "Get", built, 7);

        Assert.Null(await opener.OpenBuiltAsync(frame, profile, ct));
        await launcher.Received(1).OpenAsync(CodeEditor.VisualStudio, built, 7, null, Arg.Any<CancellationToken>());

        // A deterministic build names no real path: the linked clone has the file.
        Assert.Null(await opener.OpenBuiltAsync(frame with { Document = "/_/src/Shop.Data/Kunde.cs" }, profile, ct));
        await launcher.Received(1).OpenAsync(CodeEditor.VisualStudio, Path.Combine(linkedRoot, "src", "Shop.Data", "Kunde.cs"), 7, Arg.Any<string?>(), Arg.Any<CancellationToken>());

        launcher.ClearReceivedCalls();
        Assert.Contains("/_/src", await opener.OpenBuiltAsync(frame with { Document = "/_/src/Shop.Data/Kunde.cs" }, null, ct));
        Assert.Contains("host", await opener.OpenBuiltAsync(frame with { Document = @"\\host\share\Kunde.cs" }, null, ct)); // never asked for
        Assert.Equal(ModelViewText.Usage_NoSourceFile, await opener.OpenBuiltAsync(frame with { Document = null }, profile, ct));
        Assert.Empty(launcher.ReceivedCalls());
    }

    [Theory]
    [InlineData("Shop.Orders+Export", "RunAsync", "Export.RunAsync")]
    [InlineData("Shop.Repository`1", "LoadAsync", "Repository.LoadAsync")]
    [InlineData("Shop.Customer", "get_Orders", "Customer.Orders")]
    [InlineData("Shop.Import", ".ctor", "new Import")]
    public void A_place_reads_as_the_developer_wrote_it(string type, string method, string name) =>
        Assert.Equal((name, "Orders.cs:5"), (CallerRows.Name(new CodeFrame(type, method, @"C:\src\Orders.cs", 5)), CallerRows.Location(new CodeFrame(type, method, "/src/Orders.cs", 5))));

    private static StatementTotals Sent(StatementOrigin origin, params StatementCaller[] callers) =>
        new(origin, "SELECT 1", callers.Sum(c => c.Count), default, default, 0, 0, null, null, 0, false, default, default, callers);

    private static StatementCaller Place(int count, params string[] methods) =>
        new([.. methods.Select(m => new CodeFrame("Shop.Orders", m, "Orders.cs", 5))], count);

    /// <summary>Code review: a place that sent the text by LINQ and by lazy loading was listed twice.</summary>
    [Fact]
    public void A_place_that_sent_a_statement_in_two_ways_is_listed_once()
    {
        var merged = CallerRows.Merged([
            Sent(StatementOrigin.LazyLoading, Place(4, "Load", "Print")),
            Sent(StatementOrigin.Linq, Place(5, "Load", "Export"), Place(3, "Load", "Print"))]);

        Assert.Equal([("Print", 7), ("Export", 5)], merged.Select(c => (c.Frames[1].Method, c.Count)));
    }

    [Fact]
    public void Places_that_read_the_same_name_as_many_callers_as_tell_them_apart()
    {
        StatementCaller[] all = [Place(9, "Load", "Print", "Run"), Place(5, "Load", "Print", "Preview"), Place(2, "Load", "Export"), Place(1, "Save", "Import"), Place(1, "Load")];

        Assert.Equal([" ← Orders.Print ← Orders.Run", " ← Orders.Print ← Orders.Preview", " ← Orders.Export", "", ""], all.Select(c => CallerRows.Distinguishing(c, all)));
    }

    /// <summary>Second pass of the code review: one method calling from two lines still read the same.</summary>
    [Fact]
    public void Places_called_from_two_lines_of_one_method_name_the_line()
    {
        StatementCaller From(int line) => new([new("Shop.Repository", "Load", "R.cs", 5), new("Shop.Orders", "Print", "O.cs", line)], 1);
        StatementCaller[] all = [From(50), From(70), new([new("Shop.Repository", "Load", "R.cs", 5), new("Shop.Orders", "Export", "O.cs", 90)], 1)];

        Assert.Equal([" ← Orders.Print:50", " ← Orders.Print:70", " ← Orders.Export"], all.Select(c => CallerRows.Distinguishing(c, all)));
    }

    private string Clone(string name)
    {
        var root = Directory.CreateDirectory(_folder.Combine(name)).FullName;
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main");
        Directory.CreateDirectory(Path.Combine(root, "src", "Shop.Data"));
        File.WriteAllText(Path.Combine(root, "src", "Shop.Data", "Shop.Data.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(root, "src", "Shop.Data", "Kunde.cs"), "namespace Shop; public class Kunde { }");
        File.WriteAllText(Path.Combine(root, "Server.slnx"), "<Solution />");
        return root;
    }
}
