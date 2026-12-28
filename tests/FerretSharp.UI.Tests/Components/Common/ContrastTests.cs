using System.Globalization;
using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Common;

/// <summary>
/// Review R25, K3: hints, table heads and NULL were at 2.3:1 (light) and 2.7:1 (dark). The text tokens keep WCAG's 4.5:1 on the
/// surfaces they stand on, in both themes, and the state colors on their own light fill.
/// </summary>
public sealed partial class ContrastTests
{
    private const double Minimum = 4.5;

    [Theory]
    [InlineData("--text")]
    [InlineData("--muted")]
    [InlineData("--faint")]
    [InlineData("--accent")]
    [InlineData("--danger")]
    [InlineData("--clr")]
    [InlineData("--warn")]
    [InlineData("--green-text")]
    [InlineData("--dev-text")]
    public void Text_colors_read_on_the_surfaces_in_both_themes(string token)
    {
        foreach (var (theme, tokens) in Themes())
        {
            foreach (var surface in new[] { "--bg", "--surface" })
            {
                AssertReadable($"{token} on {surface} ({theme})", tokens[token], tokens[surface]);
            }
        }
    }

    [Theory]
    [InlineData("--accent", "--accent", 0.10)]
    [InlineData("--danger", "--danger", 0.10)]
    [InlineData("--clr", "--clr", 0.12)]
    [InlineData("--key", "--yellow", 0.18)]
    [InlineData("--green-text", "--green", 0.16)]
    [InlineData("--warn-text", "--warn", 0.14)]
    [InlineData("--green-text", "--test", 0.16)]
    [InlineData("--dev-text", "--dev", 0.16)]
    public void State_colors_read_on_their_fill_in_both_themes(string token, string fill, double share)
    {
        foreach (var (theme, tokens) in Themes())
        {
            var background = Mix(tokens[fill], tokens["--surface"], share);
            AssertReadable($"{token} on {fill} {share:P0} ({theme})", tokens[token], background);
        }
    }

    /// <summary>Review 3.86.0, A15: badges took the color of their fill, 2.7:1 – the colors of environments are none for text.</summary>
    [Fact]
    public void The_colors_of_environments_are_no_text_colors() => FerretSharp.Testing.Findings.AssertNone([.. CssRules.Text().Split('\n')
        .Where(line => EnvironmentAsText().IsMatch(line) && !line.Contains(" svg {", StringComparison.Ordinal)).Select(line => line.Trim())]);

    [GeneratedRegex(@"[{;]\s*color:\s*var\(--(test|dev)\)")]
    private static partial Regex EnvironmentAsText();

    private static void AssertReadable(string what, double[] text, double[] background)
    {
        var contrast = Contrast(text, background);
        Assert.True(contrast >= Minimum, $"{what}: {contrast.ToString("0.00", CultureInfo.InvariantCulture)}:1");
    }

    /// <summary>The hex tokens of both themes; the dark one overrides what it names.</summary>
    private static IEnumerable<(string Theme, Dictionary<string, double[]> Tokens)> Themes()
    {
        var css = CssRules.Text();
        var roots = Root().Matches(css).Select(m => m.Groups[1].Value).Take(2).ToList();
        Assert.Equal(2, roots.Count);
        var light = Tokens(roots[0]);
        yield return ("light", light);
        var dark = new Dictionary<string, double[]>(light);
        foreach (var (name, color) in Tokens(roots[1]))
        {
            dark[name] = color;
        }

        yield return ("dark", dark);
    }

    private static Dictionary<string, double[]> Tokens(string block) =>
        Token().Matches(block).ToDictionary(
            m => m.Groups[1].Value,
            m => Enumerable.Range(0, 3).Select(i => (double)Convert.ToInt32(m.Groups[2].Value.Substring(i * 2, 2), 16)).ToArray());

    private static double[] Mix(double[] color, double[] background, double share) =>
        [.. color.Zip(background, (c, b) => c * share + b * (1 - share))];

    private static double Contrast(double[] a, double[] b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(double[] color)
    {
        var linear = color.Select(c => c / 255).Select(c => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2];
    }

    [GeneratedRegex(@":root\s*\{([^{}]*)\}")]
    private static partial Regex Root();

    [GeneratedRegex(@"(--[\w-]+)\s*:\s*#([0-9a-fA-F]{6})\s*;")]
    private static partial Regex Token();
}
