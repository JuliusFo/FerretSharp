using System.Globalization;
using System.Text;
using FerretSharp.Core.Query;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// The statement guards of <see cref="OracleSession"/> (CLAUDE.md section 2, ADR 0006): which statement may take which
/// path. Not a SQL parser – a tripwire against programming mistakes. Built on the SQL editor's tokenizer and classifier,
/// and only on those two (R4b), so comments, <c>q'[…]'</c> literals and quoted names are seen the same way the editor sees
/// them (since WP-17 user SQL reaches the read path, a comment with a <c>;</c> must not make a query look like two
/// statements).
/// </summary>
internal static class StatementGuard
{
    /// <summary>
    /// A single plain query: starts with SELECT or WITH, no FOR UPDATE (row locks), no PL/SQL function of its own – one with an
    /// autonomous transaction writes, also from a read-only snapshot.
    /// </summary>
    public static bool IsQuery(string sql) =>
        Significant(sql) is { } tokens && StartsWithQuery(tokens) && !HasForUpdate(tokens) && !SqlClassifier.DeclaresFunctionAnywhere(tokens);

    /// <summary>
    /// <see cref="IsQuery"/> for SQL of agents, which is foreign input. Two rules that do not depend on where the tokenizer or the
    /// database ends a literal, a name or a comment – each difference hid a function with an autonomous transaction, which writes
    /// (deep review 3.84.0 outside input, OA1; two attempts to recognize the clause itself were got round):
    /// the words <c>WITH</c> and <c>FUNCTION</c> or <c>PROCEDURE</c> do not both stand in the text, wherever and in whatever order; and
    /// it holds only ASCII and letters with accents, so that no character set makes a quote, a comment or a letter of anything else
    /// (<c>ℚ</c> reaches a WE8MSWIN1252 database as <c>Q</c>, measured through the driver). Other text goes into a bind.
    /// A third in the same way: no inline external table (<c>FROM EXTERNAL (…)</c>, <c>EXTERNAL MODIFY (…)</c>) – with rights on a
    /// directory it writes log files on the server and may start a program there.
    /// </summary>
    public static bool IsAgentQuery(string sql) =>
        sql.Length <= MaxAgentQuery && Unaccented(sql) is { } plain
        && !(HasWord(plain, "WITH") && HasAnyWord(plain, "FUNCTION", "PROCEDURE"))
        && !(HasWord(plain, "EXTERNAL") && HasAnyWord(plain, "DIRECTORY", "LOCATION", "ACCESS", "MODIFY"))
        && IsQuery(sql);

    private static bool HasAnyWord(string text, params ReadOnlySpan<string> words)
    {
        foreach (var word in words)
        {
            if (HasWord(text, word))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Longer SQL of an agent is refused before it is looked at.</summary>
    internal const int MaxAgentQuery = 200_000;

    /// <summary>The text with <c>ä</c> as <c>a</c>, as an ASCII database would read it; null if it holds anything but ASCII and such letters.</summary>
    private static string? Unaccented(string sql)
    {
        if (sql.All(char.IsAscii))
        {
            return sql;
        }

        var plain = new StringBuilder(sql.Length);
        foreach (var c in sql)
        {
            if (char.IsAscii(c))
            {
                plain.Append(c);
            }
            else if (!char.IsSurrogate(c) && c.ToString().Normalize(NormalizationForm.FormD) is [var letter, .. var marks] && char.IsAsciiLetter(letter)
                     && marks.All(m => char.GetUnicodeCategory(m) == UnicodeCategory.NonSpacingMark))
            {
                plain.Append(letter);
            }
            else if (c == 'ß')
            {
                plain.Append("ss");
            }
            else
            {
                return null;
            }
        }

        return plain.ToString();
    }

    /// <summary>The word with no character of a name behind it; what stands before it does not matter (<c>1WITH</c>).</summary>
    private static bool HasWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (i + word.Length == text.Length || !(char.IsAsciiLetterOrDigit(text[i + word.Length]) || text[i + word.Length] is '_' or '$' or '#'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A single INSERT, UPDATE, DELETE or MERGE. Never DDL: it would commit implicitly, also inside a read-only transaction.</summary>
    public static bool IsWrite(string sql) =>
        Significant(sql) is [var first, ..] && (first.IsWord("INSERT") || first.IsWord("UPDATE") || first.IsWord("DELETE") || first.IsWord("MERGE"));

    /// <summary>
    /// A single DDL statement as the SQL editor runs it (WP-22, ADR 0019): CREATE, ALTER, DROP, COMMENT, GRANT … – never
    /// TRUNCATE, ALTER SESSION/SYSTEM, PL/SQL blocks or PL/SQL objects other than a trigger on a table or view (WP-26,
    /// ADR 0021), and no bind variables (Oracle allows none in DDL).
    /// </summary>
    public static bool IsDdl(string sql)
    {
        var tokens = WithoutTerminator(SqlTokenizer.Significant(sql));
        return tokens.Count > 0 && SqlClassifier.KindOf(tokens) switch
        {
            SqlStatementKind.Ddl => !tokens.Any(t => t.IsSymbol(";")) && !tokens.Any(t => t.Kind == SqlTokenKind.Bind),

            // Its body holds ";" and ":new"/":old" – one statement all the same: Oracle compiles everything after CREATE as
            // the trigger, so text behind its END is a compile error, never a second statement.
            SqlStatementKind.Trigger => true,
            _ => false,
        };
    }

    /// <summary>
    /// A single PL/SQL block (<c>BEGIN</c>/<c>DECLARE</c>) without a statement in it that ends the transaction or changes the
    /// session (<see cref="SqlPlSql"/>, WP-94, ADR 0053) – Oracle runs the whole text as one block, text behind its END is a
    /// compile error – or a single <c>CALL</c>. Never SQL*Plus' EXEC, never a PL/SQL object (that is DDL).
    /// </summary>
    public static bool IsPlSql(string sql)
    {
        var tokens = SqlTokenizer.Significant(sql);
        return tokens.Count > 0 && !SqlClassifier.HasUncertainText(tokens) && SqlClassifier.KindOf(tokens) switch
        {
            SqlStatementKind.PlSql => SqlPlSql.ProblemOf(tokens) is null,
            // Oracle refuses CALL with a ";" (ORA-00911) – the editor hands statements without it.
            SqlStatementKind.Call => tokens[0].IsWord("CALL") && !tokens.Any(t => t.IsSymbol(";")),
            _ => false,
        };
    }

    /// <summary>A single query ending in FOR UPDATE WAIT n (up to 3 digits) or FOR UPDATE NOWAIT – never one that waits forever.</summary>
    public static bool IsLock(string sql) =>
        Significant(sql) is { } tokens && StartsWithQuery(tokens) && tokens switch
        {
            [.., var f, var u, var nowait] when f.IsWord("FOR") && u.IsWord("UPDATE") && nowait.IsWord("NOWAIT") => true,
            [.., var f, var u, var wait, var seconds] when f.IsWord("FOR") && u.IsWord("UPDATE") && wait.IsWord("WAIT") => IsWaitSeconds(seconds),
            _ => false,
        };

    /// <summary>
    /// The tokens without spaces and comments, without trailing <c>;</c>; null if that is no single statement, or cannot be told
    /// for sure (<see cref="SqlClassifier.HasUncertainText"/>).
    /// </summary>
    private static List<SqlToken>? Significant(string sql)
    {
        var tokens = WithoutTerminator(SqlTokenizer.Significant(sql));
        return tokens.Count == 0 || tokens.Any(t => t.IsSymbol(";")) || SqlClassifier.HasUncertainText(tokens) ? null : tokens;
    }

    private static List<SqlToken> WithoutTerminator(List<SqlToken> tokens)
    {
        while (tokens.Count > 0 && tokens[^1].IsSymbol(";"))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        return tokens;
    }

    private static bool StartsWithQuery(List<SqlToken> tokens) => tokens[0].IsWord("SELECT") || tokens[0].IsWord("WITH");

    private static bool HasForUpdate(List<SqlToken> tokens)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i].IsWord("FOR") && tokens[i + 1].IsWord("UPDATE"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWaitSeconds(SqlToken token) =>
        token.Kind == SqlTokenKind.Number && token.Value.Length <= 3 && int.TryParse(token.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
}
