using System.Globalization;
using System.Text;

namespace FerretSharp.LargeModel;

/// <summary>
/// The C# side: solution, entities, configurations, context and one service per area. What every project of this style needs
/// – package versions, base class, converters, naming convention – is taken from the sample, so it is maintained once.
/// </summary>
internal sealed class ProjectWriter(ModelPlan plan, string samples, string output)
{
    private const string Root = "FerretSharp.LargeModel";
    private const string SampleRoot = "FerretSharp.SampleModel";

    public void Write()
    {
        CopySample("Directory.Build.props", "Directory.Build.props");
        CopySample("Directory.Packages.props", "Directory.Packages.props");
        foreach (var file in new[]
                 {
                     $"{SampleRoot}.Entities/{SampleRoot}.Entities.csproj", $"{SampleRoot}.Entities/Stammdaten.cs",
                     $"{SampleRoot}.Data/{SampleRoot}.Data.csproj", $"{SampleRoot}.Data/OracleNamingConvention.cs",
                     $"{SampleRoot}.Data/Converters/JaNeinConverter.cs", $"{SampleRoot}.Data/Converters/UpperCaseEnumConverter.cs",
                     $"{SampleRoot}.Services/{SampleRoot}.Services.csproj",
                 })
        {
            CopySample(file, file.Replace(SampleRoot, Root, StringComparison.Ordinal));
        }

        Save($"{Root}.slnx", $"""
            <Solution>
              <Project Path="{Root}.Data/{Root}.Data.csproj" />
              <Project Path="{Root}.Entities/{Root}.Entities.csproj" />
              <Project Path="{Root}.Services/{Root}.Services.csproj" />
            </Solution>

            """);

        var usings = string.Concat(plan.Areas.Select(a => $"global using {Root}.Entities.{a};\n"));
        foreach (var project in new[] { "Entities", "Data", "Services" })
        {
            Save($"{Root}.{project}/GlobalUsings.cs", usings);
        }

        foreach (var area in plan.Areas)
        {
            var entities = plan.Entities.Where(e => e.Area == area).ToList();
            Save($"{Root}.Entities/{area}/{area}Enums.cs", Enums(area));
            Save($"{Root}.Services/{area}Service.cs", Service(area, entities));
            foreach (var entity in entities)
            {
                Save($"{Root}.Entities/{area}/{entity.Name}.cs", Entity(entity));
                Save($"{Root}.Data/Configurations/{area}/{entity.Name}Configuration.cs", Configuration(entity));
            }
        }

        Save($"{Root}.Data/LargeDbContext.cs", Context());
    }

    private static string Enums(string area) => $$"""
        using System.ComponentModel.DataAnnotations;

        namespace {{Root}}.Entities.{{area}};

        /// <summary>In the database as text in upper case.</summary>
        public enum {{area}}Status
        {
            Neu,
            Aktiv,

            [Display(Name = "Erledigt ({{area}})")]
            Erledigt,
        }

        /// <summary>In the database as a number.</summary>
        public enum {{area}}Prioritaet
        {
            Niedrig = 1,
            Normal = 2,
            Hoch = 3,
        }

        """;

    private static string Entity(EntityPlan entity)
    {
        var members = new List<string>();
        if (!entity.IsMasterData)
        {
            members.Add($"public int {entity.Key} {{ get; set; }}");
        }

        members.AddRange(entity.Properties.Select(p => p is { Type: "string", Required: true }
            ? $"public string {p.Name} {{ get; set; }} = \"\";"
            : $"public {p.Type}{(p.Required ? "" : "?")} {p.Name} {{ get; set; }}"));
        members.AddRange(entity.References.Select(r => $"public int? {r.Property} {{ get; set; }}"));
        members.AddRange(entity.References.Select(r => $"public {r.Target.Name}? {r.Target.Name} {{ get; set; }}"));
        members.AddRange(entity.Collections.Select(c => $"public List<{c.Entity.Name}> {c.Name} {{ get; set; }} = [];"));
        return $$"""
            namespace {{Root}}.Entities.{{entity.Area}};

            public class {{entity.Name}}{{(entity.IsMasterData ? " : Stammdaten" : "")}}
            {
                {{string.Join("\n\n    ", members)}}
            }

            """;
    }

    private static string Configuration(EntityPlan entity)
    {
        var lines = new List<string> { $"builder.ToTable(\"{entity.Name}\");", $"builder.HasKey(x => x.{entity.Key});", $"builder.Property(x => x.{entity.Key}).ValueGeneratedNever();" };
        if (entity.IsMasterData)
        {
            lines.Add("builder.Property(x => x.Bezeichnung).HasMaxLength(100).IsRequired();");
        }

        lines.AddRange(entity.Properties.Where(p => p.Configuration is not null).Select(p => $"builder.Property(x => x.{p.Name}){p.Configuration};"));
        lines.AddRange(entity.References.Select(r =>
            $"builder.HasOne(x => x.{r.Target.Name}).WithMany({(r.Collection is { } c ? $"x => x.{c}" : "")}).HasForeignKey(x => x.{r.Property});"));
        return $$"""
            using {{Root}}.Data.Converters;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;

            namespace {{Root}}.Data.Configurations;

            public sealed class {{entity.Name}}Configuration : IEntityTypeConfiguration<{{entity.Name}}>
            {
                public void Configure(EntityTypeBuilder<{{entity.Name}}> builder)
                {
                    {{string.Join("\n        ", lines)}}
                }
            }

            """;
    }

    private string Context()
    {
        var sets = new StringBuilder();
        foreach (var entity in plan.Entities)
        {
            sets.Append(CultureInfo.InvariantCulture, $"    public DbSet<{entity.Name}> {entity.Name}Set => Set<{entity.Name}>();\n\n");
        }

        return $$"""
            using Microsoft.EntityFrameworkCore;

            namespace {{Root}}.Data;

            public class LargeDbContext : DbContext
            {
                public LargeDbContext(DbContextOptions options)
                    : base(options)
                {
                }

            {{sets}}    protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    modelBuilder.ApplyConfigurationsFromAssembly(typeof(LargeDbContext).Assembly);
                    OracleNamingConvention.Apply(modelBuilder);
                }
            }

            """;
    }

    /// <summary>One query per entity, so that the usage in the code has the size of the model too.</summary>
    private static string Service(string area, List<EntityPlan> entities)
    {
        var methods = entities.Select(e =>
        {
            var filter = e.IsMasterData ? "Bezeichnung" : "Nummer";
            return $"""
                public Task<int?> Finde{e.Name}Async(string text, CancellationToken cancellationToken) =>
                        db.{e.Name}Set.Where(x => x.{filter} == text).Select(x => (int?)x.{e.Key}).FirstOrDefaultAsync(cancellationToken);
                """;
        });
        return $$"""
            using {{Root}}.Data;
            using Microsoft.EntityFrameworkCore;

            namespace {{Root}}.Services;

            public sealed class {{area}}Service(LargeDbContext db)
            {
                {{string.Join("\n\n    ", methods)}}
            }

            """;
    }

    private void CopySample(string source, string target) =>
        Save(target, File.ReadAllText(Path.Combine(samples, source)).Replace(SampleRoot, Root, StringComparison.Ordinal));

    private void Save(string relative, string text)
    {
        var path = Path.Combine(output, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
    }
}
