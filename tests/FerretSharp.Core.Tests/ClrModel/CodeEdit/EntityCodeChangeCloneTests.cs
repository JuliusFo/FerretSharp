using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// Changes planned over a work clone on disk, as the app reads it (code review of the leftovers, 2026-12-26): only the files that hold
/// one of <see cref="EntityCodeChanges.Words"/> are there, each in its project.
/// </summary>
public sealed class EntityCodeChangeCloneTests
{
    private static readonly ColumnInfo Rabatt = new("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 13);

    private const string Kunde = "namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n    public string Name { get; set; } = \"\";\n}\n";

    private const string Length = "b.Property(k => k.Name).HasMaxLength(100);";

    private const string Lambda = "modelBuilder.Entity<Kunde>(b =>\n        {\n            " + Length + "\n        });";

    private static readonly EntityExport Auto = new("Shop.Auto", "Shop.Auto", false, null, "AUTO", null, null, null,
        [
            new("Farbe", "Farbe", false, false, "FARBE", null, null, "int", false, [new("A", "1", "1")]),
            new("Art", "Kundenart", false, false, "ART", null, null, "int", false, [new("A", "1", "1")]),
        ], ["Farbe"], [], "Autos");

    private static string Configuration(string statements, string ns = "Shop.Archiv") =>
        $"using Shop;\n\nnamespace {ns};\n\npublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>\n{{\n    public void Configure(EntityTypeBuilder<Kunde> b)\n    {{\n        {statements}\n    }}\n}}\n";

    private static string Context(string body, string ns = "Shop", string name = "Ctx") =>
        $"namespace {ns};\n\npublic class {name} : DbContext\n{{\n    protected override void OnModelCreating(ModelBuilder modelBuilder)\n    {{\n        {body}\n    }}\n}}\n";

    private static string Setup(string name, string body, string ns = "Shop", string method = "Configure") =>
        $"namespace {ns};\n\npublic static class {name}\n{{\n    public static void {method}(ModelBuilder modelBuilder)\n    {{\n        {body}\n    }}\n}}\n";

    private static ColumnInfo Number(string name) => new(name, "NUMBER", null, false, 2, 0, false, false, null, 13);

    /// <param name="files">Path with <c>/</c> and text; each top folder is a project.</param>
    private static async Task<CodeChangePlan> PlanAsync(ColumnInfo column, params (string Path, string Text)[] files)
    {
        using var clone = new TestFolder();
        foreach (var (path, text) in files)
        {
            var project = path.Split('/')[0];
            Directory.CreateDirectory(Path.GetDirectoryName(clone.Combine(path.Split('/')))!);
            File.WriteAllText(clone.Combine(project, project + ".csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(clone.Combine(path.Split('/')), text);
        }

        var mapping = await MappingAsync(extra: [Auto]);
        var changes = ColumnChanges.Of(Kunden, TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, column)] });
        var words = EntityCodeChanges.Words(mapping.Model, mapping.EntityOf(Kunden.Table.Ref)!.Entity, changes);
        var plan = EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, changes, CodeScan.Read(clone.Path, words, TestContext.Current.CancellationToken));
        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        return plan;
    }

    private static string? TextOf(CodeChangePlan plan, string path) => plan.Files.SingleOrDefault(f => f.Relative == Path.Combine(path.Split('/')))?.NewText;

    /// <summary>The configuration at <paramref name="path"/> is another context's: named, not changed.</summary>
    private static void AssertOnlyNamed(CodeChangePlan plan, string path)
    {
        Assert.Null(TextOf(plan, path));
        Assert.Contains(plan.Notes, n => n.StartsWith($"Kunde wird auch in {Path.Combine(path.Split('/'))}, Zeile 7 konfiguriert", StringComparison.Ordinal));
    }

    /// <summary>1: a helper that names neither the entity nor a context was not read, and the other context's class counted as possible.</summary>
    [Fact]
    public async Task A_helper_that_only_takes_the_model_builder_is_read()
    {
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde), ("Shop/Ctx.cs", Context("")),
            ("Archiv/ArchivCtx.cs", Context("modelBuilder.AddStammdaten();", "Shop.Archiv", "ArchivCtx")),
            ("Archiv/ModelBuilderExtensions.cs", "namespace Shop.Archiv;\npublic static class ModelBuilderExtensions\n{\n    public static void AddStammdaten(this ModelBuilder modelBuilder) => Kunden(modelBuilder);\n\n"
                + "    private static void Kunden(ModelBuilder modelBuilder)\n    {\n        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n    }\n}\n"),
            ("Archiv/KundeConfiguration.cs", Configuration(Length)));

        AssertOnlyNamed(plan, "Archiv/KundeConfiguration.cs");
    }

    /// <summary>2: with a predicate the linked context takes some classes of its assembly – which, the table a class names still tells.</summary>
    [Fact]
    public async Task A_class_of_an_assembly_taken_with_a_predicate_is_not_surely_the_linked_contexts()
    {
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde),
            ("Shop/Ctx.cs", Context("modelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly, t => t.Namespace == \"Shop.Data\");\n        " + Lambda)),
            ("Shop/Archiv/ArchivCtx.cs", Context("foreach (var t in Types.In(\"Shop.Archiv\")) { modelBuilder.ApplyConfiguration((dynamic)Activator.CreateInstance(t)!); }", "Shop.Archiv", "ArchivCtx")),
            ("Shop/Archiv/KundeConfiguration.cs", Configuration("b.ToTable(\"KUNDEN_ALT\");\n        " + Length)));

        AssertOnlyNamed(plan, "Shop/Archiv/KundeConfiguration.cs");
        Assert.Contains("b.Property(k => k.Rabatt).HasPrecision(5, 2);", TextOf(plan, "Shop/Ctx.cs"), StringComparison.Ordinal);
    }

    /// <summary>4: two setup classes with a method of the same name were taken for one, so the linked context seemed to call both.</summary>
    [Theory]
    [InlineData("ArchivModel.Configure(modelBuilder);")]
    [InlineData("Shop.Archiv.ArchivModel.Configure(modelBuilder);")]
    public async Task Methods_of_the_same_name_on_two_classes_are_two(string call)
    {
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde), ("Shop/Ctx.cs", Context("ShopModel.Configure(modelBuilder);")), ("Shop/ShopModel.cs", Setup("ShopModel", Lambda)),
            ("Shop/Archiv/ArchivCtx.cs", Context(call, "Shop.Archiv", "ArchivCtx")),
            ("Shop/Archiv/ArchivModel.cs", Setup("ArchivModel", "modelBuilder.ApplyConfiguration(new KundeConfiguration());", "Shop.Archiv")),
            ("Shop/Archiv/KundeConfiguration.cs", Configuration(Length)));

        AssertOnlyNamed(plan, "Shop/Archiv/KundeConfiguration.cs");
        Assert.Contains("b.Property(k => k.Rabatt).HasPrecision(5, 2);", TextOf(plan, "Shop/ShopModel.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Second pass, 3: the linked context calls its own setup through a <c>using static</c>, an alias or from <c>global::</c> – by the name
    /// alone it seemed to call the other one's, too.
    /// </summary>
    [Theory]
    [InlineData("using static Shop.ShopModel;\n", "Configure(modelBuilder);")]
    [InlineData("using SM = Shop.ShopModel;\n", "SM.Configure(modelBuilder);")]
    [InlineData("", "global::Shop.ShopModel.Configure(modelBuilder);")]
    public async Task A_setup_called_in_another_way_is_the_one_it_names(string usings, string call)
    {
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde), ("Shop/Ctx.cs", usings + Context(call)), ("Shop/ShopModel.cs", Setup("ShopModel", Lambda)),
            ("Shop/Archiv/ArchivCtx.cs", Context("ArchivModel.Configure(modelBuilder);", "Shop.Archiv", "ArchivCtx")),
            ("Shop/Archiv/ArchivModel.cs", Setup("ArchivModel", "modelBuilder.ApplyConfiguration(new KundeConfiguration());", "Shop.Archiv")),
            ("Shop/Archiv/KundeConfiguration.cs", Configuration(Length)));

        AssertOnlyNamed(plan, "Shop/Archiv/KundeConfiguration.cs");
        Assert.Contains("b.Property(k => k.Rabatt).HasPrecision(5, 2);", TextOf(plan, "Shop/ShopModel.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Second pass, 4: the linked context has the class through a setup that inherits the method, or through a property named like another
    /// type of the clone. Its own configuration was only named.
    /// </summary>
    [Theory]
    [InlineData("new ShopSetup().Configure(modelBuilder);", "")]
    [InlineData("ShopSetup.Configure(modelBuilder);", "")]
    [InlineData("Setup.Configure(modelBuilder);", "    BaseSetup Setup { get; } = new();\n")]
    [InlineData("Setup.Configure(modelBuilder);", "    private readonly BaseSetup Setup = new();\n")]
    public async Task A_setup_reached_through_a_derived_class_or_a_value_is_called(string call, string member)
    {
        var context = Context(call);
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde), ("Shop/Ctx.cs", context[..context.LastIndexOf('}')] + member + "}\n"),
            ("Shop/TestCtx.cs", Context("new BaseSetup().Configure(modelBuilder);", name: "TestCtx")),
            ("Shop/BaseSetup.cs", "namespace Shop;\n\npublic class BaseSetup\n{\n    public void Configure(ModelBuilder modelBuilder)\n    {\n        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n    }\n}\n"),
            ("Shop/ShopSetup.cs", "namespace Shop;\n\npublic class ShopSetup : BaseSetup\n{\n    public ModelBuilder? Last { get; set; }\n}\n"),
            ("Shop/Setup.cs", "namespace Shop;\n\npublic class Setup\n{\n    public ModelBuilder? Last { get; set; }\n}\n"),
            ("Shop/KundeConfiguration.cs", Configuration(Length, "Shop")));

        Assert.Contains("b.Property(k => k.Rabatt).HasPrecision(5, 2);", TextOf(plan, "Shop/KundeConfiguration.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Second pass, 2: two contexts each take some classes of one assembly. Which has a class that names no table is not known: the
    /// other one's got the line, beside a lambda of the linked context or as the "second half" of its configuration.
    /// </summary>
    [Theory]
    [InlineData("", true)] // a lambda in the linked context
    [InlineData("", false)]
    [InlineData("b.ToTable(\"KUNDEN\");\n        ", false)] // the linked context's class says it
    public async Task Classes_two_contexts_take_with_a_predicate_are_only_named_without_a_table(string table, bool lambda)
    {
        List<(string, string)> files =
        [
            ("Shop/Kunde.cs", Kunde), ("Shop/Ctx.cs", Context("modelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly, t => t.Namespace == \"Shop.Data\");" + (lambda ? "\n        " + Lambda : ""))),
            ("Shop/Archiv/ArchivCtx.cs", Context("modelBuilder.ApplyConfigurationsFromAssembly(typeof(ArchivCtx).Assembly, t => t.Namespace == \"Shop.Archiv\");", "Shop.Archiv", "ArchivCtx")),
            ("Shop/Archiv/KundeArchivConfiguration.cs", Configuration(Length + "\n        b.Property(k => k.KundeId);").Replace("class Kunde", "class KundeArchiv", StringComparison.Ordinal)),
        ];
        if (!lambda)
        {
            files.Add(("Shop/Data/KundeConfiguration.cs", Configuration(table + Length, "Shop.Data")));
        }

        var plan = await PlanAsync(Rabatt, [.. files]);

        Assert.Null(TextOf(plan, "Shop/Archiv/KundeArchivConfiguration.cs"));
        Assert.Contains(plan.Notes, n => n.StartsWith("Kunde wird auch in ", StringComparison.Ordinal) && n.Contains("KundeArchivConfiguration.cs, Zeile 7", StringComparison.Ordinal));
        Assert.Equal(lambda, TextOf(plan, "Shop/Ctx.cs")?.Contains("b.Property(k => k.Rabatt)", StringComparison.Ordinal) == true);
        Assert.Equal(table.Length > 0, TextOf(plan, "Shop/Data/KundeConfiguration.cs")?.Contains("b.Property(k => k.Rabatt)", StringComparison.Ordinal) == true);
    }

    /// <summary>5: an overload only the other overload calls, that one through a delegate: nobody known calls it, no other context either.</summary>
    [Fact]
    public async Task An_overload_nobody_recognizable_calls_may_be_the_linked_contexts()
    {
        var plan = await PlanAsync(Rabatt, ("Shop/Kunde.cs", Kunde),
            ("Shop/Ctx.cs", Context("Action<ModelBuilder> setup = Setup.AddStammdaten;\n        setup(modelBuilder);")), ("Shop/TestCtx.cs", Context("", name: "TestCtx")),
            ("Shop/Setup.cs", "namespace Shop;\npublic static class Setup\n{\n    public static void AddStammdaten(ModelBuilder b) => AddStammdaten(b, null);\n    public static void AddStammdaten(ModelBuilder b, string? schema)\n    {\n"
                + "        b.ApplyConfiguration(new KundeConfiguration());\n    }\n}\n"),
            ("Shop/KundeConfiguration.cs", Configuration(Length, "Shop")));

        Assert.Contains("b.Property(k => k.Rabatt).HasPrecision(5, 2);", TextOf(plan, "Shop/KundeConfiguration.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// 3, 7: what another project uses globally, or another file of the class, the file with the new property does not see (CS0246). Its
    /// own project's global using is enough.
    /// </summary>
    [Theory]
    [InlineData("FARBE", "Web/GlobalUsings.cs", true)]
    [InlineData("FARBE", "Shop/GlobalUsings.cs", false)]
    [InlineData("ART", null, true)] // the base class has the enum, with a using of its own
    public async Task A_using_counts_only_where_the_new_property_stands(string column, string? globalUsings, bool written)
    {
        List<(string, string)> files =
        [
            ("Shop/Kunde.cs", Kunde.Replace("class Kunde", "class Kunde : KundeBasis", StringComparison.Ordinal)),
            ("Shop/KundeBasis.cs", "using Shop.Enums;\n\nnamespace Shop;\n\npublic class KundeBasis\n{\n    public Kundenart Kundenart { get; set; }\n}\n"),
            ("Shop/Enums.cs", "namespace Shop.Enums;\n\npublic enum Farbe { A = 1 }\n\npublic enum Kundenart { A = 1 }\n"),
        ];
        if (globalUsings is not null)
        {
            files.Add((globalUsings, "global using Shop.Enums;\n"));
        }

        var plan = await PlanAsync(Number(column), [.. files]);

        Assert.Equal(written, TextOf(plan, "Shop/Kunde.cs")!.StartsWith("using Shop.Enums;\n", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Der Namespace von", StringComparison.Ordinal));
    }

    /// <summary>The using goes above everything where the file has none, or its own only inside the namespace.</summary>
    [Fact]
    public async Task A_using_goes_above_a_head_comment_and_directives()
    {
        const string head = "// head\n#nullable enable\n#pragma warning disable CS1591\nnamespace Shop\n{\n    using System;\n    public class Kunde\n    {\n        public int KundeId { get; set; }\n";

        var plan = await PlanAsync(Number("FARBE"), ("Shop/Kunde.cs", head + "    }\n}\n"), ("Shop/Farbe.cs", "namespace Shop.Enums;\n\npublic enum Farbe { A = 1 }\n"));

        Assert.Equal("using Shop.Enums;\n\n" + head + "        public Farbe Farbe { get; set; }\n    }\n}\n", TextOf(plan, "Shop/Kunde.cs"));
    }
}
