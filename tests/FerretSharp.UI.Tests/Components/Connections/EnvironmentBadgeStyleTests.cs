using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Connections;

/// <summary>
/// The short name of a production connection is red (<c>.env-prod .kind-badge</c>). Where a component puts the environment's
/// class on the badge itself – the menu heads of connection and template – the descendant rule does not apply; the name
/// stayed grey there (review WP-103).
/// </summary>
public sealed partial class EnvironmentBadgeStyleTests
{
    [Fact]
    public void A_badge_that_carries_the_environment_class_itself_turns_red_on_prod()
    {
        var carriers = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI"), "*.razor", SearchOption.AllDirectories)
            .Where(file => BadgeWithEnvironment().IsMatch(File.ReadAllText(file)))
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();
        Assert.Contains("ConnectionMenuBody", carriers);

        var rule = Assert.Single(CssRules.Read(), r => r.Selectors.Contains(".kind-badge.env-prod"));
        Assert.Contains("color: var(--prod)", rule.Declarations);
    }

    /// <summary>The badge's own class list holds <c>ConnectionKindInfo.CssClass(…)</c>.</summary>
    [GeneratedRegex("""class="kind-badge @ConnectionKindInfo\.CssClass\(""")]
    private static partial Regex BadgeWithEnvironment();
}
