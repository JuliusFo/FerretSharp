using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The query dock (<c>QueryDesignPanel</c>) and the parts in it (<c>QueryNodeEditor</c>, the view under SQL) are
/// <c>&lt;section&gt;</c>s inside <c>.structure</c>. The general <c>.structure section</c> capped them at 1100 px and left
/// 26 px below each – the dock looked like a floating panel (fix and review, 2026-12-04). Only a reset after the general
/// rule wins: <c>.query-dock section</c> has the same specificity.
/// </summary>
public sealed partial class QueryDockStyleTests
{
    [Theory]
    [InlineData(".relations-body > .query-dock")]
    [InlineData(".query-dock section")]
    public void The_dock_and_its_sections_reset_the_limits_of_the_structure_sections(string selector)
    {
        var css = Comment().Replace(File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "css", "ferretsharp.css")), "");
        var rules = Rule().Matches(css)
            .Select(m => (Position: m.Index,
                          Selectors: m.Groups[1].Value.Split(',').Select(s => Spaces().Replace(s.Trim(), " ")).ToList(),
                          Declarations: m.Groups[2].Value.Split(';').Select(d => Spaces().Replace(d.Trim(), " ")).Where(d => d.Length > 0).ToList()))
            .ToList();
        var general = Assert.Single(rules, r => r.Selectors.Contains(".structure section"));
        Assert.Contains("max-width: 1100px", general.Declarations);

        var reset = rules.Where(r => r.Selectors.Contains(selector) && r.Position > general.Position).SelectMany(r => r.Declarations).ToList();

        Assert.Contains("max-width: none", reset);
        Assert.Contains("margin-bottom: 0", reset);
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>A rule without nested braces; the rules inside an @media block match on their own.</summary>
    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex Rule();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
