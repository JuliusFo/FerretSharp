using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using static FerretSharp.Core.Tests.ClrModel.CodeGenerationModel;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// Where new and removed lines go in the user's files (deep review 3.84.0 code-write, GW-1, GW-2, GW-15): beside each other, where
/// a block closes on the same line, behind a comment – always in the class or block they belong to.
/// </summary>
public sealed class CodeChangePlacementTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "work-clone");

    private static readonly ColumnInfo Rabatt = new("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 13);

    private static readonly string Configuration =
        "namespace Shop;\n\nclass C : IEntityTypeConfiguration<Kunde>\n{\n    public void Configure(EntityTypeBuilder<Kunde> b)\n    {\n        b.Property(k => k.Name).HasMaxLength(100);\n    }\n}\n";

    /// <summary>KUNDEN without <paramref name="dropped"/>, with RABATT if <paramref name="add"/>.</summary>
    private static async Task<CodeChangePlan> PlanAsync(string entity, string configuration, bool add, params string[] dropped)
    {
        var mapping = await MappingAsync();
        var draft = TableDraft.Of(Kunden);
        draft = draft with
        {
            Columns = [.. draft.Columns.Select(c => dropped.Contains(c.Original) ? c with { Dropped = true } : c), .. add ? [new ColumnDraft(null, Rabatt)] : Array.Empty<ColumnDraft>()],
        };
        return EntityCodeChanges.Plan(mapping, Kunden.Table.Ref, ColumnChanges.Of(Kunden, draft), CodeScan.Of(Root, [("Kunde.cs", entity), ("Ctx.cs", configuration)]));
    }

    private static string TextOf(CodeChangePlan plan, string file) => plan.Files.SingleOrDefault(f => f.Relative == file)?.NewText ?? "(not changed)";

    /// <summary>GW-1: with blank lines between the properties two removals took the same one, a new property landed in a removed one – "overlap".</summary>
    [Theory]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Name { get; set; }\n\n    public string Notiz { get; set; }\n", false,
        "    public int KundeId { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Name { get; set; }\n\n    public string Notiz { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", false,
        "    public int KundeId { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Notiz { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", true,
        "    public int KundeId { get; set; }\n\n    public decimal? Rabatt { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Notiz { get; set; }\n", true,
        "    public int KundeId { get; set; }\n\n    public decimal? Rabatt { get; set; }\n", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Name { get; set; }\n\n    public string Notiz { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", true,
        "    public int KundeId { get; set; }\n\n    public decimal? Rabatt { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }\n    public string Name { get; set; }\n\n    public string Notiz { get; set; }\n    public List<Auftrag> Auftraege { get; set; }\n", false,
        "    public int KundeId { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")] // the groups stay apart
    [InlineData("    public string Name { get; set; }\n\n    public string Notiz { get; set; }\n    public List<Auftrag> Auftraege { get; set; }\n", false,
        "    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")]
    // On one line (code review of R22, finding 6): both took the spaces between them – "overlap".
    [InlineData("    public int KundeId { get; set; }\n\n    // both\n    public string Name { get; set; }     public string Notiz { get; set; } // old\n\n    public List<Auftrag> Auftraege { get; set; }\n", false,
        "    public int KundeId { get; set; }\n\n    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }  public string Name { get; set; }  public string Notiz { get; set; }\n", false,
        "    public int KundeId { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public string Name { get; set; }  public string Notiz { get; set; }  public int KundeId { get; set; }\n", false,
        "    public int KundeId { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public int KundeId { get; set; }  public string Name { get; set; }\n    public string Notiz { get; set; }  public List<Auftrag> Auftraege { get; set; }\n", false,
        "    public int KundeId { get; set; }\n    public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")] // two lines stay two
    [InlineData("    public string Name { get; set; }  public string Notiz { get; set; }\n", true,
        "    public decimal? Rabatt { get; set; }\n", "NAME", "NOTIZ")]
    [InlineData("    public string Name { get; set; }  public string Notiz { get; set; }  public List<Auftrag> Auftraege { get; set; }\n", true,
        "     public decimal? Rabatt { get; set; }  public List<Auftrag> Auftraege { get; set; }\n", "NAME", "NOTIZ")] // spaces too many, all in its place
    public async Task Neighbouring_removals_and_a_new_property_share_the_blank_lines_between_them(string members, bool add, string expected, params string[] dropped)
    {
        string Class(string body) => $"namespace Shop;\n\npublic class Kunde\n{{\n{body}}}\n";

        var plan = await PlanAsync(Class(members), "// nothing\n", add, dropped);

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Class(expected), TextOf(plan, "Kunde.cs"));
    }

    /// <summary>
    /// Seen in the app (code review, 11): in a class with a blank line between all its properties a new one stuck to the one above, which
    /// has a doc comment, before a navigation. Where most stand close, it does too.
    /// </summary>
    [Theory]
    [InlineData("    public int KundeId { get; set; }\n\n    /// <summary>Who.</summary>\n    public string Name { get; set; }\n", "\n    public Kunde Werber { get; set; }\n", true)]
    [InlineData("    public int KundeId { get; set; }\n\n    public string Name { get; set; }\n", "", true)]
    [InlineData("    public int KundeId { get; set; }\n    public string Name { get; set; }\n", "\n    public Kunde Werber { get; set; }\n", false)]
    public async Task A_new_property_keeps_the_distance_the_properties_have(string above, string below, bool blank)
    {
        string Class(string body) => $"namespace Shop;\n\npublic class Kunde\n{{\n{body}}}\n";

        var plan = await PlanAsync(Class(above + below), "// nothing\n", add: true);

        Assert.Equal(Class(above + (blank ? "\n" : "") + "    public decimal? Rabatt { get; set; }\n" + below), TextOf(plan, "Kunde.cs"));
    }

    /// <summary>GW-1: the same between configuration statements.</summary>
    [Fact]
    public async Task Neighbouring_removals_of_statements_and_a_new_one_share_the_blank_lines_between_them()
    {
        var configuration = Configuration.Replace("        b.Property(k => k.Name).HasMaxLength(100);\n",
            "        b.ToTable(\"KUNDEN\");\n\n        b.Property(k => k.Name).HasMaxLength(100);\n\n        b.Property(k => k.Notiz).HasMaxLength(9);\n", StringComparison.Ordinal);

        var plan = await PlanAsync("namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n}\n", configuration, add: true, "NAME", "NOTIZ");

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Configuration.Replace("        b.Property(k => k.Name).HasMaxLength(100);\n",
            "        b.ToTable(\"KUNDEN\");\n\n        b.Property(k => k.Rabatt).HasPrecision(5, 2);\n", StringComparison.Ordinal), TextOf(plan, "Ctx.cs"));
    }

    /// <summary>GW-2: behind the line was behind the class where its brace closes on the same line; a comment over several lines took the property in.</summary>
    [Theory]
    [InlineData("public class Kunde { public int KundeId { get; set; } }", "public class Kunde { public int KundeId { get; set; } public decimal? Rabatt { get; set; } }")]
    [InlineData("public class Kunde { }", "public class Kunde { public decimal? Rabatt { get; set; } }")]
    [InlineData("public class Kunde\n{\n    public int KundeId { get; set; } /* old:\n    more */\n}", "public class Kunde\n{\n    public int KundeId { get; set; } /* old:\n    more */\n    public decimal? Rabatt { get; set; }\n}")]
    [InlineData("public class Kunde\n{\n    public int KundeId { get; set; } /* the key */ // yes\n}", "public class Kunde\n{\n    public int KundeId { get; set; } /* the key */ // yes\n    public decimal? Rabatt { get; set; }\n}")]
    [InlineData("public class Kunde\n{ // the customer\n}", "public class Kunde\n{ // the customer\n    public decimal? Rabatt { get; set; }\n}")]
    public async Task A_new_property_stays_in_the_class_whatever_follows_on_the_line(string declared, string expected)
    {
        var plan = await PlanAsync($"namespace Shop;\n\n{declared}\n", Configuration, add: true);

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal($"namespace Shop;\n\n{expected}\n", TextOf(plan, "Kunde.cs"));
    }

    /// <summary>GW-2: a class without braces has no place for a property.</summary>
    [Fact]
    public async Task A_class_without_a_body_is_a_problem()
    {
        var plan = await PlanAsync("namespace Shop;\n\npublic class Kunde : Basis;\n", Configuration, add: true);

        Assert.False(plan.CanWrite);
        Assert.Equal(["Shop.Kunde hat keinen Rumpf in geschweiften Klammern – nichts wird geschrieben. Bitte zuerst ergänzen."], plan.Problems);
    }

    /// <summary>GW-2: the line went behind the lambda or method that closes on the same line – into code where its builder does not exist.</summary>
    [Theory]
    [InlineData("modelBuilder.Entity<Kunde>(b => { b.HasKey(k => k.KundeId); b.Property(k => k.Name).HasMaxLength(50); });",
        "modelBuilder.Entity<Kunde>(b => { b.HasKey(k => k.KundeId); b.Property(k => k.Name).HasMaxLength(50); b.Property(k => k.Rabatt).HasPrecision(5, 2); });")]
    [InlineData("modelBuilder.Entity<Kunde>(b => { });", "modelBuilder.Entity<Kunde>(b => { b.Property(x => x.Rabatt).HasPrecision(5, 2); });")]
    public async Task A_new_configuration_line_stays_in_its_block_whatever_follows_on_the_line(string statement, string expected)
    {
        string Context(string body) => $"namespace Shop;\n\nclass Ctx : DbContext\n{{\n    protected override void OnModelCreating(ModelBuilder modelBuilder)\n    {{\n        {body}\n    }}\n}}\n";

        var plan = await PlanAsync("namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n}\n", Context(statement), add: true);

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(Context(expected), TextOf(plan, "Ctx.cs"));
    }

    /// <summary>GW-2: a property before a class, outside any type, is no syntax error to Roslyn (CS0116 comes with binding) – the guard counts it.</summary>
    [Fact]
    public void A_property_outside_a_type_counts_as_an_error_of_the_result()
    {
        Assert.Single(CodeScan.SyntaxErrors(CodeScan.Parse("namespace Shop;\npublic int Id { get; set; }\npublic class Kunde { }\n")));
        Assert.Empty(CodeScan.SyntaxErrors(CodeScan.Parse("namespace Shop;\npublic class Kunde { public int Id { get; set; } }\n")));
    }

    /// <summary>
    /// GW-2: of two DbSets on one line both were copied (CS0102). GW-15: entities and configurations in one namespace the context
    /// does not see gave its using twice (CS0105).
    /// </summary>
    [Fact]
    public async Task The_context_gets_only_the_new_dbset_and_one_using_for_entity_and_configuration()
    {
        var mapping = await MappingAsync();
        using var clone = new TestFolder();
        File.WriteAllText(clone.Combine("App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(clone.Combine("Kunde.cs"), "namespace Shop.Model;\npublic class Kunde;\n");
        const string context = "using Microsoft.EntityFrameworkCore;\n\nnamespace Shop\n{\n    public class Ctx : DbContext\n    {\n"
                               + "        public DbSet<Kunde> Kunden { get; set; } public DbSet<Termin> Termine { get; set; }\n\n"
                               + "        protected override void OnModelCreating(ModelBuilder modelBuilder)\n        {\n            modelBuilder.ApplyConfiguration(new KundeConfiguration());\n        }\n    }\n}\n";
        File.WriteAllText(clone.Combine("Ctx.cs"), context);
        File.WriteAllText(clone.Combine("KundeConfiguration.cs"), "namespace Shop.Model;\npublic class KundeConfiguration : IEntityTypeConfiguration<Kunde>;\n");
        var model = mapping.Model with { Entities = [.. mapping.Model.Entities.Select(e => e with { ClrType = e.ClrType.Replace("Shop.", "Shop.Model.", StringComparison.Ordinal) })] };
        var table = Termine with { Table = new TableSummary(Owner, "AUFTRAG", TableKind.Table) };
        var schemaOnly = await ClrModelMapping.BuildAsync(model, await SchemaAsync(), TestContext.Current.CancellationToken);

        var plan = NewEntityCode.Plan(schemaOnly, table, [], "Auftrag", CodeScan.Read(clone.Path, NewEntityCode.Words(model, "Auftrag"), TestContext.Current.CancellationToken));

        Assert.True(plan.CanWrite, string.Join("\n", plan.Problems));
        Assert.Equal(context
            .Replace("using Microsoft.EntityFrameworkCore;\n", "using Microsoft.EntityFrameworkCore;\nusing Shop.Model;\n", StringComparison.Ordinal)
            .Replace("Termine { get; set; }\n", "Termine { get; set; }\n        public DbSet<Auftrag> Auftrag { get; set; }\n", StringComparison.Ordinal)
            .Replace("new KundeConfiguration());\n", "new KundeConfiguration());\n            modelBuilder.ApplyConfiguration(new AuftragConfiguration());\n", StringComparison.Ordinal),
            TextOf(plan, "Ctx.cs"));
    }
}
