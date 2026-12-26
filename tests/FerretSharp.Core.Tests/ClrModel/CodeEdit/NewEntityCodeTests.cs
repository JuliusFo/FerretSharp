using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>A table without entity as new files in the work clone, with DbSet and registration (WP-41, second stage).</summary>
public sealed class NewEntityCodeTests
{
    private static readonly TableDetails Auftrag = new(new TableSummary(Owner, "AUFTRAG", TableKind.Table),
    [
        new("AUFTRAG_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
        new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 2),
        new("BEZAHLT", "CHAR", 1, false, null, null, false, false, null, 3),
    ], ["AUFTRAG_ID"], [], false);

    private static readonly ForeignKeyInfo ToKunde = new("FK_AUFTRAG_KUNDE", Auftrag.Table.Ref, ["KUNDE_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared);

    private const string Sdk = "<Project Sdk=\"Microsoft.NET.Sdk\" />";

    private static void Write(TestFolder clone, string relative, string text, bool bom = false)
    {
        var path = clone.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(bom));
    }

    private static CodeChangePlan Plan(ClrModelMapping mapping, TestFolder clone, string name = "Auftrag") =>
        NewEntityCode.Plan(mapping, Auftrag, [ToKunde], name, CodeScan.Read(clone.Path, NewEntityCode.Words(mapping.Model, name), TestContext.Current.CancellationToken));

    [Fact]
    public async Task The_entity_and_its_configuration_go_where_the_projects_lie_as_their_files_are_written_and_the_context_gets_dbset_and_registration()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "Shop.Entities/Shop.Entities.csproj", Sdk);
        Write(clone, "Shop.Entities/Kunde.cs", "namespace Shop;\r\n\r\npublic class Kunde\r\n{\r\n    public string? Name { get; set; }\r\n}\r\n", bom: true);
        Write(clone, "Shop.Data/Shop.Data.csproj", Sdk);
        Write(clone, "Shop.Data/Converters/JaNeinConverter.cs", "namespace Shop.Data.Converters;\n\npublic class JaNeinConverter;\n");
        Write(clone, "Shop.Data/Configurations/KundeConfiguration.cs", """
            namespace Shop.Data.Configurations;

            public class KundeConfiguration : IEntityTypeConfiguration<Kunde>
            {
              public void Configure(EntityTypeBuilder<Kunde> builder)
              {
                builder.Property(x => x.Gesperrt).HasConversion<JaNeinConverter>();
              }
            }
            """.ReplaceLineEndings("\n"));
        var context = """
            using Microsoft.EntityFrameworkCore;
            using Shop.Data.Configurations;

            namespace Shop;

            public class Ctx : DbContext
            {
                public DbSet<Kunde> Kunden { get; set; } = null!;

                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.ApplyConfiguration(new KundeConfiguration());
                }
            }
            """.ReplaceLineEndings("\n");
        Write(clone, "Shop.Data/Ctx.cs", context);

        var plan = Plan(mapping, clone);

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        var entity = plan.Files.Single(f => f.Relative == Path.Combine("Shop.Entities", "Auftrag.cs"));
        Assert.True(entity.IsNew);
        Assert.Equal(new CodeFileFormat(CodeFileBom.Utf8, "\r\n", "    "), entity.Format);
        Assert.Equal("""
            namespace Shop;

            public class Auftrag
            {
                public long AuftragId { get; set; }
                public int KundeId { get; set; }
                public bool Bezahlt { get; set; }

                public Kunde Kunde { get; set; } = null!;
            }

            """.ReplaceLineEndings("\r\n"), entity.NewText);
        var configuration = plan.Files.Single(f => f.Relative == Path.Combine("Shop.Data", "Configurations", "AuftragConfiguration.cs"));
        Assert.Equal("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using Shop.Data.Converters;

            namespace Shop.Data.Configurations;

            public class AuftragConfiguration : IEntityTypeConfiguration<Auftrag>
            {
              public void Configure(EntityTypeBuilder<Auftrag> builder)
              {
                builder.ToTable("AUFTRAG");
                builder.HasKey(x => x.AuftragId);
                builder.Property(x => x.Bezahlt).HasConversion<JaNeinConverter>();
                builder.HasOne(x => x.Kunde).WithMany().HasForeignKey(x => x.KundeId);
              }
            }

            """.ReplaceLineEndings("\n"), configuration.NewText);
        Assert.Equal(context
                .Replace("    public DbSet<Kunde> Kunden { get; set; } = null!;\n", "    public DbSet<Kunde> Kunden { get; set; } = null!;\n    public DbSet<Auftrag> Auftrag { get; set; } = null!;\n", StringComparison.Ordinal)
                .Replace("        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n", "        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n        modelBuilder.ApplyConfiguration(new AuftragConfiguration());\n", StringComparison.Ordinal),
            plan.Files.Single(f => f.Relative.EndsWith("Ctx.cs", StringComparison.Ordinal)).NewText);
        Assert.Contains("Kunde bekommt keine Collection von Auftrag – bei Bedarf bitte von Hand ergänzen (und WithMany(x => x.…)).", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("DbSet", StringComparison.Ordinal));
    }

    /// <summary>
    /// Code review of R22, finding 7: a foreign key whose key has another type gives no navigation – the plan still told how to write
    /// its other side and added the using for it.
    /// </summary>
    [Theory]
    [InlineData("int", true)]
    [InlineData("Guid", false)]
    public async Task The_other_side_and_the_using_come_only_with_a_navigation(string keyType, bool navigation)
    {
        EntityExport Sale(string name) => new($"Sales.{name}", $"Sales.{name}", false, null, name.ToUpperInvariant(), null, null, null, [], [], [], null);
        var mapping = await MappingAsync(extra: [Sale("Angebot"), Sale("Beleg")],
            kunde: e => e with { Properties = [.. e.Properties.Select(p => p.Name == "KundeId" ? p with { ClrType = keyType } : p)] });
        using var clone = new TestFolder();
        Write(clone, "Shop/Kunde.cs", "namespace Shop;\npublic class Kunde { }\n");
        Write(clone, "Sales/Angebot.cs", "namespace Sales;\npublic class Angebot { }\n");
        Write(clone, "Sales/Beleg.cs", "namespace Sales;\npublic class Beleg { }\n");

        var plan = Plan(mapping, clone);

        var entity = plan.Files.Single(f => f.Relative == Path.Combine("Sales", "Auftrag.cs")).NewText;
        Assert.Equal(navigation, entity.Contains("public Kunde Kunde ", StringComparison.Ordinal));
        Assert.Equal(navigation, entity.Contains("using Shop;", StringComparison.Ordinal));
        Assert.Equal(navigation, plan.Notes.Any(n => n.StartsWith("Kunde bekommt keine Collection von Auftrag", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Without_configuration_classes_it_goes_beside_the_context_with_its_block_namespace_and_tabs_and_assembly_registration_needs_nothing()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "App/App.csproj", "<Project ToolsVersion=\"15.0\"><ItemGroup><Compile Include=\"Kunde.cs\" /></ItemGroup></Project>");
        Write(clone, "App/Kunde.cs", "namespace Shop\n{\n\tpublic class Kunde\n\t{\n\t}\n}\n");
        var context = "namespace Shop\n{\n\tpublic class Ctx : DbContext\n\t{\n\t\t[Display(Name = \"Kunde\")] public DbSet<Kunde> Kunden => Set<Kunde>();\n\n"
                      + "\t\tprotected override void OnModelCreating(ModelBuilder modelBuilder)\n\t\t{\n"
                      + "\t\t\tmodelBuilder.ApplyConfigurationsFromAssembly(typeof(Ctx).Assembly);\n\t\t}\n\t}\n}\n";
        Write(clone, "App/Ctx.cs", context);

        var plan = Plan(mapping, clone);

        var configuration = plan.Files.Single(f => f.Relative == Path.Combine("App", "AuftragConfiguration.cs"));
        Assert.StartsWith("using Microsoft.EntityFrameworkCore;\nusing Microsoft.EntityFrameworkCore.Metadata.Builders;\n\nnamespace Shop\n{\n\tpublic class AuftragConfiguration", configuration.NewText, StringComparison.Ordinal);
        Assert.Contains("\n\t\t\tbuilder.HasKey(x => x.AuftragId);\n", configuration.NewText, StringComparison.Ordinal);
        // the type is exchanged where it is written as a type, not in the attribute's string (review WP-41)
        Assert.Equal(context.Replace("\t\t[Display(Name = \"Kunde\")] public DbSet<Kunde> Kunden => Set<Kunde>();\n",
                "\t\t[Display(Name = \"Kunde\")] public DbSet<Kunde> Kunden => Set<Kunde>();\n\t\t[Display(Name = \"Kunde\")] public DbSet<Auftrag> Auftrag => Set<Auftrag>();\n", StringComparison.Ordinal),
            plan.Files.Single(f => f.Relative.EndsWith("Ctx.cs", StringComparison.Ordinal)).NewText);
        Assert.Contains($"{Path.Combine("App", "App.csproj")} ist kein SDK-Projekt: die neuen Dateien bitte von Hand eintragen (Compile Include).", plan.Notes);
    }

    /// <summary>
    /// Review 3.70.0, C2: without the using the context does not build, nor with a second member of the DbSet's name; a context
    /// that registers its configurations neither one by one nor from the assembly gets a note.
    /// </summary>
    [Fact]
    public async Task The_context_gets_a_using_for_another_namespace_a_free_dbset_name_and_a_note_where_it_registers_nothing()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "Shop.Entities/Shop.Entities.csproj", Sdk);
        Write(clone, "Shop.Entities/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n    public string? Name { get; set; }\n}\n");
        Write(clone, "Shop.Data/Shop.Data.csproj", Sdk);
        Write(clone, "Shop.Data/Configurations/KundeConfiguration.cs",
            "namespace Shop.Data.Configurations;\n\npublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>\n{\n    public void Configure(EntityTypeBuilder<Kunde> builder)\n    {\n    }\n}\n");
        var context = """
            using Data = Shop.Data.Configurations; // sees no name of it
            using Microsoft.EntityFrameworkCore;

            namespace Shop;

            public class Ctx : DbContext
            {
                public DbSet<Kunde> Kunden { get; set; } = null!;
                public DbSet<Kunde> Auftrag { get; set; } = null!;

                protected override void OnModelCreating(ModelBuilder model)
                {
                    model.ApplyConfiguration(new KundeConfiguration());
                }
            }
            """.ReplaceLineEndings("\n");
        Write(clone, "Shop.Data/Ctx.cs", context);

        var plan = Plan(mapping, clone);

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(context
                .Replace("using Microsoft.EntityFrameworkCore;\n", "using Microsoft.EntityFrameworkCore;\nusing Shop.Data.Configurations;\n", StringComparison.Ordinal)
                .Replace("    public DbSet<Kunde> Auftrag { get; set; } = null!;\n", "    public DbSet<Kunde> Auftrag { get; set; } = null!;\n    public DbSet<Auftrag> Auftrag2 { get; set; } = null!;\n", StringComparison.Ordinal)
                .Replace("        model.ApplyConfiguration(new KundeConfiguration());\n", "        model.ApplyConfiguration(new KundeConfiguration());\n        model.ApplyConfiguration(new AuftragConfiguration());\n", StringComparison.Ordinal),
            plan.Files.Single(f => f.Relative.EndsWith("Ctx.cs", StringComparison.Ordinal)).NewText);

        Write(clone, "Shop.Data/Ctx.cs", context.Replace("        model.ApplyConfiguration(new KundeConfiguration());\n", "", StringComparison.Ordinal));
        Assert.Contains(Plan(mapping, clone).Notes, n => n.StartsWith("AuftragConfiguration bitte von Hand in OnModelCreating eintragen", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_folder_of_the_projects_entities_can_be_chosen()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "App/App.csproj", Sdk);
        Write(clone, "App/Kunde.cs", "namespace Shop;\npublic class Kunde;\n");
        Write(clone, "App/Views/KundeView.cs", "namespace Shop;\npublic class KundeView;\n");

        var proposed = Plan(mapping, clone);
        var chosen = NewEntityCode.Plan(mapping, Auftrag, [ToKunde], "Auftrag",
            CodeScan.Read(clone.Path, NewEntityCode.Words(mapping.Model, "Auftrag"), TestContext.Current.CancellationToken), entityFolder: Path.Combine("App", "Views"));

        Assert.Equal([Path.Combine("App"), Path.Combine("App", "Views")], proposed.Places!.EntityFolders.Order(StringComparer.Ordinal));
        Assert.Equal(Path.Combine("App", "Views"), chosen.Places!.EntityFolder);
        Assert.StartsWith("namespace Shop;", chosen.Files.Single(f => f.Relative == Path.Combine("App", "Views", "Auftrag.cs")).NewText, StringComparison.Ordinal);
    }

    /// <summary>Review WP-41, K7 and K11: the name became class, file and DbSet unchecked; nullable reference types were guessed.</summary>
    [Fact]
    public async Task The_name_must_be_a_csharp_name_and_nullable_reference_types_come_from_the_project()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "Directory.Build.props", "<Project><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>");
        Write(clone, "App/App.csproj", Sdk);
        Write(clone, "App/Kunde.cs", "namespace Shop;\npublic class Kunde { public string Name { get; set; } = \"\"; }\n"); // no string? anywhere
        var table = Auftrag with { Columns = [.. Auftrag.Columns, new ColumnInfo("NOTIZ", "VARCHAR2", 40, true, null, null, true, false, null, 4)] };
        var scan = CodeScan.Read(clone.Path, NewEntityCode.Words(mapping.Model, "Auftrag"), TestContext.Current.CancellationToken);

        var invalid = NewEntityCode.Plan(mapping, table, [], "Auftrag-Alt", scan);
        var valid = NewEntityCode.Plan(mapping, table, [], "Auftrag", scan);

        Assert.Equal(["Auftrag-Alt ist kein C#-Name (Buchstaben, Ziffern und _, nicht mit einer Ziffer beginnend, kein Schlüsselwort)."], invalid.Problems);
        Assert.Contains("    public string? Notiz { get; set; }\n", valid.Files.Single(f => f.Relative == Path.Combine("App", "Auftrag.cs")).NewText, StringComparison.Ordinal);
    }

    /// <summary>Second review of WP-41, N4: a regex read &lt;Nullable&gt; from comments and conditions.</summary>
    [Theory]
    [InlineData("<Project><!-- <Nullable>disable</Nullable> --><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>", true)]
    [InlineData("<Project><PropertyGroup Condition=\"'$(X)' == 'y'\"><Nullable>enable</Nullable></PropertyGroup></Project>", null)]
    [InlineData("<Project><PropertyGroup><Nullable>enable</Nullable></PropertyGroup><PropertyGroup><Nullable>disable</Nullable></PropertyGroup></Project>", false)]
    [InlineData("not xml", null)]
    public void Nullable_reference_types_are_read_as_msbuild_reads_them(string project, bool? expected)
    {
        using var clone = new TestFolder();
        Write(clone, "Directory.Build.props", "<Project><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>");
        Write(clone, "App/App.csproj", project);

        Assert.Equal(expected, CodeProject.Nullable(clone.Path, clone.Combine("App")));
    }

    [Fact]
    public async Task A_file_or_type_that_exists_is_never_written_over()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        Write(clone, "App/App.csproj", Sdk);
        Write(clone, "App/Kunde.cs", "namespace Shop;\npublic class Kunde;\n");
        Write(clone, "App/Auftrag.cs", "namespace Shop;\npublic class Auftrag;\n");

        var plan = Plan(mapping, clone);

        Assert.False(plan.CanWrite);
        Assert.Equal(
        [
            $"{Path.Combine("App", "Auftrag.cs")} gibt es schon – die Datei wird nicht überschrieben. Bitte einen anderen Entity-Namen wählen.",
            "Den Typ Shop.Auftrag gibt es im Arbeits-Klon schon.",
        ], plan.Problems);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GG3: C# ignores an invisible character in a name – <c>Kun[U+200B]de</c> passed beside <c>Kunde</c> and
    /// was a second class of that name (CS0101). A device name is no file every Windows and git can hold.
    /// </summary>
    [Theory]
    [InlineData("Kun\u200Bde")]
    [InlineData("Kun\u200Dde")]
    [InlineData("Aux")]
    [InlineData("CON")]
    [InlineData("Lpt1")]
    public async Task An_invisible_character_or_a_device_name_is_refused(string name)
    {
        using var clone = new TestFolder();
        Write(clone, "App/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");

        var plan = Plan(await MappingAsync(), clone, name);

        Assert.Single(plan.Problems);
        Assert.Empty(plan.Files);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GD13: an enum the project uses for that column elsewhere lies in a namespace of its own – the new
    /// entity had no <c>using</c> for it (CS0246), and nothing said so. One the scan does not find is named.
    /// </summary>
    [Theory]
    [InlineData("Shop.Enums", true)]
    [InlineData("Shop", false)]
    [InlineData(null, false)]
    public async Task A_new_entity_sees_the_enums_of_its_properties(string? enumNamespace, bool hasUsing)
    {
        var mapping = await MappingAsync();
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Kunden.Columns.Single(c => c.Name == "KUNDENART")] };
        using var clone = new TestFolder();
        Write(clone, "App/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");
        if (enumNamespace is not null)
        {
            Write(clone, "App/Enums/Kundenart.cs", $"namespace {enumNamespace};\n\npublic enum Kundenart {{ Privat = 1 }}\n");
        }

        var plan = NewEntityCode.Plan(mapping, table, [], "Auftrag",
            CodeScan.Read(clone.Path, NewEntityCode.Words(mapping.Model, "Auftrag"), TestContext.Current.CancellationToken));

        var entity = plan.Files.Single(f => f.Relative == Path.Combine("App", "Auftrag.cs")).NewText;
        Assert.Contains("public Kundenart Kundenart { get; set; }", entity, StringComparison.Ordinal);
        Assert.Equal(hasUsing, entity!.StartsWith("using Shop.Enums;\n", StringComparison.Ordinal));
        Assert.Equal(enumNamespace is null, plan.Notes.Contains("Der Namespace von Kundenart ist unbekannt – das using bitte von Hand ergänzen."));
    }

    /// <summary>
    /// Review since 3.84.0, D: the key a foreign key references may be a type of the project's own that is no enum – the new entity took it
    /// over without its <c>using</c>, and nothing said so.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_entity_sees_the_type_of_the_key_it_references(bool found)
    {
        var mapping = await MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Name == "KundeId" ? p with { ClrType = "KundenNr", Converter = "KundenNrConverter", ProviderClrType = "int" } : p)],
        });
        using var clone = new TestFolder();
        Write(clone, "App/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");
        if (found)
        {
            Write(clone, "App/Values/KundenNr.cs", "namespace Shop.Values;\n\npublic readonly record struct KundenNr(int Wert);\n");
        }

        var plan = Plan(mapping, clone);

        var entity = plan.Files.Single(f => f.Relative == Path.Combine("App", "Auftrag.cs")).NewText;
        Assert.Contains("public KundenNr KundeId { get; set; }", entity, StringComparison.Ordinal);
        Assert.Equal(found, entity.StartsWith("using Shop.Values;\n", StringComparison.Ordinal));
        Assert.Equal(!found, plan.Notes.Contains("Der Namespace von KundenNr ist unbekannt – das using bitte von Hand ergänzen."));
    }

    /// <summary>A <c>global using</c> of the project, in a file that names nothing else: neither a new file nor the context gets that using again.</summary>
    [Fact]
    public async Task What_the_project_uses_globally_gets_no_using()
    {
        using var clone = new TestFolder();
        Write(clone, "App/App.csproj", Sdk);
        Write(clone, "App/GlobalUsings.cs", "global using Microsoft.EntityFrameworkCore;\nglobal using Shop.Data.Configurations;\n");
        Write(clone, "App/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");
        Write(clone, "App/Data/KundeConfiguration.cs", "namespace Shop.Data.Configurations;\n\npublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>;\n");
        const string context = "namespace Shop;\n\npublic class Ctx : DbContext\n{\n    protected override void OnModelCreating(ModelBuilder modelBuilder)\n    {\n"
                               + "        modelBuilder.ApplyConfiguration(new KundeConfiguration());\n    }\n}\n";
        Write(clone, "App/Ctx.cs", context);

        var plan = Plan(await MappingAsync(), clone);

        Assert.StartsWith("using Microsoft.EntityFrameworkCore.Metadata.Builders;\n\nnamespace Shop.Data.Configurations;\n",
            plan.Files.Single(f => f.Relative == Path.Combine("App", "Data", "AuftragConfiguration.cs")).NewText, StringComparison.Ordinal);
        Assert.StartsWith("namespace Shop;\n", plan.Files.Single(f => f.Relative == Path.Combine("App", "Ctx.cs")).NewText, StringComparison.Ordinal);
    }

    /// <summary>GD14: a converter inside a class is written with it (<c>JaNein</c> alone is CS0246) and seen where that class is; an older export names it alone.</summary>
    [Theory]
    [InlineData("Umwandlung.JaNein", true)]
    [InlineData("JaNein", false)]
    public async Task A_nested_converter_is_written_with_its_class_and_gets_the_using_of_it(string converter, bool inClass)
    {
        var mapping = await MappingAsync(kunde: e => e with
        {
            Properties = [.. e.Properties.Select(p => p.Converter == "JaNeinConverter" ? p with { Converter = converter } : p)],
        });
        using var clone = new TestFolder();
        Write(clone, "App/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");
        Write(clone, "App/Umwandlung.cs", "namespace Shop.Values;\n\npublic static class Umwandlung\n{\n    public class JaNein : ValueConverter<bool, string>;\n}\n");

        var plan = Plan(mapping, clone);

        var configuration = plan.Files.Single(f => f.Relative == Path.Combine("App", "AuftragConfiguration.cs")).NewText;
        Assert.Contains($".HasConversion<{converter}>();", configuration, StringComparison.Ordinal);
        Assert.Contains("using Shop.Values;\n", configuration, StringComparison.Ordinal);
        Assert.Equal(inClass, NewEntityCode.Words(mapping.Model, "Auftrag").Contains("Umwandlung"));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Der Namespace von", StringComparison.Ordinal));
    }

    /// <summary>Code review of the leftovers, 3: a <c>global using</c> of the project with the configurations took the using from the entity in another one.</summary>
    [Fact]
    public async Task A_global_using_counts_only_for_the_new_file_in_its_project()
    {
        using var clone = new TestFolder();
        Write(clone, "Data/Data.csproj", Sdk);
        Write(clone, "Data/GlobalUsings.cs", "global using Microsoft.EntityFrameworkCore;\nglobal using Shop.Enums;\n");
        Write(clone, "Data/KundeConfiguration.cs", "namespace Shop.Data;\n\npublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>;\n");
        Write(clone, "Entities/Entities.csproj", Sdk);
        Write(clone, "Entities/Kunde.cs", "namespace Shop;\n\npublic class Kunde\n{\n}\n");
        Write(clone, "Entities/Kundenart.cs", "namespace Shop.Enums;\n\npublic enum Kundenart { Privat = 1 }\n");
        var mapping = await MappingAsync();
        var table = Auftrag with { Columns = [.. Auftrag.Columns, Kunden.Columns.Single(c => c.Name == "KUNDENART")] };

        var plan = NewEntityCode.Plan(mapping, table, [], "Auftrag",
            CodeScan.Read(clone.Path, NewEntityCode.Words(mapping.Model, "Auftrag"), TestContext.Current.CancellationToken));

        Assert.StartsWith("using Shop.Enums;\n", plan.Files.Single(f => f.Relative == Path.Combine("Entities", "Auftrag.cs")).NewText, StringComparison.Ordinal);
        Assert.StartsWith("using Microsoft.EntityFrameworkCore.Metadata.Builders;\n", plan.Files.Single(f => f.Relative == Path.Combine("Data", "AuftragConfiguration.cs")).NewText, StringComparison.Ordinal);
    }
}
