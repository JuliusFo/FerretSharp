using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Common;

public sealed class VirtualTableTests
{
    /// <summary>
    /// E2E of R29: Virtualize scrolls with the nearest element whose overflow is not visible. A table of the class "columns" clips its corners and
    /// was taken for it – scrolled down, the list was empty. The class "virtual" takes the clipping off.
    /// </summary>
    [Fact]
    public void A_virtualized_table_does_not_clip()
    {
        var wrong = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "Components"), "*.razor", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Split("<Virtualize").SkipLast(1)
                .Any(before => before.LastIndexOf("<table class=\"", StringComparison.Ordinal) is >= 0 and var table
                    && before[table..].Split('"')[1].Split(' ') is var classes && classes.Contains("columns") && !classes.Contains("virtual")))
            .Select(Path.GetFileName)
            .ToList();

        Findings.AssertNone(wrong!);
        var css = File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "css", "ferretsharp.css"));
        Assert.Contains("table.columns.virtual { overflow: visible; }", css, StringComparison.Ordinal);
    }
}
