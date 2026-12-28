using System.Text;
using System.Text.RegularExpressions;

namespace FerretSharp.Core.Query;

/// <summary>
/// Passwords in a statement's text – <c>CREATE/ALTER USER … IDENTIFIED BY</c>, a database link's
/// <c>CONNECT TO … IDENTIFIED BY</c>, credentials a block hands over – masked before the text goes into the log or the SQL history (review 3.31.0, A10).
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
    /// Review 3.83.0 SQL run: a password typed without the quotes it needs (<c>2024Winter</c>, <c>a!b</c>) is masked up to the next
    /// blank, comma or <c>;</c> – just such a statement fails and is logged (A16). A block or CALL that hands over credentials loses
    /// its other literals too (A17, decision of the user): the history no longer runs it as it was. A trigger (proposal, not confirmed), a
    /// query, its explain plan and DML (review 3.86.0, A2, decision of the user) lose only those they hand over.
    /// </remarks>
    public static string Redact(string sql)
    {
        if (!SecretWords().IsMatch(sql))
        {
            return sql;
        }

        var tokens = SqlTokenizer.Significant(sql);
        var secrets = new List<(int Start, int Length)>();

        // Masks the password at a token, with all that follows it without a gap – up to a REPLACE behind its closing quote or a comment, or
        // the old password after that stayed (code review R17, 3); the index of its last token.
        int Hide(int at)
        {
            var end = tokens[at].End;
            while (end < sql.Length && !char.IsWhiteSpace(sql[end]) && sql[end] is not (',' or ';'))
            {
                end++;
            }

            for (var next = at + 1; next < tokens.Count && tokens[next].Start < end; next++)
            {
                if (tokens[next].IsWord("REPLACE")
                    && (tokens[next - 1].Kind is SqlTokenKind.QuotedIdentifier or SqlTokenKind.Text || tokens[next - 1].End < tokens[next].Start))
                {
                    end = tokens[next].Start;
                }
            }

            secrets.Add((tokens[at].Start, end - tokens[at].Start));
            while (at + 1 < tokens.Count && tokens[at + 1].Start < end)
            {
                at++;
            }

            return at;
        }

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
                at = Hide(at);
            }
            while (at + 2 < tokens.Count && tokens[++at].IsSymbol(","));

            if (at + 1 < tokens.Count && tokens[at].IsWord("REPLACE"))
            {
                Hide(at + 1);
            }
        }

        if (HandsOverCredentials(sql, tokens))
        {
            secrets.AddRange(tokens.Where(t => t.Kind == SqlTokenKind.Text && !HasIdentifiedBy(sql, t)).Select(t => (t.Start, t.Length)));
        }
        else if (tokens.Count > 0 && SqlClassifier.KindOf(tokens) is not (SqlStatementKind.Ddl or SqlStatementKind.PlSqlObject))
        {
            // Also EXPLAIN PLAN … FOR a query, whose failure is shown and logged with its text, and a query in parentheses (code review R36, 1).
            // Not DDL: a table APP_PASSWORDS (…) looks like such a call.
            secrets.AddRange(HandedOver(tokens).Where(t => !HasIdentifiedBy(sql, t)).Select(t => (t.Start, t.Length)));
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

    /// <summary>
    /// A block or a <c>CALL</c> with a name for credentials in it (<c>DBMS_CREDENTIAL.CREATE_CREDENTIAL('C1', 'app', 'x')</c>,
    /// <c>UTL_HTTP.SET_AUTHENTICATION</c>, a variable <c>v_password</c>) or an <c>IDENTIFIED BY</c> in a literal, whose password may
    /// be in any other one.
    /// </summary>
    private static bool HandsOverCredentials(string sql, List<SqlToken> tokens) =>
        tokens.Count > 0 && SqlClassifier.KindOf(tokens) is SqlStatementKind.PlSql or SqlStatementKind.Call
        && tokens.Index().Any(t => t.Item.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier ? NamesCredentials(tokens, t.Index)
            : t.Item.Kind == SqlTokenKind.Text && HasIdentifiedBy(sql, t.Item));

    /// <summary>A name for credentials; <c>AUTH</c> only of <c>UTL_SMTP</c>, alone it is too common a word.</summary>
    private static bool NamesCredentials(List<SqlToken> tokens, int i) => CredentialNames().IsMatch(tokens[i].Value)
        || (i >= 2 && tokens[i].IsWord("AUTH") && tokens[i - 1].IsSymbol(".") && tokens[i - 2].IsWord("UTL_SMTP"));

    /// <summary>
    /// The literals in the arguments of the calls that hand over credentials, by the name of the call (<c>utl_http.set_authentication(…)</c>)
    /// or of an argument (<c>p_password => …</c>). Where <see cref="HandsOverCredentials"/> masked too much: a trigger that audits a
    /// table with a column <c>PASSWORD_HASH</c>, or a query with <c>LIKE '%PASSWORD%'</c>, would stand in the history without its literals.
    /// </summary>
    private static IEnumerable<SqlToken> HandedOver(List<SqlToken> tokens)
    {
        var calls = new HashSet<int>(); // the opening parenthesis of each
        var open = new Stack<int>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                open.Push(i);
                for (var name = i - 1; name >= 0 && tokens[name].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier; name -= 2)
                {
                    if (NamesCredentials(tokens, name))
                    {
                        calls.Add(i);
                    }

                    if (name == 0 || !(tokens[name - 1].IsSymbol(".") || tokens[name - 1].IsSymbol("@"))) // behind @ the database link
                    {
                        break;
                    }
                }
            }
            else if (tokens[i].IsSymbol(")"))
            {
                open.TryPop(out _);
            }
            else if (tokens[i].IsSymbol("=>") && open.TryPeek(out var list) && NamesCredentials(tokens, i - 1))
            {
                calls.Add(list);
            }
        }

        var inCall = new Stack<bool>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var masks = inCall.TryPeek(out var around) && around;
            if (tokens[i].IsSymbol("("))
            {
                inCall.Push(masks || calls.Contains(i));
            }
            else if (tokens[i].IsSymbol(")"))
            {
                inCall.TryPop(out _);
            }
            else if (masks && tokens[i].Kind == SqlTokenKind.Text)
            {
                yield return tokens[i];
            }
        }
    }

    private static bool HasIdentifiedBy(string sql, SqlToken token) => IdentifiedBy().Match(sql, token.Start, token.Length).Success;

    [GeneratedRegex("IDENTIFIED|UTL_SMTP|" + CredentialPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretWords();

    [GeneratedRegex(CredentialPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialNames();

    private const string CredentialPattern = "CREDENTIAL|PASSWORD|PASSWORT|PASSWD|KENNWORT|PWD|SET_AUTHENTICATION|SET_WALLET|SIMPLE_BIND";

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
    /// <c>WHERE ("Name" …</c>, but not <c>= UPPER("Miller")</c>. So does one in the columns of an INSERT or of SET: which ones a
    /// refused write had is what the log is read for. When in doubt it is masked – this is only the log.
    /// </remarks>
    public static string WithoutLiterals(string sql)
    {
        // No shortcut for a text without quotes: what opens a literal, a name or a comment only the tokenizer knows (’, ”, full-width
        // signs) – pasted from a document, the value stayed in the log (R26).
        var tokens = SqlTokenizer.Tokenize(sql);
        var significant = tokens.Where(t => t.Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment)).ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unknown = new List<SqlToken>();
        var columnsUntil = -1; // the end of the column list of INSERT INTO … (…)
        for (var i = 0; i < significant.Count; i++)
        {
            if (significant[i].IsWord("INTO"))
            {
                columnsUntil = Math.Max(columnsUntil, EndOfInsertColumns(significant, i));
            }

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
                || before >= 0 && NameFollows.Any(word => significant[before].IsWord(word)) && !IsUpperBound(significant, before)
                || i < columnsUntil
                || i > 0 && significant[i - 1].IsSymbol(",") && i + 1 < significant.Count && significant[i + 1].IsSymbol("=")
                    && ClauseBefore(significant, i - 1) == "SET";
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
        return Masked(sql, tokens, token => token.Kind switch
        {
            SqlTokenKind.Text => $"'{Mask}'",
            SqlTokenKind.Comment => $"/* {Mask} */",
            SqlTokenKind.QuotedIdentifier when masked.Contains(token.Start) => $"\"{Mask}\"",
            _ => null,
        });
    }

    /// <summary>
    /// The text with the tokens <paramref name="maskOf"/> gives a mask for replaced by it. Built from front to back: replacing them in
    /// place moved the rest for each one (a block of 40,000 literals took 21 s, on the UI thread – review 3.83.0 SQL run, A19).
    /// </summary>
    private static string Masked(string sql, IReadOnlyList<SqlToken> tokens, Func<SqlToken, string?> maskOf)
    {
        var text = new StringBuilder(sql.Length);
        var copied = 0;
        foreach (var token in tokens)
        {
            if (maskOf(token) is { } mask)
            {
                text.Append(sql, copied, token.Start - copied).Append(mask);
                copied = token.End;
            }
        }

        return text.Append(sql, copied, sql.Length - copied).ToString();
    }

    /// <summary>The <c>AND</c> at <paramref name="and"/> belongs to a <c>BETWEEN</c>: a value follows, no condition.</summary>
    private static bool IsUpperBound(List<SqlToken> tokens, int and) =>
        tokens[and].IsWord("AND") && ClauseBefore(tokens, and) == "BETWEEN";

    /// <summary>
    /// The closing parenthesis of the column list behind the table of an <c>INTO</c>; -1 if there is no list of nothing but names
    /// (<c>INTO t (UPPER("Miller"))</c>).
    /// </summary>
    private static int EndOfInsertColumns(List<SqlToken> tokens, int into)
    {
        static bool IsIdentifier(SqlToken token) => token.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier;

        var i = into + 1;
        while (i + 1 < tokens.Count && IsIdentifier(tokens[i]) && tokens[i + 1].IsSymbol("."))
        {
            i += 2;
        }

        if (i + 1 >= tokens.Count || !IsIdentifier(tokens[i]) || !tokens[i + 1].IsSymbol("("))
        {
            return -1;
        }

        for (i += 2; i + 1 < tokens.Count && IsIdentifier(tokens[i]); i += 2)
        {
            if (tokens[i + 1].IsSymbol(")"))
            {
                return i + 1;
            }

            if (!tokens[i + 1].IsSymbol(","))
            {
                return -1;
            }
        }

        return -1;
    }

    /// <summary>The nearest word of <see cref="NameFollows"/>, or <c>BETWEEN</c>, before a token within the same parentheses; null if there is none.</summary>
    private static string? ClauseBefore(List<SqlToken> tokens, int token)
    {
        var depth = 0;
        for (var i = token - 1; i >= 0; i--)
        {
            if (tokens[i].IsSymbol(")"))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol("(") && --depth < 0)
            {
                return null;
            }
            else if (depth == 0 && (tokens[i].IsWord("BETWEEN") ? "BETWEEN" : NameFollows.FirstOrDefault(word => tokens[i].IsWord(word))) is { } clause)
            {
                return clause;
            }
        }

        return null;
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
        return Masked(sql, SqlTokenizer.Tokenize(sql), token => token.Kind switch
        {
            SqlTokenKind.Text => $"'{Mask}'",
            SqlTokenKind.Comment => $"/* {Mask} */",
            SqlTokenKind.Number when numbers => Mask,
            _ => null,
        });
    }
}
