using System.Text;

namespace FerretSharp.Core;

/// <summary>
/// Text from outside – the database's names, values and comments, shared files – in Markdown: the one place that says what is
/// escaped (review 3.83.0, A16 and A31: three rules, and the fixes of one had not reached the others).
/// </summary>
public static class MarkdownText
{
    /// <summary>
    /// A table cell: no link, picture, entity, HTML or emphasis out of a value (review WP-107): <c>[</c>, <c>]</c>, <c>&amp;</c>
    /// and <c>~</c> are escaped too, <c>_</c> only where it could start or end emphasis – inside a word (<c>KUNDE_ID</c>) GFM
    /// leaves it. Line breaks become blanks.
    /// </summary>
    public static string Cell(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.ReplaceLineEndings(" ");
        var cell = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\\' or '|' or '`' or '*' or '<' or '[' or ']' or '&' or '~'
                || (c == '_' && !(i > 0 && char.IsLetterOrDigit(text[i - 1]) && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]))))
            {
                cell.Append('\\');
            }

            cell.Append(c);
        }

        return cell.ToString();
    }

    /// <summary>A name or value as a code span, shown as it is: a quoted name may hold any character (review WP-89, 2).</summary>
    public static string Code(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // A fence longer than the longest run of backticks inside (review WP-108, 7).
        var flat = text.ReplaceLineEndings(" ");
        var (longest, run) = (0, 0);
        foreach (var c in flat)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', longest + 1);
        return longest == 0 ? fence + flat + fence : fence + " " + flat + " " + fence;
    }

    /// <summary>
    /// A comment or display name as plain text: every ASCII punctuation character escaped, as CommonMark allows – also <c>:</c>
    /// and <c>@</c>, so a URL or mail address in a comment becomes no link (review WP-108, 7).
    /// </summary>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is > ' ' and <= '~')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
