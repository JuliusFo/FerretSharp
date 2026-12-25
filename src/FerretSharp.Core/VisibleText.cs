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
    private static bool IsVisible(Rune rune) => Rune.GetUnicodeCategory(rune) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>The text without control and format characters (bidi marks, tag characters) and line breaks of any kind, trimmed.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text) || IsClean(text))
        {
            return text?.Trim() ?? "";
        }

        var kept = new StringBuilder();
        foreach (var rune in text.EnumerateRunes().Where(IsVisible))
        {
            kept.Append(rune.ToString());
        }

        return kept.ToString().Trim();
    }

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
    /// variation selectors, the grapheme joiner (deep review 3.84.0 outside input, OA6 and OA7).
    /// </summary>
    public static bool IsHidden(Rune rune) => !IsVisible(rune) || rune.Value is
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

    public static bool IsClean(string? text) => text?.EnumerateRunes().All(IsVisible) != false;
}
