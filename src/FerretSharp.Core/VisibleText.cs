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

    public static bool IsClean(string? text) => text?.EnumerateRunes().All(IsVisible) != false;
}
