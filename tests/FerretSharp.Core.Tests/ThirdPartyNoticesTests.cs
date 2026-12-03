using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests;

/// <summary>
/// THIRD-PARTY-NOTICES.txt ships next to FerretSharp.exe (Apache-2.0 and MIT ask for the license with every copy, WP-95):
/// every package the app is built from stands in it with its version, so a new or raised package cannot slip in without
/// its notice. Taken over from RepoBoard (its WP-26).
/// </summary>
public sealed class ThirdPartyNoticesTests
{
    private static readonly string Notices = File.ReadAllText(Path.Combine(Repository.Root, "THIRD-PARTY-NOTICES.txt"));

    [Fact]
    public void Every_shipped_package_is_listed_with_its_version()
    {
        var packages = XDocument.Load(Path.Combine(Repository.Root, "Directory.Packages.props"))
            .Descendants("PackageVersion")
            .Where(p => (string?)p.Parent?.Attribute("Label") != "Tests")
            .Select(p => $"{p.Attribute("Include")?.Value} {p.Attribute("Version")?.Value}")
            .ToList();

        Assert.NotEmpty(packages);
        Assert.All(packages, AssertListed);
    }

    /// <summary>
    /// What the app really ships, transitive packages included (Serilog under Serilog.Extensions.Hosting): read from the
    /// restore of the app and the ModelHost (code review of WP-95, finding 3). Packages of Microsoft and .NET are covered
    /// as a whole in section 3 ("their dependencies"); those with a license of their own stand in the props and in the test
    /// above. The app (net10.0-windows) is restored only on Windows: the Windows CI job and the release check this.
    /// </summary>
    [Fact]
    public void Every_resolved_package_of_the_app_is_listed_with_its_version()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The app (net10.0-windows) is restored only on Windows.");

        var packages = new[] { "FerretSharp.App", "FerretSharp.ModelHost" }
            .SelectMany(Resolved)
            .Where(p => !p.StartsWith("Microsoft.", StringComparison.Ordinal) && !p.StartsWith("System.", StringComparison.Ordinal)
                && !p.StartsWith("runtime.", StringComparison.Ordinal))
            .Distinct()
            .ToList();

        Assert.Contains(packages, p => p.StartsWith("Serilog ", StringComparison.Ordinal)); // the transitive one the test is for
        Assert.All(packages, AssertListed);
    }

    // As a whole version: "X 10.0.1" is not in "X 10.0.14" (RepoBoard review 1.3.0, B11).
    private static void AssertListed(string package) =>
        Assert.Matches(new Regex($@"(?<![\w.]){Regex.Escape(package)}(?![\d.]*\d)"), Notices);

    /// <summary>The packages (<c>Name Version</c>) a project's restore resolved, for every target.</summary>
    private static IEnumerable<string> Resolved(string project)
    {
        var path = Path.Combine(Repository.Root, "src", project, "obj", "project.assets.json");
        Assert.True(File.Exists(path), $"{path} is missing: restore the app first (dotnet restore src/FerretSharp.App).");
        using var assets = JsonDocument.Parse(File.ReadAllText(path));
        var packages = new List<string>();
        foreach (var target in assets.RootElement.GetProperty("targets").EnumerateObject())
        {
            packages.AddRange(target.Value.EnumerateObject()
                .Where(library => library.Value.GetProperty("type").GetString() == "package")
                .Select(library => library.Name.Replace('/', ' ')));
        }

        return packages;
    }

    [Fact]
    public void Every_bundled_script_library_is_listed_and_brings_its_license()
    {
        var libraries = Directory.GetDirectories(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "lib"));

        Assert.NotEmpty(libraries);
        Assert.All(libraries, library =>
        {
            Assert.True(File.Exists(Path.Combine(library, "LICENSE.txt")), $"{library} has no LICENSE.txt");
            Assert.Contains($@"FerretSharp.UI\lib\{Path.GetFileName(library)}", Notices, StringComparison.Ordinal);
        });
    }
}
