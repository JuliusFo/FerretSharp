using System.Text.RegularExpressions;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The sample solution and the generated large model (WP-123) still show what they were written for: they are built from a
/// copy, as tools/e2e/New-LinkedSample.ps1 does it, and read by the model host and the usage index. No database needed.
/// </summary>
public sealed partial class SampleSolutionTests : IDisposable
{
    private const string Sample = "FerretSharp.SampleModel";
    private const string Large = "FerretSharp.LargeModel";

    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task The_sample_solution_shows_every_case_of_the_usage_in_the_code()
    {
        var runner = ModelHostTests.Runner(); // skips without .NET 8
        ModelReloadTests.CopyProject(Path.Combine(Repository.Root, "samples"), _folder.Path);
        AddNuGetConfig();
        await BuildAsync($"{Sample}.App");
        await BuildAsync($"{Sample}.Tests");

        var (model, usage) = await ReadAsync(runner, Sample);

        // Reports is left out on purpose; the tests are known as such.
        Assert.Equal([$"{Sample}.Reports"], usage.Missing.Select(p => p.Name));
        Assert.Equal([$"{Sample}.Tests"], usage.Projects.Where(p => p.Uses is { IsTest: true }).Select(p => p.Name));

        Assert.Contains((CodeUseKind.Filter, "SucheAsync"), Uses("Kunde", "Name"));
        Assert.Contains((CodeUseKind.Write, "SperrenAsync"), Uses("Kunde", "Gesperrt")); // ExecuteUpdate
        Assert.Contains((CodeUseKind.Write, "NotizSetzenAsync"), Uses("Auftrag", "Notiz")); // setter
        Assert.Contains((CodeUseKind.Write, "AnlegenAsync"), Uses("Artikel", "KategorieId")); // object initializer
        Assert.Contains((CodeUseKind.Read, "Gesamtmenge"), Uses("AuftragPosition", "AuftragId")); // over the navigation, N+1

        // Unused until Reports is built, used only by tests, never used.
        Assert.True(IsUnused("Artikel", "GeaendertAm"));
        Assert.True(IsUnused("Hersteller", "ErstelltAm"));
        Assert.True(usage.Index.IsUsedInTests(Entity("Hersteller"), Property("Hersteller", "ErstelltAm")));
        Assert.True(IsUnused("Newsletter", "Betreff"));
        Assert.False(IsUnused("Kunde", "Name"));

        EntityExport Entity(string name) => model.Entities.Single(e => e.ClrType == $"{Sample}.Entities.{name}");
        PropertyExport Property(string entity, string name) => Entity(entity).Properties.Single(p => p.Name == name);
        bool IsUnused(string entity, string property) => usage.Index.IsUnused(Entity(entity), Property(entity, property));
        IEnumerable<(CodeUseKind, string)> Uses(string entity, string property) =>
            usage.Index.ForColumn(Entity(entity), property).Select(u => (u.Use.Kind, u.Use.CallerMethod));
    }

    /// <summary>Three areas instead of all 17: every kind of property, relationship and gap, in a fraction of the time.</summary>
    [Fact]
    public async Task The_generated_model_builds_and_fits_its_schema_except_for_the_deliberate_gaps()
    {
        var runner = ModelHostTests.Runner();
        var generator = Path.Combine(Repository.Root, "tools", "large-model", "bin", Configuration, "net10.0", "LargeModel.dll");
        var generated = await DotNetCli.RunAsync(
            ["exec", generator, "--output", _folder.Path, "--entities", "75", "--samples", Path.Combine(Repository.Root, "samples")],
            Repository.Root, TimeSpan.FromMinutes(1), Ct);
        Assert.True(generated.Succeeded, generated.Output);
        AddNuGetConfig();
        await BuildAsync($"{Large}.slnx");

        var (model, usage) = await ReadAsync(runner, Large);

        Assert.Equal(75, model.Entities.Count);
        Assert.Empty(usage.Missing);
        var tables = CreateTable().Matches(await File.ReadAllTextAsync(_folder.Combine("schema.sql"), Ct))
            .ToDictionary(m => m.Groups["table"].Value, m => Column().Matches(m.Groups["columns"].Value).Select(c => c.Value).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(model.Entities.Select(e => e.Table!).Order(StringComparer.Ordinal), tables.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["VERKAUF_BELEG.ZUSATZ"], model.Entities.SelectMany(e => e.Properties.Where(p => !tables[e.Table!].Contains(p.Column!)).Select(p => $"{e.Table}.{p.Column}")));
        Assert.Equal(["VERKAUF_MELDUNG.ALTKENNZEICHEN"], model.Entities.SelectMany(e => tables[e.Table!].Except(e.Properties.Select(p => p.Column!)).Select(c => $"{e.Table}.{c}")));

        // Relationships with and without a foreign key in the database.
        var constraints = References().Count(await File.ReadAllTextAsync(_folder.Combine("schema.sql"), Ct));
        Assert.InRange(constraints, 1, model.Entities.Sum(e => e.ForeignKeys.Count) - 1);
    }

    private static string Configuration => ModelHostTests.SampleLink().Configuration;

    private void AddNuGetConfig() => File.Copy(Path.Combine(Repository.Root, "nuget.config"), _folder.Combine("nuget.config"));

    private async Task BuildAsync(string target)
    {
        var build = await DotNetCli.RunAsync(["build", _folder.Combine(target), "-c", "Debug", "-nologo", "--disable-build-servers"], _folder.Path, TimeSpan.FromMinutes(5), Ct);
        Assert.True(build.Succeeded, build.Output);
    }

    private async Task<(ModelExport Model, CodeUsageResult Usage)> ReadAsync(ModelHostRunner runner, string name)
    {
        var link = new ClrProjectLink(_folder.Combine($"{name}.Data", $"{name}.Data.csproj"));
        var result = await runner.ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);
        Assert.Null(result.Error);
        var solution = Assert.Single(SolutionFile.Find(link.ProjectFile));
        return (result.Model!, await new CodeUsageBuilder(_folder.Combine("usage-cache")).BuildAsync(link, solution, result.Model!, Ct));
    }

    [GeneratedRegex(@"CREATE TABLE (?<table>\w+) \(\n(?<columns>.*?)\);", RegexOptions.Singleline)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"(?<=^    )\w+", RegexOptions.Multiline)]
    private static partial Regex Column();

    [GeneratedRegex(@"CONSTRAINT FK_L\d+ REFERENCES")]
    private static partial Regex References();
}
