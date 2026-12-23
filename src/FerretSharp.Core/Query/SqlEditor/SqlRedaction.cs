using System.Text;
using System.Text.RegularExpressions;

namespace FerretSharp.Core.Query;

/// <summary>
/// Passwords in a statement's text – <c>CREATE/ALTER USER … IDENTIFIED BY</c>, a database link's
/// <c>CONNECT TO … IDENTIFIED BY</c> – masked before the text goes into the log or the SQL history (review 3.31.0, A10).
/// Bind values are masked elsewhere (<see cref="BindValues"/>); this is about the text itself.
/// </summary>
public static partial class SqlRedaction
{
    public const string Mask = "***";

    /// <summary>
    /// The text with what follows <c>IDENTIFIED BY</c> masked – also <c>IDENTIFIED BY VALUES '…'</c>, the old password after
    /// <c>REPLACE</c> and the further ones of <c>GRANT … TO a, b IDENTIFIED BY x, y</c>; unchanged if there is none.
    /// </summary>
    /// <remarks>
    /// Review 3.83.0, A2: also inside a comment and inside the literals of anything but a query (<c>EXECUTE IMMEDIATE 'ALTER USER
    /// … IDENTIFIED BY x'</c>), there to its end, with the literals joined to it up to the next <c>;</c>. A query keeps its
    /// literals: it looks for such a text (<c>LIKE '%IDENTIFIED BY%'</c>), and the history runs it again.
    /// </remarks>
    public static string Redact(string sql)
    {
        if (sql.IndexOf("IDENTIFIED", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return sql;
        }

        var tokens = SqlTokenizer.Significant(sql);
        var secrets = new List<(int Start, int Length)>();
        void Add(SqlToken token) => secrets.Add((token.Start, token.Length));
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (!tokens[i].IsWord("IDENTIFIED") || !tokens[i + 1].IsWord("BY"))
            {
                continue;
            }

            var at = i + 1;
            do
            {
                at += at + 2 < tokens.Count && tokens[at + 1].IsWord("VALUES") ? 2 : 1;
                Add(tokens[at]);
            }
            while (at + 2 < tokens.Count && tokens[++at].IsSymbol(","));

            if (at + 1 < tokens.Count && tokens[at].IsWord("REPLACE"))
            {
                Add(tokens[at + 1]);
            }
        }

        secrets.AddRange(InsideTexts(sql, isQuery: tokens.Count > 0 && (tokens[0].IsWord("SELECT") || tokens[0].IsWord("WITH"))));
        var text = new StringBuilder();
        var copied = 0;
        foreach (var (start, length) in secrets.OrderBy(s => s.Start).ThenByDescending(s => s.Length))
        {
            // One mask for places that touch. One can lie in another: a forgotten quote makes a literal of the next statement, with its own IDENTIFIED BY.
            if (start > copied)
            {
                text.Append(sql, copied, start - copied).Append(Mask);
            }

            copied = Math.Max(copied, start + length);
        }

        text.Append(sql, copied, sql.Length - copied);
        return text.ToString();
    }

    /// <summary>What follows <c>IDENTIFIED BY</c> inside comments and, unless it is a query, inside literals.</summary>
    private static IEnumerable<(int Start, int Length)> InsideTexts(string sql, bool isQuery)
    {
        var joined = false; // a literal ended after IDENTIFIED BY: the password may come from the ones joined to it
        foreach (var token in SqlTokenizer.Tokenize(sql))
        {
            if (token.IsSymbol(";"))
            {
                joined = false;
            }

            var isText = token.Kind == SqlTokenKind.Text;
            if (isText ? isQuery : token.Kind != SqlTokenKind.Comment)
            {
                continue;
            }

            var raw = sql.AsSpan(token.Start, token.Length);
            var tail = isText ? Closing(raw) : raw.StartsWith("/*") && raw.EndsWith("*/") ? 2 : 0;
            var found = IdentifiedBy().Match(sql, token.Start, token.Length - tail);
            if (found.Success)
            {
                var from = found.Index + found.Length;
                yield return (from, token.End - tail - from);
                joined |= isText;
                if (isText && from == token.End - tail && token.End < sql.Length && !char.IsWhiteSpace(sql[token.End]) && !"|),;".Contains(sql[token.End]))
                {
                    // A quote forgotten before: this one, taken for the literal's end, opens the password.
                    var end = sql.AsSpan(token.End).IndexOfAny("'\r\n");
                    yield return (token.End, end < 0 ? sql.Length - token.End : end);
                }
            }
            else if (isText && joined)
            {
                yield return (token.Start, token.Length);
            }
        }
    }

    /// <summary>The length of a literal's end: <c>'</c>, <c>]'</c> of <c>q'[…]'</c>, 0 if it is not closed.</summary>
    private static int Closing(ReadOnlySpan<char> literal)
    {
        var quote = literal.IndexOf('\'');
        return literal.Length < quote + 2 || literal[^1] != '\'' ? 0 : quote > 0 && literal[quote - 1] is 'q' or 'Q' ? 2 : 1;
    }

    // Atomic: a comment ends at its first */ – taken back, n comments without BY after them had 2^n ways to be split.
    [GeneratedRegex(@"\bIDENTIFIED(?>\s+|/\*.*?\*/)+BY\b\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex IdentifiedBy();

    /// <summary>
    /// The text with every string literal (also <c>N'…'</c>, <c>q'[…]'</c>) as <c>'***'</c>: what the log keeps of a Prod
    /// statement (decision of the user, review 3.40.0, SE-6) – a value written into the SQL text is a value as much as a
    /// bind. The SQL history keeps them; it stays on this machine like the workspace files.
    /// </summary>
    /// <remarks>
    /// Comments go too, and quoted names that stand for a value: <c>NAME = "Miller"</c> with the wrong quotes is just what fails with
    /// ORA-00904 and is logged (decision of the user, deep review 3.83.0 read path, A27). A name counts as one where it is
    /// qualified, qualified elsewhere in the statement, or stands behind a word that takes a name, also with parentheses between:
    /// <c>WHERE ("Name" …</c>, but not <c>= UPPER("Miller")</c>. When in doubt it is masked – this is only the log.
    /// </remarks>
    public static string WithoutLiterals(string sql)
    {
        if (sql.AsSpan().IndexOfAny('\'', '"') < 0 && !sql.Contains("--", StringComparison.Ordinal) && !sql.Contains("/*", StringComparison.Ordinal))
        {
            return sql;
        }

        var tokens = SqlTokenizer.Tokenize(sql);
        var significant = tokens.Where(t => t.Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment)).ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unknown = new List<SqlToken>();
        for (var i = 0; i < significant.Count; i++)
        {
            if (significant[i].Kind != SqlTokenKind.QuotedIdentifier)
            {
                continue;
            }

            var before = i - 1;
            while (before >= 0 && significant[before].IsSymbol("("))
            {
                before--;
            }

            var isName = i + 1 < significant.Count && significant[i + 1].IsSymbol(".")
                || i > 0 && significant[i - 1].IsSymbol(".")
                || before >= 0 && NameFollows.Any(word => significant[before].IsWord(word)) && !IsUpperBound(significant, before);
            if (isName)
            {
                names.Add(significant[i].Value);
            }
            else
            {
                unknown.Add(significant[i]);
            }
        }

        var masked = unknown.Where(t => !names.Contains(t.Value)).Select(t => t.Start).ToHashSet();
        var text = new StringBuilder(sql);
        foreach (var token in tokens.Reverse())
        {
            var mask = token.Kind switch
            {
                SqlTokenKind.Text => $"'{Mask}'",
                SqlTokenKind.Comment => $"/* {Mask} */",
                SqlTokenKind.QuotedIdentifier when masked.Contains(token.Start) => $"\"{Mask}\"",
                _ => null,
            };
            if (mask is not null)
            {
                text.Remove(token.Start, token.Length).Insert(token.Start, mask);
            }
        }

        return text.ToString();
    }

    /// <summary>The <c>AND</c> at <paramref name="and"/> belongs to a <c>BETWEEN</c>: a value follows, no condition.</summary>
    private static bool IsUpperBound(List<SqlToken> tokens, int and)
    {
        if (!tokens[and].IsWord("AND"))
        {
            return false;
        }

        var depth = 0;
        for (var i = and - 1; i >= 0; i--)
        {
            if (tokens[i].IsSymbol(")"))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol("(") && --depth < 0)
            {
                return false;
            }
            else if (depth == 0 && tokens[i].IsWord("BETWEEN"))
            {
                return true;
            }
            else if (depth == 0 && NameFollows.Any(word => tokens[i].IsWord(word)))
            {
                return false; // another condition
            }
        }

        return false;
    }

    /// <summary>Words a table, a column or an alias follows – not a value, as behind an operator, LIKE or in a list.</summary>
    private static readonly string[] NameFollows = ["WHERE", "AND", "OR", "NOT", "HAVING", "WHEN", "FROM", "JOIN", "INTO", "UPDATE", "TABLE", "VIEW", "INDEX", "SEQUENCE", "TRIGGER", "ON", "AS", "WITH", "SELECT", "BY", "SET"];

    /// <summary>
    /// The text for agents (WP-99 M4): every string literal as <c>'***'</c>, every comment as <c>/* *** */</c> – a comment
    /// carries what an app wrote into it (EF Core's <c>TagWith</c>, <c>TagWithCallSite</c> with a path under the user's
    /// profile, sqlcommenter's host; review of M4) – and with <paramref name="numbers"/> every number as <c>***</c> (a
    /// connection that hides columns: a number can be a value of one). A comment that runs to the end, also a cut one, is
    /// masked to the end.
    /// </summary>
    public static string WithoutValues(string sql, bool numbers)
    {
        if (!sql.Contains('\'') && !sql.Contains("--", StringComparison.Ordinal) && !sql.Contains("/*", StringComparison.Ordinal) && !numbers)
        {
            return sql;
        }

        var text = new StringBuilder(sql);
        foreach (var token in SqlTokenizer.Tokenize(sql).Reverse())
        {
            var mask = token.Kind switch
            {
                SqlTokenKind.Text => $"'{Mask}'",
                SqlTokenKind.Comment => $"/* {Mask} */",
                SqlTokenKind.Number when numbers => Mask,
                _ => null,
            };
            if (mask is not null)
            {
                text.Remove(token.Start, token.Length).Insert(token.Start, mask);
            }
        }

        return text.ToString();
    }
}
