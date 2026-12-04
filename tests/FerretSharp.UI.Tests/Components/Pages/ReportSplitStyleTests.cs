using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>
/// The two relationship lists of the model report (<c>ReportRelations</c>) stand side by side in half a section each. A
/// table never shrinks below its min-content width: with long table and property names it outgrew its half and ran into
/// the other list (fix 2026-12-04). <c>overflow-wrap: break-word</c> does not lower that width, only <c>anywhere</c> does;
/// the halves stack by the width of their section, through a named container (review, 2026-12-04).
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
        // The shorthand or its two longhands.
        var section = Declarations(CssRules.Read(), ".report-section");
        Assert.True(section.Contains("container: report-section / inline-size")
            || (section.Contains("container-name: report-section") && section.Contains("container-type: inline-size")),
            string.Join("; ", section));

        // Every container query with a .report-split rule in it – first or not – names the section.
        var queries = ContainerQuery().Matches(CssRules.Text()).Where(m => SplitRule().IsMatch(m.Groups[2].Value)).ToList();
        Assert.NotEmpty(queries);
        Assert.All(queries, q => Assert.Equal("report-section", q.Groups[1].Value));
    }

    private static List<string> Declarations(List<CssRule> rules, string selector) =>
        rules.Where(r => r.Selectors.Contains(selector)).SelectMany(r => r.Declarations).ToList();

    /// <summary>An <c>@container</c> block: group 1 its name (empty: the nearest container), group 2 the rules in it.</summary>
    [GeneratedRegex(@"@container\s+([\w-]*)\s*\([^)]*\)\s*\{((?:[^{}]*\{[^{}]*\})*)\s*\}")]
    private static partial Regex ContainerQuery();

    /// <summary>A rule whose selectors name <c>.report-split</c>.</summary>
    [GeneratedRegex(@"\.report-split\b[^{}]*\{")]
    private static partial Regex SplitRule();
}
