using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Common;

public sealed partial class VirtualTableTests
{
    /// <summary>A Virtualize inside a table of the class "columns" without "virtual".</summary>
    private static bool Clipping(string razor) => Virtualize().Matches(razor).Any(virtualize =>
        Table().Matches(razor[..virtualize.Index]).LastOrDefault() is { } table
        && Class().Match(table.Value).Groups[1].Value.Split(' ') is var classes && classes.Contains("columns") && !classes.Contains("virtual"));

    [GeneratedRegex("<Virtualize\\b")]
    private static partial Regex Virtualize();

    [GeneratedRegex("<table\\b[^>]*>")]
    private static partial Regex Table();

    [GeneratedRegex("\\bclass=\"([^\"]*)\"")]
    private static partial Regex Class();

    /// <summary>
    /// E2E of R29: Virtualize scrolls with the nearest element whose overflow is not visible. A table of the class "columns" clips its corners and
    /// was taken for it – scrolled down, the list was empty. The class "virtual" takes the clipping off.
    /// </summary>
    [Fact]
    public void A_virtualized_table_does_not_clip()
    {
        var wrong = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "Components"), "*.razor", SearchOption.AllDirectories)
            .Where(file => Clipping(File.ReadAllText(file)))
            .Select(Path.GetFileName)
            .ToList();

        Findings.AssertNone(wrong!);
        var css = File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "css", "ferretsharp.css"));
        Assert.Contains("table.columns.virtual { overflow: visible; }", css, StringComparison.Ordinal);
    }
}
