using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// Which places of the work clone a change goes to, and which are only named (deep review 3.84.0 code-write): several configurations
/// of an entity, forms the scan does not change, a column the code maps already, names with an <c>@</c>.
/// </summary>
public sealed class EntityCodeChangeSitesTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-clone");

    private static readonly ColumnInfo Rabatt = new("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 13);

    private const string Kunde = "namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n    public string Name { get; set; } = \"\";\n}\n";

    private static string Configuration(string statements, string ns = "Shop.Data", string name = "KundeConfiguration") =>
        $"using Shop;\n\nnamespace {ns};\n\npublic class {name} : IEntityTypeConfiguration<Kunde>\n{{\n    public void Configure(EntityTypeBuilder<Kunde> b)\n    {{\n        {statements}\n    }}\n}}\n";

    private static string Context(string body, string ns = "Shop", string name = "Ctx", string baseType = "DbContext") =>
        $"namespace {ns};\n\npublic class {name} : {baseType}\n{{\n    protected override void OnModelCreating(ModelBuilder modelBuilder)\n    {{\n        {body}\n    }}\n}}\n";

    private static async Task<CodeChangePlan> PlanAsync(IReadOnlyList<(string, string)> files, Func<ColumnDraft, ColumnDraft>? change = null, ColumnInfo? added = null,
        IReadOnlyList<EntityExport>? extra = null, IReadOnlyList<ColumnInfo>? kunden = null, Func<EntityExport, EntityExport>? kunde = null)
    {
        var mapping = await MappingAsync(extra: extra, kunden: kunden, kunde: kunde);
        var table = Kunden with { Columns = kunden ?? Kunden.Columns };
        var draft = TableDraft.Of(table);
        draft = draft with { Columns = [.. draft.Columns.Select(change ?? (c => c)), .. added is null ? Array.Empty<ColumnDraft>() : [new ColumnDraft(null, added)]] };
        return EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(table, draft), CodeScan.Of(Root, files));
    }

    private static ColumnDraft LongerName(ColumnDraft c) => c.Original == "NAME" ? c with { Column = c.Column with { Length = 150 } } : c;

    private static ColumnDraft RenamedName(ColumnDraft c) => c.Original == "NAME" ? c with { Column = c.Column with { Name = "FIRMA" } } : c;

    private static ColumnDraft WithoutName(ColumnDraft c) => c.Original == "NAME" ? c with { Dropped = true } : c;

    private static string? TextOf(CodeChangePlan plan, string file) => plan.Files.SingleOrDefault(f => f.Relative == file)?.NewText;

    private const string Length = "b.Property(k => k.Name).HasMaxLength(100);";

    /// <summary>
    /// GW-6: with several configurations of the entity a new line went into the first by path, a changed one into all of them – also
    /// of another context, or of another table. The one of the linked context gets it, the others are named.
    /// </summary>
    [Theory]
    [InlineData("table")]
    [InlineData("registered")]
    [InlineData("project")]
    public async Task Of_several_configuration_classes_the_one_of_the_linked_context_is_changed_and_the_other_named(string told)
    {
        using var clone = new FerretSharp.Testing.TestFolder();
        foreach (var project in new[] { "Archiv", "Data" })
        {
            Directory.CreateDirectory(clone.Combine(project));
            if (told == "project")
            {
                File.WriteAllText(clone.Combine(project, project + ".csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            }
        }

        var (archiv, data) = (Path.Combine("Archiv", "KundeConfiguration.cs"), Path.Combine("Data", "KundeConfiguration.cs"));
        var theirs = Configuration(told == "table" ? "b.ToTable(\"KUNDEN_ALT\");\n        " + Length : Length, "Shop.Archiv");
        var ours = Configuration(told == "table" ? "b.ToTable(\"KUNDEN\");\n        " + Length : Length);
        var context = "using Shop.Data;\n" + Context(told == "registered" ? "modelBuilder.ApplyConfiguration(new KundeConfiguration());" : "");
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(LongerName), new ColumnDraft(null, Rabatt)] };
        var scan = CodeScan.Of(clone.Path, [("Kunde.cs", Kunde), (archiv, theirs), (data, ours), (Path.Combine("Data", "Ctx.cs"), context)]);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), scan);

        Assert.Null(TextOf(plan, archiv));
        Assert.Equal(ours.Replace(Length, "b.Property(k => k.Name).HasMaxLength(150);\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal), TextOf(plan, data));
        Assert.Contains($"Kunde wird auch in {archiv}, Zeile 7 konfiguriert – ob das zu Shop.Ctx gehört, ist nicht klar: Dort wird nichts geändert, bitte prüfen.", plan.Notes);
    }

    /// <summary>GW-6: nothing tells the two apart – neither is changed, the line is named.</summary>
    [Fact]
    public async Task Configurations_that_cannot_be_told_apart_are_left_alone_and_named()
    {
        var plan = await PlanAsync([("Kunde.cs", Kunde), ("A.cs", Configuration(Length, "Shop.Archiv")), ("B.cs", Configuration(Length))], LongerName, Rabatt);

        Assert.Equal(["Kunde.cs"], plan.Files.Select(f => f.Relative));
        Assert.Contains(plan.Notes, n => n.Contains("A.cs, Zeile 7, B.cs, Zeile 7", StringComparison.Ordinal));
        Assert.Contains(plan.Notes, n => n.EndsWith("builder.Property(x => x.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.Contains("konfiguriert keine Länge", StringComparison.Ordinal)); // it does, in both
    }

    /// <summary>GW-6: one entity configured by two classes of the same context keeps working; the new line goes beside the other properties.</summary>
    [Fact]
    public async Task A_configuration_split_over_two_classes_is_changed_as_one()
    {
        var plan = await PlanAsync([("Kunde.cs", Kunde), ("A.cs", Configuration("b.HasIndex(k => k.Name);", name: "KundeIndexConfiguration")), ("B.cs", Configuration(Length))], LongerName, Rabatt);

        Assert.Null(TextOf(plan, "A.cs"));
        Assert.Equal(Configuration("b.Property(k => k.Name).HasMaxLength(150);\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);"), TextOf(plan, "B.cs"));
    }

    /// <summary>GW-6: lines in OnModelCreating of another context (a test context) are not the linked one's; those of its base class are.</summary>
    [Theory]
    [InlineData("DbContext", false)]
    [InlineData("BaseCtx", true)]
    public async Task Lines_in_another_context_are_only_named_those_of_a_base_context_are_changed(string baseType, bool changed)
    {
        const string body = "modelBuilder.Entity<Kunde>(b =>\n        {\n            b.Property(k => k.Name).HasMaxLength(100);\n        });";
        var other = Context(body, name: "BaseCtx");

        var plan = await PlanAsync([("Kunde.cs", Kunde), ("BaseCtx.cs", other), ("Ctx.cs", Context(body, baseType: baseType))], LongerName);

        Assert.Equal(changed ? other.Replace("100", "150", StringComparison.Ordinal) : null, TextOf(plan, "BaseCtx.cs"));
        Assert.Contains("HasMaxLength(150)", TextOf(plan, "Ctx.cs"), StringComparison.Ordinal);
        Assert.Equal(!changed, plan.Notes.Any(n => n.Contains("BaseCtx.cs, Zeile 7", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Code review of R22, finding 2: a single configuration class was never asked whose it is, and lines in a helper method of
    /// another context counted as the linked one's – the new line went there without a word.
    /// </summary>
    [Theory]
    [InlineData("table", true)]
    [InlineData("table", false)]
    [InlineData("registered", true)]
    [InlineData("registered", false)]
    [InlineData("helper", true)]
    [InlineData("helper", false)]
    public async Task The_only_configuration_class_or_a_helper_of_another_context_is_named_and_not_changed(string told, bool configuredHere)
    {
        const string lines = "modelBuilder.Entity<Kunde>(b =>\n        {\n            b.Property(k => k.Name).HasMaxLength(100);\n        });";
        var theirs = told == "helper" ? "namespace Shop.Archiv;\n" : Configuration(told == "table" ? "b.ToTable(\"KUNDEN_ALT\");\n        " + Length : Length, "Shop.Archiv");
        var archive = Context(told switch
        {
            "registered" => "modelBuilder.ApplyConfiguration(new KundeConfiguration());",
            "helper" => "Kunden(modelBuilder);\n    }\n    void Kunden(ModelBuilder modelBuilder)\n    {\n        " + lines,
            _ => "",
        }, "Shop.Archiv", "ArchivCtx");
        var ours = Context(configuredHere ? lines : "");

        var plan = await PlanAsync([("Kunde.cs", Kunde), ("Archiv.cs", theirs), ("ArchivCtx.cs", archive), ("Ctx.cs", ours)], LongerName, Rabatt);

        Assert.Empty(plan.Problems);
        Assert.Null(TextOf(plan, "Archiv.cs"));
        Assert.Null(TextOf(plan, "ArchivCtx.cs"));
        Assert.Equal(configuredHere ? ours.Replace("HasMaxLength(100);", "HasMaxLength(150);\n            b.Property(k => k.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal) : null, TextOf(plan, "Ctx.cs"));
        Assert.Contains(plan.Notes, n => n.StartsWith($"Kunde wird auch in {(told == "helper" ? "ArchivCtx.cs, Zeile 11" : "Archiv.cs, Zeile 7")} konfiguriert", StringComparison.Ordinal));
        Assert.Equal(!configuredHere, plan.Notes.Any(n => n.EndsWith("builder.Property(x => x.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal)));
    }

    /// <summary>Finding 2, the other side: what the linked context has too, or may have, stays its configuration.</summary>
    [Theory]
    [InlineData("modelBuilder.ApplyConfiguration(new KundeConfiguration());", "b.ToTable(\"KUNDEN_NEU\");")] // changed, not built
    [InlineData("modelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly);", "b.HasKey(k => k.KundeId);")]
    [InlineData("modelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly);", "b.OwnsOne(k => k.Adresse).ToTable(\"ADRESSEN\");")]
    public async Task The_only_configuration_class_stays_the_linked_contexts_if_it_may_use_it(string registration, string statement)
    {
        var configuration = Configuration(statement + "\n        " + Length);
        var test = Context("modelBuilder.ApplyConfiguration(new KundeConfiguration());", "Shop.Tests", "TestCtx");

        var plan = await PlanAsync([("Kunde.cs", Kunde), ("C.cs", configuration), ("Ctx.cs", Context(registration)), ("TestCtx.cs", test)], LongerName);

        Assert.Equal(configuration.Replace("100", "150", StringComparison.Ordinal), TextOf(plan, "C.cs"));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Kunde wird auch in", StringComparison.Ordinal));
    }

    /// <summary>
    /// Second code review of R22, A: a linked context that takes its configurations from an assembly counted as having every class of
    /// the clone, also one of another project – the new line went there without a word. An assembly that is not known stays a maybe.
    /// </summary>
    [Theory]
    [InlineData("typeof(Ctx).Assembly", "new", false)]
    [InlineData("typeof(Ctx).Assembly", "assembly", false)]
    [InlineData("GetType().Assembly", "assembly", false)]
    [InlineData("this.GetType().Assembly", "none", false)]
    [InlineData("Assembly.GetExecutingAssembly()", "new", false)]
    [InlineData(null, "assembly", false)] // takes none
    [InlineData("typeof(KundeConfiguration).Assembly", "assembly", true)] // configurations in a project of their own
    [InlineData("typeof(Marker).Assembly", "none", true)] // not in the clone
    [InlineData("assembly", "assembly", true)]
    [InlineData("typeof(Ctx).Assembly", "extension", true)] // a method both may call takes them (review of the last fixes, B2)
    [InlineData(null, "extension", true)]
    [InlineData("typeof(Ctx).Assembly", "their extension", false)] // only the other context calls it
    [InlineData("typeof(Ctx).Assembly", "their new", false)]
    [InlineData("typeof(Ctx).Assembly", "their chain", false)] // through a second method of the helper, called without a dot
    [InlineData("typeof(Ctx).Assembly", "chain", true)] // the linked context calls the first one, too
    [InlineData("typeof(Ctx).Assembly", "circle", false)]
    [InlineData(null, "their chain", false)] // takes none, and only the other one's helper has the class
    public async Task Configurations_from_an_assembly_are_those_of_its_project(string? assembly, string theirs, bool changed)
    {
        using var clone = new FerretSharp.Testing.TestFolder();
        foreach (var project in new[] { "Archiv", "Shop" })
        {
            Directory.CreateDirectory(clone.Combine(project));
            File.WriteAllText(clone.Combine(project, project + ".csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        }

        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns, new ColumnDraft(null, Rabatt)] };
        var file = Path.Combine("Archiv", "KundeConfiguration.cs");
        var scan = CodeScan.Of(clone.Path,
        [
            (Path.Combine("Shop", "Kunde.cs"), Kunde), (file, Configuration(Length, "Shop.Archiv")),
            (Path.Combine("Shop", "Ctx.cs"), "using Shop.Archiv;\n" + Context((assembly is null ? "" : $"modelBuilder.ApplyConfigurationsFromAssembly({assembly});") + (theirs == "chain" ? " modelBuilder.AddStammdaten();" : ""))),
            (Path.Combine("Archiv", "ArchivCtx.cs"), Context(theirs switch
            {
                "new" => "modelBuilder.ApplyConfiguration(new KundeConfiguration());",
                "assembly" or "extension" => "modelBuilder.ApplyConfigurationsFromAssembly(typeof(ArchivCtx).Assembly);",
                "their extension" or "their new" or "their chain" or "chain" or "circle" => "modelBuilder.AddStammdaten();",
                _ => "",
            }, "Shop.Archiv", "ArchivCtx")),
            (Path.Combine("Archiv", "ModelBuilderExtensions.cs"), theirs is "their chain" or "chain" or "circle"
                ? "namespace Shop.Archiv;\npublic static class ModelBuilderExtensions\n{\n    public static void AddStammdaten(this ModelBuilder modelBuilder) => Kunden(modelBuilder);\n\n"
                  + "    private static void Kunden(ModelBuilder modelBuilder)\n    {\n        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n"
                  + (theirs == "circle" ? "        if (Again) { AddStammdaten(modelBuilder); }\n" : "") + "    }\n}\n"
                : theirs == "their new"
                ? "namespace Shop.Archiv;\npublic static class ModelBuilderExtensions\n{\n    public static void AddStammdaten(this ModelBuilder modelBuilder) =>\n        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n}\n"
                : theirs.EndsWith("extension", StringComparison.Ordinal)
                ? "namespace Shop.Archiv;\npublic static class ModelBuilderExtensions\n{\n    public static void AddStammdaten(this ModelBuilder modelBuilder) =>\n        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ModelBuilderExtensions).Assembly);\n}\n"
                : ""),
        ]);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), scan);

        Assert.Equal(changed, TextOf(plan, file)?.Contains("b.Property(k => k.Rabatt)", StringComparison.Ordinal) == true);
        Assert.Equal(!changed, plan.Notes.Any(n => n.StartsWith($"Kunde wird auch in {file}, Zeile 7 konfiguriert", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Review since 3.84.0, A: a naming convention in OnModelCreating makes KUNDEN of <c>ToTable("Kunden")</c>. Compared word for word the
    /// only configuration counted as another context's. A name of any other form does not count either where only the linked context
    /// takes the class from its assembly; where another one may have it, it still does.
    /// </summary>
    [Theory]
    [InlineData("Kunden", true, true)]
    [InlineData("tblKunde", false, true)]
    [InlineData("tblKunde", true, false)]
    public async Task A_table_named_before_a_naming_convention_does_not_rule_a_configuration_out(string table, bool otherTakesIt, bool changed)
    {
        const string registration = "modelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly);";
        using var clone = new FerretSharp.Testing.TestFolder();
        File.WriteAllText(clone.Combine("Shop.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(LongerName)] };
        var configuration = Configuration($"b.ToTable(\"{table}\");\n        " + Length);
        var scan = CodeScan.Of(clone.Path, [("Kunde.cs", Kunde), ("C.cs", configuration), ("Ctx.cs", Context(registration + "\n        OracleNames.Apply(modelBuilder);")),
            ("TestCtx.cs", Context(otherTakesIt ? registration : "", name: "TestCtx"))]);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), scan);

        Assert.Equal(changed ? configuration.Replace("100", "150", StringComparison.Ordinal) : null, TextOf(plan, "C.cs"));
        Assert.Equal(!changed, plan.Notes.Any(n => n.StartsWith("Kunde wird auch in C.cs", StringComparison.Ordinal)));
    }

    /// <summary>Review since 3.84.0, A: the sample project, which names its tables by a convention – every kind of change reaches its configuration.</summary>
    [Fact]
    public async Task Changes_of_the_sample_project_reach_its_configuration()
    {
        const string sample = "FerretSharp.SampleModel";
        var table = new TableDetails(new TableSummary(Owner, "AUFTRAG", TableKind.Table),
            [
                new("AUFTRAG_ID", "NUMBER", null, false, 9, 0, false, false, null, 1), new("STATUS", "VARCHAR2", 20, true, null, null, false, false, null, 2),
                new("NOTIZ", "CLOB", null, false, null, null, true, false, null, 3), new("BEARBEITER_ID", "NUMBER", null, false, 9, 0, true, false, null, 4),
            ], ["AUFTRAG_ID"], [], false);
        PropertyExport Property(string name, string type, string column) => new(name, type, name is "Notiz" or "BearbeiterId", false, column, null, null, null, false, null);
        var entity = new EntityExport($"{sample}.Entities.Auftrag", $"{sample}.Entities.Auftrag", false, null, "AUFTRAG", null, null, null,
            [Property("AuftragId", "int", "AUFTRAG_ID"), Property("Status", "AuftragStatus", "STATUS") with { Converter = "UpperCaseEnumConverter<AuftragStatus>", ProviderClrType = "string", MaxLength = 20 }, Property("Notiz", "string", "NOTIZ"),
             Property("BearbeiterId", "int", "BEARBEITER_ID")],
            ["AuftragId"], [], "Auftraege");
        var reader = NSubstitute.Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, TestContext.Current.CancellationToken).ReturnsForAnyArgs([table.Table]);
        reader.GetSynonymTargetsAsync(Owner, TestContext.Current.CancellationToken).ReturnsForAnyArgs(SynonymTargets.None);
        reader.GetForeignKeysAsync([], TestContext.Current.CancellationToken).ReturnsForAnyArgs([]);
        reader.GetColumnsAsync(Owner, TestContext.Current.CancellationToken).ReturnsForAnyArgs(new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["AUFTRAG"] = table.Columns });
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        var mapping = await ClrModelMapping.BuildAsync(new ModelExport(1, "8.0.0", $"{sample}.Data.AppDbContext", "options", null, [entity]), schema, TestContext.Current.CancellationToken);
        var draft = TableDraft.Of(table);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => c.Original switch
                {
                    "STATUS" => c with { Column = c.Column with { Length = 30 } },
                    "NOTIZ" => c with { Dropped = true },
                    _ => c,
                }), new ColumnDraft(null, Rabatt)],
        };
        var changes = ColumnChanges.Of(table, draft);

        var plan = EntityCodeChanges.Plan(mapping, table.Table.Ref, changes,
            CodeScan.Read(Path.Combine(Repository.Root, "samples"), EntityCodeChanges.Words(mapping.Model, entity, changes), TestContext.Current.CancellationToken));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        var configuration = TextOf(plan, Path.Combine($"{sample}.Data", "Configurations", "AuftragConfiguration.cs"));
        Assert.NotNull(configuration);
        Assert.Contains(".HasMaxLength(30);", configuration, StringComparison.Ordinal);
        Assert.Contains("builder.Property(a => a.Rabatt).HasPrecision(5, 2);", configuration, StringComparison.Ordinal);
        Assert.DoesNotContain("Notiz", configuration, StringComparison.Ordinal);
        // Its properties have a blank line between them (code review of the leftovers, 11).
        Assert.Contains("BearbeiterId { get; set; }\n\n    public decimal? Rabatt { get; set; }\n\n    public Kunde Kunde",
            TextOf(plan, Path.Combine($"{sample}.Entities", "Auftrag.cs"))!.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Auftrag wird auch in", StringComparison.Ordinal));
    }

    /// <summary>GW-6: the linked context is found for that also where it names no entity itself; another one that only registers a configuration, too (finding 2).</summary>
    [Fact]
    public async Task The_linked_context_is_read_even_if_it_does_not_name_the_entity()
    {
        var mapping = await MappingAsync();
        using var clone = new FerretSharp.Testing.TestFolder();
        File.WriteAllText(clone.Combine("Kunde.cs"), Kunde);
        File.WriteAllText(clone.Combine("Ctx.cs"), "namespace Shop;\npublic class Ctx : DbContext;\n");
        File.WriteAllText(clone.Combine("Other.cs"), Context("modelBuilder.Entity<Kunde>(b => { b.Property(k => k.Name).HasMaxLength(100); });", name: "Other"));
        File.WriteAllText(clone.Combine("Archiv.cs"), Configuration(Length, "Shop.Archiv"));
        File.WriteAllText(clone.Combine("ArchivCtx.cs"), Context("modelBuilder.ApplyConfiguration(new KundeConfiguration());", "Shop.Archiv", "ArchivCtx"));
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns.Select(LongerName)] };
        var words = EntityCodeChanges.Words(mapping.Model, mapping.EntityOf(Kunden.Table.Ref)!.Entity);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), CodeScan.Read(clone.Path, words, TestContext.Current.CancellationToken));

        Assert.Empty(plan.Files);
        Assert.Contains(plan.Notes, n => n.Contains("Archiv.cs, Zeile 7, Other.cs, Zeile 7", StringComparison.Ordinal));
    }

    /// <summary>Code review of R22, finding 4: "no configuration found" did not say that a clone below was left out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_clone_below_that_is_not_read_is_named_where_no_configuration_is_found(bool configuredHere)
    {
        var mapping = await MappingAsync();
        using var clone = new FerretSharp.Testing.TestFolder();
        File.WriteAllText(clone.Combine("Kunde.cs"), Kunde);
        Directory.CreateDirectory(clone.Combine("Data", ".git"));
        File.WriteAllText(clone.Combine(configuredHere ? "C.cs" : Path.Combine("Data", "C.cs")), Configuration(Length));
        File.WriteAllText(clone.Combine("Data", "D.cs"), "class D { }");
        var draft = TableDraft.Of(Kunden);
        draft = draft with { Columns = [.. draft.Columns, new ColumnDraft(null, Rabatt)] };
        var scan = CodeScan.Read(clone.Path, EntityCodeChanges.Words(mapping.Model, mapping.EntityOf(Kunden.Table.Ref)!.Entity), TestContext.Current.CancellationToken);

        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), scan);

        Assert.Equal(!configuredHere, plan.Notes.Contains("Data ist ein eigener Git-Klon unterhalb des Arbeits-Klons: Seine Dateien werden nicht gelesen."));
        Assert.Equal(!configuredHere, plan.Notes.Any(n => n.StartsWith("Keine Konfiguration von Kunde gefunden", StringComparison.Ordinal)));
    }

    /// <summary>GW-5: the work clone maps the new column already, under another name (its model comes with the next build): a second property on it.</summary>
    [Theory]
    [InlineData("", "b.Property(k => k.Mail).HasColumnName(\"E_MAIL\");")]
    [InlineData("[Column(\"E_MAIL\")] ", "b.HasKey(k => k.KundeId);")]
    public async Task A_column_the_code_maps_already_under_another_name_gets_no_second_property(string attribute, string statement)
    {
        var entity = Kunde[..^2] + $"    {attribute}public string? Mail {{ get; set; }}\n}}\n";

        var plan = await PlanAsync([("Kunde.cs", entity), ("C.cs", Configuration(statement))], added: Rabatt with { Name = "E_MAIL" });

        Assert.Empty(plan.Files);
        Assert.Equal(["Kunde deklariert Mail schon – es wird nicht noch einmal angelegt. Nach deinem Build kennt das Modell es."], plan.Notes);
    }

    /// <summary>GW-5: the property that has the column's name only until this change (NAME becomes FIRMA) does not keep the new NAME out.</summary>
    [Fact]
    public async Task A_new_column_with_the_name_of_one_renamed_in_the_same_change_gets_its_property()
    {
        var plan = await PlanAsync([("Kunde.cs", Kunde), ("C.cs", Configuration("b.Property(k => k.Name).HasColumnName(\"NAME\");"))], RenamedName, Rabatt with { Name = "NAME" });

        Assert.Equal(Configuration("b.Property(k => k.Name).HasColumnName(\"FIRMA\");\n        b.Property(k => k.Name2).HasColumnName(\"NAME\").HasPrecision(5, 2);"), TextOf(plan, "C.cs"));
    }

    /// <summary>GW-3: the property is in the class, its configuration is not (that file failed, or was reset in Git): the line comes now.</summary>
    [Theory]
    [InlineData("public decimal? Rabatt { get; set; }", "", true)]
    [InlineData("public decimal? Rabatt { get; set; }", "b.Property(k => k.Rabatt).HasPrecision(5, 2);", false)] // written, not built
    [InlineData("[Precision(5, 2)] public decimal? Rabatt { get; set; }", "", false)] // the user's own way
    [InlineData("public decimal? Rabatt => 0;", "", false)] // no column at all
    public async Task A_property_written_without_its_configuration_gets_the_line_later(string declared, string configured, bool written)
    {
        var configuration = Configuration(Length + configured);

        var plan = await PlanAsync([("Kunde.cs", Kunde[..^2] + $"    {declared}\n}}\n"), ("C.cs", configuration)], added: Rabatt);

        Assert.Equal(written ? configuration.Replace(Length, Length + "\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal) : null, TextOf(plan, "C.cs"));
        Assert.Null(TextOf(plan, "Kunde.cs"));
        Assert.Contains(plan.Notes, n => n.StartsWith("Kunde deklariert Rabatt schon", StringComparison.Ordinal));
    }

    /// <summary>
    /// GW-12: a property configured in a form the scan does not change was "not configured" (its length), and a rename wrote a second
    /// column name whose effect depends on the order. Named with file and line now.
    /// </summary>
    [Theory]
    [InlineData("modelBuilder.Entity<Kunde>(b => b.Property(x => x.Name).HasMaxLength(100).HasColumnName(\"NAME\"));")]
    [InlineData("var e = modelBuilder.Entity<Kunde>(); e.Property(x => x.Name).HasMaxLength(100).HasColumnName(\"NAME\");")]
    [InlineData("modelBuilder.Entity<Kunde>(b => { if (x) { b.Property(x => x.Name).HasMaxLength(100).HasColumnName(\"NAME\"); } });")]
    [InlineData("} static void Extend(this EntityTypeBuilder<Kunde> b) { b.Property(x => x.Name).HasMaxLength(100).HasColumnName(\"NAME\");")]
    [InlineData("} class K : Basis<Kunde> { void ConfigureEntity(EntityTypeBuilder<Kunde> b) => b.Property(x => x.Name).HasMaxLength(100).HasColumnName(\"NAME\"); void X() {")]
    public async Task A_property_configured_in_another_form_is_named_and_not_configured_a_second_time(string body)
    {
        IReadOnlyList<(string, string)> files = [("Kunde.cs", Kunde), ("Ctx.cs", Context(body))];

        var longer = await PlanAsync(files, LongerName);
        var renamed = await PlanAsync(files, RenamedName);
        var dropped = await PlanAsync(files, WithoutName);

        Assert.Empty(longer.Files);
        Assert.Empty(renamed.Files);
        Assert.Contains(longer.Notes, n => n.StartsWith("Name wird in Ctx.cs, Zeile 7 in einer Form konfiguriert, die FerretSharp nicht ändert", StringComparison.Ordinal));
        Assert.Contains(renamed.Notes, n => n.StartsWith("Name wird in Ctx.cs, Zeile 7 in einer Form konfiguriert, die FerretSharp nicht ändert", StringComparison.Ordinal));
        Assert.Contains(dropped.Notes, n => n.StartsWith("Name steht noch in Ctx.cs, Zeile 7: ", StringComparison.Ordinal));
        Assert.DoesNotContain(longer.Notes, n => n.Contains("konfiguriert keine Länge", StringComparison.Ordinal));
    }

    /// <summary>GW-12: a lambda parameter in parentheses is only a spelling; a builder of an owned type or another entity is not the entity's.</summary>
    [Fact]
    public async Task A_parameter_in_parentheses_is_read_and_another_builders_property_does_not_count()
    {
        var configuration = Configuration("b.Property((k) => k.Name).HasMaxLength(100);\n        b.OwnsOne(k => k.Adresse, a => a.Property(x => x.Name).HasMaxLength(7));");

        var plan = await PlanAsync([("Kunde.cs", Kunde), ("C.cs", configuration), ("O.cs", Context("modelBuilder.Entity<Auftrag>(b => b.Property(x => x.Name).HasMaxLength(9)); // Kunde"))], LongerName);

        Assert.Equal(configuration.Replace("100", "150", StringComparison.Ordinal), TextOf(plan, "C.cs"));
        Assert.Empty(plan.Notes);
    }

    /// <summary>GW-13: a property the entity inherits is not in its class – a NULL change said nothing.</summary>
    [Fact]
    public async Task A_null_change_of_an_inherited_property_is_named()
    {
        var plan = await PlanAsync([("Kunde.cs", "namespace Shop;\n\npublic class Kunde : Basis\n{\n}\n")],
            c => c.Original == "ERSTELLT_AM" ? c with { Column = c.Column with { Nullable = true } } : c);

        Assert.Empty(plan.Files);
        Assert.Equal(["ErstelltAm ist nicht in Kunde selbst deklariert (Basisklasse?) – dort bitte von Hand prüfen, ob der Typ ein ? braucht oder verliert."], plan.Notes);
    }

    /// <summary>GW-13: written and not built yet, the removed property is simply gone – no "remove it by hand" on a guess.</summary>
    [Fact]
    public async Task A_dropped_property_that_is_not_in_the_class_may_be_removed_already()
    {
        var plan = await PlanAsync([("Kunde.cs", Kunde.Replace("    public string Name { get; set; } = \"\";\n", "", StringComparison.Ordinal))], WithoutName);

        Assert.Equal(["Name ist nicht in Kunde deklariert: schon entfernt – oder in einer Basisklasse, dann bitte dort von Hand entfernen."], plan.Notes);
    }

    /// <summary>
    /// GW-14: attributes name a property as text – the compiler lets them pass, EF fails when it builds the model; a computed
    /// property is named too.
    /// </summary>
    [Fact]
    public async Task What_still_names_a_dropped_property_in_the_class_is_named()
    {
        const string entity = "namespace Shop;\n\n[Index(\"Name\")]\npublic class Kunde\n{\n    public int KundeId { get; set; }\n    public string Name { get; set; } = \"\";\n"
                              + "    [ForeignKey(\"KundeId, Name\")]\n    public Auftrag? Auftrag { get; set; }\n    public string Anzeige => KundeId + Name;\n    public string Fremd => Auftrag.Name;\n}\n";

        var plan = await PlanAsync([("Kunde.cs", entity)], WithoutName);

        Assert.Equal(
        [
            "Name steht noch in Kunde.cs, Zeile 3: Index(\"Name\")",
            "Name steht noch in Kunde.cs, Zeile 8: ForeignKey(\"KundeId, Name\")",
            "Name steht noch in Kunde.cs, Zeile 10: => KundeId + Name",
        ], plan.Notes);
    }

    /// <summary>
    /// GW-14: a navigation of another class that leads to the entity names its foreign key as text, or the navigation over it. A single
    /// navigation with a property of that name in its own class names that one; so does a navigation to another entity.
    /// </summary>
    [Fact]
    public async Task Attributes_of_other_entities_that_name_a_dropped_foreign_key_are_named()
    {
        const string entity = "namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n    public string Name { get; set; } = \"\";\n    public Firma? Firma { get; set; }\n}\n";
        const string others = "namespace Shop;\n\npublic class Firma\n{\n    [ForeignKey(\"Name\"), InverseProperty(nameof(Kunde.Firma))]\n    public ICollection<Kunde> Kunden { get; set; } = [];\n"
                              + "    [ForeignKey(\"Name\")]\n    public List<Auftrag> Auftraege { get; set; } = [];\n}\n\n"
                              + "public class Akte\n{\n    [ForeignKey(\"Name\")]\n    public Kunde? Kunde { get; set; }\n}\n\n"
                              + "public class Auftrag\n{\n    public string Name { get; set; } = \"\";\n    [ForeignKey(\"Name\")]\n    public Kunde? Kunde { get; set; }\n}\n";

        var plan = await PlanAsync([("Kunde.cs", entity), ("Firma.cs", others)], WithoutName,
            kunde: e => e with { ForeignKeys = [new ForeignKeyExport(["Name"], "Shop.Firma", ["Name"], "Firma", "Kunden", false)] });

        Assert.Equal(
        [
            "Name steht noch in Firma.cs, Zeile 5: ForeignKey(\"Name\")",
            "Firma.cs, Zeile 5 nennt die Navigation Firma: InverseProperty(nameof(Kunde.Firma)) – fällt die Navigation weg, muss auch das geändert werden.",
            "Name steht noch in Firma.cs, Zeile 13: ForeignKey(\"Name\")",
            "Die Navigation Firma nutzt Name als Fremdschlüssel – bitte von Hand anpassen.",
        ], plan.Notes);
    }

    /// <summary>GW-16: code switched off by #if is not parsed – a line there stayed without a word.</summary>
    [Fact]
    public async Task Code_switched_off_by_a_directive_that_names_the_property_is_named()
    {
        var configuration = Configuration("b.HasKey(k => k.KundeId);\n#if DEBUG\n        b.Property(k => k.Name).HasMaxLength(100);\n        b.Property(k => k.Nameszusatz).HasMaxLength(1);\n#endif");

        var plan = await PlanAsync([("Kunde.cs", Kunde), ("C.cs", configuration)], WithoutName);

        Assert.Equal(["Name steht auch in C.cs, Zeile 11, in Code, den #if hier abschaltet – bitte dort von Hand prüfen."], plan.Notes);
    }

    /// <summary>GG1: a property called @event is event in the model – renaming wrote x => x.event, and a second write added it again.</summary>
    [Fact]
    public async Task A_property_named_like_a_keyword_keeps_its_at_sign_and_is_not_added_twice()
    {
        var other = new EntityExport("Shop.Log", "Shop.Log", false, null, "LOG", null, null, null,
            [new("LogId", "int", false, false, "LOG_ID", null, null, null, false, null), new("event", "string", true, false, "EVENT", null, null, null, false, null)], ["LogId"], [], "Logs");
        var added = new ColumnInfo("EVENT", "VARCHAR2", 30, true, null, null, true, false, null, 13);
        var written = Kunde[..^2] + "    public string @event { get; set; }\n}\n";
        var configuration = Configuration("@b.Property(@class => @class.Name).HasMaxLength(100);").Replace("> b)", "> @b)", StringComparison.Ordinal);

        var first = await PlanAsync([("Kunde.cs", Kunde), ("C.cs", configuration)], added: added, extra: [other]);
        var second = await PlanAsync([("Kunde.cs", written), ("C.cs", TextOf(first, "C.cs") ?? "")], added: added, extra: [other]);

        Assert.True(first.CanWrite, string.Join("\n", first.Problems));
        Assert.Equal(written, TextOf(first, "Kunde.cs"));
        Assert.EndsWith("        @b.Property(@class => @class.@event).HasColumnName(\"EVENT\").HasMaxLength(30);\n    }\n}\n", TextOf(first, "C.cs"), StringComparison.Ordinal);
        Assert.Empty(second.Files);
        Assert.Contains("Kunde deklariert event schon", Assert.Single(second.Notes, n => n.Contains("schon", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    /// <summary>GG1: the column of a mapped @event renamed.</summary>
    [Fact]
    public async Task The_new_column_name_of_a_property_named_like_a_keyword_is_valid_code()
    {
        IReadOnlyList<ColumnInfo> columns = [.. Kunden.Columns, new("EVENT", "VARCHAR2", 30, true, null, null, true, false, null, 13)];

        var plan = await PlanAsync([("Kunde.cs", Kunde[..^2] + "    public string? @event { get; set; }\n}\n"), ("C.cs", Configuration(Length))],
            c => c.Original == "EVENT" ? c with { Column = c.Column with { Name = "EREIGNIS" } } : c, kunden: columns,
            kunde: e => e with { Properties = [.. e.Properties, new("event", "string", true, false, "EVENT", null, null, null, false, null)] });

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Configuration(Length + "\n        b.Property(k => k.@event).HasColumnName(\"EREIGNIS\");"), TextOf(plan, "C.cs"));
    }

    /// <summary>GG1: a copied navigation over such a foreign key property.</summary>
    [Fact]
    public async Task A_navigation_over_a_property_named_like_a_keyword_is_valid_code()
    {
        IReadOnlyList<ColumnInfo> columns = [.. Kunden.Columns, new("EVENT", "NUMBER", null, false, 9, 0, true, false, null, 13)];
        var mapping = await MappingAsync(kunden: columns, kunde: e => e with { Properties = [.. e.Properties, new("event", "int", true, false, "EVENT", null, null, null, false, null)] });
        var key = new ForeignKeyInfo("FK_KUNDEN_TERMIN", Kunden.Table.Ref, ["EVENT"], Termine.Table.Ref, ["TERMIN_ID"], FkSource.Declared);

        Assert.Contains(".HasForeignKey(x => x.@event);", EntityCode.Navigation(mapping, key, [key]), StringComparison.Ordinal);
    }

    /// <summary>GW-10: a partly qualified name fits every namespace with that end; C# takes the nearest one.</summary>
    [Fact]
    public void A_partly_qualified_entity_is_the_one_the_enclosing_namespaces_give()
    {
        static string Config(string ns, string name, string entity) => $"namespace {ns};\nclass {name} : IEntityTypeConfiguration<{entity}> {{ public void Configure(EntityTypeBuilder<{entity}> b) {{ }} }}\n";
        var scan = CodeScan.Of(Root,
        [
            ("1.cs", "namespace Shop.Entities;\npublic class Kunde;\n"), ("2.cs", "namespace Archiv.Entities;\npublic class Kunde;\n"),
            ("3.cs", Config("Archiv.Data", "Theirs", "Entities.Kunde")), ("4.cs", Config("Shop.Data", "Ours", "Entities.Kunde")),
            ("5.cs", Config("Archiv.Data", "Full", "global::Shop.Entities.Kunde")), ("6.cs", Config("Elsewhere", "Unknown", "Entities.Kunde")),
        ]);

        Assert.Equal(["Ours", "Full"], scan.ConfigurationsOf("Shop.Entities.Kunde").Select(s => s.ClassName));
    }

    /// <summary>
    /// A new property goes beside the others, not into a part of the class with methods, and its line into the configuration class, not
    /// beside the lines <c>OnModelCreating</c> has too – whatever the files are called.
    /// </summary>
    [Fact]
    public async Task A_new_column_goes_into_the_part_with_the_properties_and_the_configuration_class()
    {
        var properties = Kunde.Replace("public class", "public partial class", StringComparison.Ordinal);
        const string methods = "namespace Shop;\n\npublic partial class Kunde\n{\n    public string Anzeige() => Name;\n}\n";
        var context = Context("modelBuilder.Entity<Kunde>(b =>\n        {\n            b.Property(k => k.Name).IsUnicode();\n            b.Property(k => k.KundeId).ValueGeneratedNever();\n        });");

        var plan = await PlanAsync([("Kunde.Anzeige.cs", methods), ("Kunde.cs", properties), ("Ctx.cs", context), ("KundeConfiguration.cs", Configuration(Length))], added: Rabatt);

        Assert.Equal(["Kunde.cs", "KundeConfiguration.cs"], plan.Files.Select(f => f.Relative));
        Assert.Contains("    public decimal? Rabatt { get; set; }\n}", TextOf(plan, "Kunde.cs"), StringComparison.Ordinal);
        Assert.Equal(Configuration(Length + "\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);"), TextOf(plan, "KundeConfiguration.cs"));
    }

    /// <summary><c>ToView</c> names the entity's view: its configuration is not taken for that of another table.</summary>
    [Fact]
    public async Task The_configuration_of_a_view_is_the_entitys()
    {
        var configuration = Configuration("b.ToView(\"V_KUNDEN\");\n        b.Property(k => k.KundeId).ValueGeneratedNever();").Replace("<Kunde>", "<KundeView>", StringComparison.Ordinal);
        var scan = CodeScan.Of(Root, [("KundeView.cs", Kunde.Replace("class Kunde", "class KundeView", StringComparison.Ordinal)), ("C.cs", configuration)]);

        var plan = EntityCodeChanges.Plan(await MappingAsync(), View.Table.Ref, [new ColumnChange(ColumnChangeKind.Added, "RABATT", null, Rabatt)], scan);

        Assert.Equal(configuration.Replace("ValueGeneratedNever();", "ValueGeneratedNever();\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);", StringComparison.Ordinal), TextOf(plan, "C.cs"));
        Assert.Empty(plan.Notes);
    }

    /// <summary>What a dropped key column leaves to do by hand: the key, the navigation over it, a second entity on the table.</summary>
    [Fact]
    public async Task A_dropped_key_names_the_key_its_navigation_and_another_entity_on_the_table()
    {
        var plan = await PlanAsync([("Kunde.cs", Kunde)], c => c.Original == "KUNDE_ID" ? c with { Dropped = true } : c,
            extra: [new EntityExport("Shop.KundeKurz", "Shop.KundeKurz", false, null, "KUNDEN", null, null, null, [], [], [])],
            kunde: e => e with { ForeignKeys = [new(["KundeId"], "Shop.Partner", ["Id"], "Partner", null, true)] });

        Assert.Equal(
        [
            "KundeId (KUNDE_ID) gehört zum Schlüssel – HasKey bitte von Hand anpassen.",
            "Die Navigation Partner nutzt KundeId als Fremdschlüssel – bitte von Hand anpassen.",
            "Diese Tabelle bilden auch ab: KundeKurz – geändert wird nur Kunde.",
        ], plan.Notes);
    }
}
