using System.Globalization;
using System.Text;

namespace FerretSharp.Core;

/// <summary>
/// Names from outside – imported connections and environments, files edited by hand, links – without what nobody sees: a
/// mark that turns the writing direction makes a name read as another one in titles and questions, a line break starts a
/// line of its own in the log (review WP-103; review 3.83.0 windows, A31).
/// </summary>
public static class VisibleText
{
    /// <summary>The text without its hidden characters (<see cref="IsHidden"/>), trimmed.</summary>
    /// <param name="emoji">
    /// For names the user gives and nothing is told apart by (connections, groups): keeps the variation selector that draws a symbol
    /// as an emoji (<c>❤️</c>), only behind such a symbol – behind a letter it shows as nothing. Never for a user, an environment
    /// or a table: two of them would look the same (code review R23, 3).
    /// </param>
    public static string Clean(string? text, bool emoji = false)
    {
        if (string.IsNullOrEmpty(text) || IsClean(text, emoji))
        {
            return text?.Trim() ?? "";
        }

        var kept = new StringBuilder();
        foreach (var rune in Kept(text, emoji))
        {
            kept.Append(rune.ToString());
        }

        return kept.ToString().Trim();
    }

    /// <summary>Whether the text holds nothing hidden (<see cref="IsHidden"/>): what a name has to be where one is refused rather than cleaned.</summary>
    /// <param name="emoji">As in <see cref="Clean"/>.</param>
    public static bool IsClean(string? text, bool emoji = false) =>
        text is null || Kept(text, emoji).Sum(r => (long)r.Utf16SequenceLength) == text.Length;

    private static IEnumerable<Rune> Kept(string text, bool emoji)
    {
        var before = default(Rune);
        var at = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            at += rune.Utf16SequenceLength;
            if (!IsHidden(rune) || (emoji && rune.Value is 0xFE0E or 0xFE0F && (IsSymbol(before) || (at < text.Length && text[at] == '\u20E3')))) // a keycap: 1️⃣
            {
                before = rune;
                yield return rune;
            }
        }
    }

    /// <summary>A symbol a variation selector draws in another way; ASCII has them only in keycaps.</summary>
    private static bool IsSymbol(Rune rune) => rune.Value is 0xA9 or 0xAE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x3030
        || (rune.Value >= 0x2190 && Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherSymbol or UnicodeCategory.MathSymbol);

    /// <summary>
    /// A value from outside with what nobody sees written out, for a question about it: <c>OF[U+200B]FEN</c>, a line break as ↵, a blank
    /// at the start or end as ␣. For values, which may well hold such characters – a name with one is refused.
    /// </summary>
    public static string Reveal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var shown = new StringBuilder(text.Length);
        var lines = text.ReplaceLineEndings("\n");
        var (first, last) = (lines.Length - lines.TrimStart(' ').Length, lines.TrimEnd(' ').Length);
        var at = 0;
        foreach (var rune in lines.EnumerateRunes())
        {
            shown.Append(rune.Value switch
            {
                '\n' => "↵",
                ' ' => at < first || at >= last ? "␣" : " ",
                _ when !IsHidden(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.SpaceSeparator => rune.ToString(),
                _ => string.Create(CultureInfo.InvariantCulture, $"[U+{rune.Value:X4}]"),
            });
            at += rune.Utf16SequenceLength;
        }

        return shown.ToString();
    }

    /// <summary>
    /// A character nobody sees where a person judges a text by reading it: control and format characters, line and paragraph
    /// separators, and those of other categories that show as nothing or as a blank – Hangul fillers, the empty Braille pattern,
    /// variation selectors, the grapheme joiner (deep review 3.84.0 outside input, OA6 and OA7). The one notion of it, for names from
    /// files and links as for what an agent sends (code review R23, 3).
    /// </summary>
    public static bool IsHidden(Rune rune) => Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || rune.Value is
        0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or 0x2800 or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0
        or (>= 0xE0100 and <= 0xE01EF);

    /// <summary>The text with its hidden characters (<see cref="IsHidden"/>) as <c>\uXXXX</c>, except those of <paramref name="keep"/>.</summary>
    public static string Escaped(string text, string keep = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        var shown = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var hidden = IsHidden(rune) && !keep.Contains(rune.ToString(), StringComparison.Ordinal);
            foreach (var c in rune.ToString())
            {
                shown.Append(hidden ? $"\\u{(int)c:X4}" : c.ToString());
            }
        }

        return shown.ToString();
    }
}
