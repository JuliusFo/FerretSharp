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
        // As a whole version: "X 10.0.1" is not in "X 10.0.14" (RepoBoard review 1.3.0, B11).
        Assert.All(packages, package => Assert.Matches(new Regex($@"(?<![\w.]){Regex.Escape(package)}(?![\d.]*\d)"), Notices));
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
