using System.Text;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Query;

/// <summary>
/// Text pasted into the value of a list filter ("in list", "not in list"): the values of a column copied from the grid –
/// one per line, as "Copy values" or Ctrl+C on marked cells give them, or from Excel – or an IN list for SQL
/// (<c>'A', 'B'</c>, as "Copy as IN list" gives it) become the filter's values separated by
/// <see cref="FilterCondition.ListSeparator"/>. Found in the E2E of WP-58: the IN list ended up as one value with quotes,
/// the lines ran together in the one-line field.
/// </summary>
public static class PastedList
{
    /// <summary>
    /// The filter text for pasted text. Neither several lines nor an IN list – a single value, or values already separated by
    /// <see cref="FilterCondition.ListSeparator"/> –: pasted as it is. Several lines that are no list the filter could hold are
    /// refused: the one-line field drops the line ends, <c>A;B</c> and <c>C</c> became "A" and "BC" (deep review 3.83.0 read path,
    /// A13). So are cells of several columns, and an IN list with a function whose text is not its value.
    /// </summary>
    public static PasteResult Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var list = InList(text, out var function);
        if (function)
        {
            return new(null, QueryText.PasteFunction);
        }

        if (list is null && text.Trim().Contains('\t', StringComparison.Ordinal))
        {
            return new(null, QueryText.PasteSeveralColumns);
        }

        if ((list ?? Lines(text)) is not { } values)
        {
            return new(null, null);
        }

        return values.Any(v => v.Contains(FilterCondition.ListSeparator, StringComparison.Ordinal))
                ? new(null, TextFormat.Format(QueryText.PasteValueWithSeparator, FilterCondition.ListSeparator))
            : list is not null && values.Any(v => v.AsSpan().IndexOfAny('\r', '\n') >= 0) ? new(null, QueryText.PasteValueWithBreak)
            : values.Any(v => v.Trim().Length != v.Length) ? new(null, QueryText.PasteValueWithBlanks)
            : new(string.Join(FilterCondition.ListSeparator + " ", values), null);
    }

    /// <summary>
    /// Oracle literals separated by commas, optionally in parentheses: <c>'A'</c> (quotes doubled inside), <c>N'A'</c>, pieces as
    /// <see cref="Oracle.OracleLiteral.Script"/> writes them (<c>'A'||CHR(10)||'B'</c>),
    /// numbers, <c>TO_DATE('…', '…')</c>, <c>TO_TIMESTAMP(_TZ)</c>, <c>HEXTORAW('…')</c> (the first literal is the value, if the
    /// filter reads it as the format does); NULL is left out. Null if the text is anything else, or a single bare number (that is just a value). Without a quoted literal a
    /// comma counts only with a space after it: <c>1,5</c> is a German decimal number, <c>1, 5</c> a list.
    /// </summary>
    /// <param name="function">It is one but for a function call: <c>UPPER('a')</c>, a date in another format.</param>
    private static List<string>? InList(string text, out bool function)
    {
        function = false;
        var s = text.Trim();
        if (s.StartsWith('(') && s.EndsWith(')'))
        {
            s = s[1..^1];
        }

        var values = new List<string>();
        var quoted = false;
        var tightComma = false;
        var i = 0;
        while (true)
        {
            SkipSpace(s, ref i);
            if (i >= s.Length)
            {
                return null; // empty, or a trailing comma
            }

            if (Word(s, i, "NULL"))
            {
                i += 4;
            }
            else if (Pieces(s, ref i) is { } literal)
            {
                values.Add(literal);
                quoted = true;
            }
            else if (Function(s, ref i) is { } inner)
            {
                values.Add(inner);
                quoted = true;
            }
            else if (Number(s, ref i) is { } number)
            {
                values.Add(number);
            }
            else
            {
                function = FunctionCall.IsMatch(s, i);
                return null;
            }

            SkipSpace(s, ref i);
            if (i >= s.Length)
            {
                break;
            }

            if (s[i] != ',')
            {
                return null;
            }

            i++;
            tightComma |= i < s.Length && !char.IsWhiteSpace(s[i]);
        }

        return quoted || (values.Count > 1 && !tightComma) ? values : null;
    }

    /// <summary>
    /// Non-empty lines, each trimmed, a cell in quotes unquoted like Excel quotes it (<c>"a ""b"""</c>); null for fewer than
    /// two, or for several columns (tabs) – a range of cells is no list of values.
    /// </summary>
    private static List<string>? Lines(string text)
    {
        if (text.Contains('\t', StringComparison.Ordinal))
        {
            return null;
        }

        var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Length > 1 && l[0] == '"' && l[^1] == '"' ? l[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : l)
            .ToList();
        return lines.Count > 1 ? lines : null;
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i]))
        {
            i++;
        }
    }

    private static bool Word(string s, int i, string word) =>
        string.Compare(s, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (i + word.Length >= s.Length || !char.IsLetterOrDigit(s[i + word.Length]) && s[i + word.Length] != '_');

    /// <summary>One literal, or several and <c>CHR(n)</c> joined by <c>||</c>, at <paramref name="i"/>; null if there is none, or something else among them.</summary>
    private static string? Pieces(string s, ref int i)
    {
        var at = i;
        var value = new StringBuilder();
        while ((Literal(s, ref at) ?? Code(s, ref at)) is { } piece)
        {
            value.Append(piece);
            var end = at;
            SkipSpace(s, ref at);
            if (string.CompareOrdinal(s, at, "||", 0, 2) != 0)
            {
                i = end;
                return value.ToString();
            }

            at += 2;
            SkipSpace(s, ref at);
        }

        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex CharacterCode = new(
        @"\GN?CHR\(([0-9]{1,5})\)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary><c>CHR(10)</c> or <c>NCHR(10)</c> at <paramref name="i"/>: ASCII only, beyond it the number depends on the database's character set.</summary>
    private static string? Code(string s, ref int i)
    {
        if (CharacterCode.Match(s, i) is not { Success: true } match
            || int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) is not (< 128 and var code))
        {
            return null;
        }

        i += match.Length;
        return ((char)code).ToString();
    }

    /// <summary><c>'…'</c> or <c>N'…'</c> at <paramref name="i"/>, quotes doubled inside; null if there is none.</summary>
    private static string? Literal(string s, ref int i)
    {
        var at = i;
        if (at < s.Length && s[at] is 'N' or 'n' && at + 1 < s.Length && s[at + 1] == '\'')
        {
            at++;
        }

        if (at >= s.Length || s[at] != '\'')
        {
            return null;
        }

        var value = new StringBuilder();
        for (at++; at < s.Length; at++)
        {
            if (s[at] != '\'')
            {
                value.Append(s[at]);
            }
            else if (at + 1 < s.Length && s[at + 1] == '\'')
            {
                value.Append('\'');
                at++;
            }
            else
            {
                i = at + 1;
                return value.ToString();
            }
        }

        return null; // not closed
    }

    /// <summary>
    /// The formats a filter's dates have (<see cref="ValueInput.TryParseDate"/>). Any other gives the text another meaning:
    /// <c>TO_DATE('03.04.2026', 'MM.DD.YYYY')</c> is the 4th of March, not the 3rd of April (A13).
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex DateFormat = new(
        @"^(YYYY-MM-DD|DD\.MM\.YYYY)([ T]HH24:MI(:SS([.,]FF[0-9]?)?)?)?( ?TZH:TZM)?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>A call with a text as its first argument; without a blank before the parenthesis, <c>Miller ('Joe')</c> is a value.</summary>
    private static readonly System.Text.RegularExpressions.Regex FunctionCall = new(
        @"\G[A-Z_][A-Z0-9_$#.]*\(\s*N?'",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary><c>NAME('…'[, '…'])</c> of a function whose text is the value: the first literal; null if there is none at <paramref name="i"/>.</summary>
    private static string? Function(string s, ref int i)
    {
        var at = i;
        while (at < s.Length && (char.IsLetter(s[at]) || s[at] == '_'))
        {
            at++;
        }

        if (at == i)
        {
            return null;
        }

        var date = s[i..at].ToUpperInvariant() is "TO_DATE" or "TO_TIMESTAMP" or "TO_TIMESTAMP_TZ";
        if (!date && !s[i..at].Equals("HEXTORAW", StringComparison.OrdinalIgnoreCase))
        {
            return null; // UPPER('abc') is not abc
        }

        SkipSpace(s, ref at);
        if (at >= s.Length || s[at] != '(')
        {
            return null;
        }

        at++;
        SkipSpace(s, ref at);
        if (Pieces(s, ref at) is not { } value)
        {
            return null;
        }

        while (true)
        {
            SkipSpace(s, ref at);
            if (at >= s.Length)
            {
                return null;
            }

            if (s[at] == ')')
            {
                i = at + 1;
                return value;
            }

            if (s[at] != ',')
            {
                return null;
            }

            at++;
            SkipSpace(s, ref at);
            if (Literal(s, ref at) is not { } format || !date || !DateFormat.IsMatch(format))
            {
                return null;
            }
        }
    }

    /// <summary>A number like <c>-12.5</c> or <c>1E3</c> at <paramref name="i"/>; null if there is none.</summary>
    private static string? Number(string s, ref int i)
    {
        var at = i;
        if (at < s.Length && s[at] is '-' or '+')
        {
            at++;
        }

        var digits = at;
        while (at < s.Length && (char.IsAsciiDigit(s[at]) || s[at] == '.'))
        {
            at++;
        }

        if (at == digits || !s[digits..at].Any(char.IsAsciiDigit))
        {
            return null;
        }

        if (at < s.Length && s[at] is 'E' or 'e')
        {
            var exponent = at + 1;
            if (exponent < s.Length && s[exponent] is '-' or '+')
            {
                exponent++;
            }

            if (exponent < s.Length && char.IsAsciiDigit(s[exponent]))
            {
                at = exponent;
                while (at < s.Length && char.IsAsciiDigit(s[at]))
                {
                    at++;
                }
            }
        }

        var value = s[i..at];
        i = at;
        return value;
    }
}

/// <summary>What pasting into a list filter gives (<see cref="PastedList.Read"/>).</summary>
/// <param name="Value">The filter's values; null: the text as it is, unless it is refused.</param>
/// <param name="Refused">Why nothing is pasted.</param>
public sealed record PasteResult(string? Value, string? Refused);
