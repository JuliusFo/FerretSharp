using System.Text.RegularExpressions;

namespace FerretSharp.Testing;

/// <summary>
/// One rule of <c>ferretsharp.css</c>: where it starts, its selectors and declarations, each with whitespace collapsed
/// (<c>".dialog header"</c>, <c>"max-width: none"</c>).
/// </summary>
internal sealed record CssRule(int Position, IReadOnlyList<string> Selectors, IReadOnlyList<string> Declarations)
{
    /// <summary>The property names of the declarations, a longhand and its shorthand apart (<c>padding-top</c>, <c>padding</c>).</summary>
    public IEnumerable<string> Properties => Declarations.Select(d => d.Split(':')[0].Trim());
}

/// <summary>
/// The rules of the app's stylesheet for tests that check their order and specificity (<c>DialogStyleTests</c>,
/// <c>QueryDockStyleTests</c>). Comments are dropped; a rule inside an <c>@media</c> block matches on its own, the block
/// itself not.
/// </summary>
internal static partial class CssRules
{
    public static List<CssRule> Read() =>
        Rule().Matches(Text())
            .Select(m => new CssRule(
                m.Index,
                [.. m.Groups[1].Value.Split(',').Select(Collapse)],
                [.. m.Groups[2].Value.Split(';').Select(Collapse).Where(d => d.Length > 0)]))
            .ToList();

    /// <summary>The stylesheet without comments, for checks on at-rules (<c>@container</c>), which <see cref="Read"/> leaves out.</summary>
    public static string Text() =>
        Comment().Replace(File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "css", "ferretsharp.css")), "");

    private static string Collapse(string text) => Spaces().Replace(text.Trim(), " ");

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>A rule without nested braces.</summary>
    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex Rule();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
