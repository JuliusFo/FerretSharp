using System.Globalization;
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
    /// <see cref="IsQuery"/>, also as a database of another character set may read the text – for SQL of agents. Oracle's
    /// conversion makes ASCII of look-alikes (measured with <c>CONVERT</c>: in WE8MSWIN1252 <c>＇</c> becomes <c>'</c> and
    /// <c>；</c> becomes <c>;</c>), so a literal could end earlier there. Whether the driver's way does the same is not measured.
    /// </summary>
    public static bool IsQueryInAnyCharacterSet(string sql) => IsQuery(sql) && (sql.All(char.IsAscii) || IsQuery(string.Concat(sql.Select(LookAlike))));

    private static char LookAlike(char c) => c switch
    {
        '\u00B4' or '\u02B9' or '\u02BC' or '\u02C8' or '\u2032' or '\uFF07' => '\'',
        '\u02BA' or '\u030E' or '\uFF02' => '"',
        '\u037E' or '\uFF1B' => ';',
        '\u2044' or '\u2215' or '\uFF0F' => '/',
        '\u2217' or '\uFF0A' => '*',
        '\u00AD' or '\u2010' or '\u2011' or '\u2015' or '\u2212' or '\u2500' or '\u252C' or '\u2534' or '\u2550' or (>= '\u2564' and <= '\u2569') or '\uFF0D' => '-',
        _ => c,
    };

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
