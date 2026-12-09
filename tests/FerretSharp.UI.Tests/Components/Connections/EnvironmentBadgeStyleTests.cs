using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Connections;

/// <summary>
/// The short name of a production connection is red (<c>.env-prod .kind-badge</c>). Where a component puts the environment's
/// class on the badge itself – the menu heads of connection and template – the descendant rule does not apply; the name
/// stayed grey there in the right-click menu (review WP-103). Opened with "⋯", the menu sits inside the row, which carries
/// the class, so it was red already.
/// </summary>
public sealed partial class EnvironmentBadgeStyleTests
{
    [Fact]
    public void A_badge_that_carries_the_environment_class_itself_turns_red_on_prod()
    {
        var carriers = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI"), "*.razor", SearchOption.AllDirectories)
            .Where(file => ClassAttribute().Matches(File.ReadAllText(file))
                .Any(m => m.Value.Contains("kind-badge", StringComparison.Ordinal) && m.Value.Contains("ConnectionKindInfo.CssClass(", StringComparison.Ordinal)))
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();
        Assert.Contains("ConnectionMenuBody", carriers);
        Assert.Contains("TemplateMenuBody", carriers);

        var rules = CssRules.Read();
        var rule = Assert.Single(rules, r => r.Selectors.Contains(".kind-badge.env-prod"));
        Assert.Contains("color: var(--prod)", rule.Declarations);

        // Nothing later colors the badge again (same specificity, later wins). Limit: compares by position, not
        // specificity – an earlier, more specific rule or !important is not found.
        var recolored = rules
            .Where(r => r.Position > rule.Position && r.Properties.Contains("color"))
            .SelectMany(r => r.Selectors)
            .Where(s => s.Split(' ')[^1].Contains(".kind-badge", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(recolored);
    }

    /// <summary>A <c>class</c> attribute of a Razor element, its classes in any order.</summary>
    [GeneratedRegex("class=\"[^\"]*\"")]
    private static partial Regex ClassAttribute();
}
