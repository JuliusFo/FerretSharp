using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>
/// The two relationship lists of the model report (<c>ReportRelations</c>) stand side by side in half a section each. A
/// table never shrinks below its min-content width: with long table and property names it outgrew its half and ran into
/// the other list (fix 2026-12-04). <c>overflow-wrap: break-word</c> does not lower that width, only <c>anywhere</c> does;
/// the halves stack by the width of their section, through a named container.
/// </summary>
public sealed partial class ReportSplitStyleTests
{
    [Fact]
    public void Long_names_break_so_a_table_fits_its_half()
    {
        var rules = CssRules.Read();

        Assert.Contains("overflow-wrap: anywhere", Declarations(rules, ".report-split .report-table td:first-child"));
        Assert.Contains("min-width: 0", Declarations(rules, ".report-split > div"));
    }

    [Fact]
    public void The_halves_stack_by_the_width_of_their_own_section()
    {
        Assert.Contains("container: report-section / inline-size", Declarations(CssRules.Read(), ".report-section"));

        var css = File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "css", "ferretsharp.css"));
        var stack = Assert.Single(SplitQuery().Matches(css));
        Assert.Equal("report-section", stack.Groups[1].Value);
    }

    private static List<string> Declarations(List<CssRule> rules, string selector) =>
        rules.Where(r => r.Selectors.Contains(selector)).SelectMany(r => r.Declarations).ToList();

    /// <summary>A container query whose first rule is <c>.report-split</c>; group 1 is the container's name (empty: the nearest one).</summary>
    [GeneratedRegex(@"@container\s+([\w-]*)\s*\([^)]*\)\s*\{\s*\.report-split\s*\{")]
    private static partial Regex SplitQuery();
}
