using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FerretSharp.Core.Query;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// The statement guards of <see cref="OracleSession"/> (CLAUDE.md section 2, ADR 0006): which statement may take which
/// path. Not a SQL parser – a tripwire against programming mistakes. Built on the SQL editor's tokenizer and classifier,
/// and only on those two (R4b), so comments, <c>q'[…]'</c> literals and quoted names are seen the same way the editor sees
/// them (since WP-17 user SQL reaches the read path, a comment with a <c>;</c> must not make a query look like two
/// statements).
/// </summary>
internal static partial class StatementGuard
{
    /// <summary>
    /// A single plain query: starts with SELECT or WITH, no FOR UPDATE (row locks), no PL/SQL function of its own – one with an
    /// autonomous transaction writes, also from a read-only snapshot.
    /// </summary>
    public static bool IsQuery(string sql) =>
        Significant(sql) is { } tokens && StartsWithQuery(tokens) && !HasForUpdate(tokens) && !SqlClassifier.DeclaresFunctionAnywhere(tokens);

    /// <summary>
    /// <see cref="IsQuery"/> for SQL of agents, which is foreign input: also without <c>WITH FUNCTION</c> or <c>WITH PROCEDURE</c>
    /// anywhere in the text, be it in a literal, a name or a comment. That does not depend on where the tokenizer ends a literal –
    /// each difference to Oracle hid a function with an autonomous transaction, which writes (deep review 3.84.0 outside input,
    /// OA1) – nor on the database's character set: an 8-bit one makes ASCII of look-alikes (<c>ℚ</c> becomes <c>Q</c>, <c>′</c> becomes
    /// <c>'</c>; measured with <c>CONVERT</c>, whether the driver's way does the same is not).
    /// </summary>
    public static bool IsAgentQuery(string sql) => IsQuery(sql) && !SqlClassifier.HasLoneSurrogate(sql) && !FunctionClause().IsMatch(Folded(sql));

    /// <summary>Compatibility forms as their base letters, without accents: <c>Ｆ</c>, <c>ℱ</c> as F, <c>Ŵ</c> as W.</summary>
    private static string Folded(string sql) =>
        sql.All(char.IsAscii) ? sql : string.Concat(sql.Normalize(NormalizationForm.FormKD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));

    // Per letter also what a character set in use converts to it. Between the words blanks, comments and anything else but words;
    // atomic, as a comment ends at its first */.
    [GeneratedRegex(
        @"W[Iı\u0197\uF8F8\uF8FA][TÞŦƮΘƫτ\u252C\u2564-\u2566][HĦһ](?>(?:[/\u2044\u2215´][*×\u2217].*?[*×\u2217][/\u2044\u2215´]|[-\u00AD\u00AF\u2010-\u2015\u2212\u2500-\u25AC]{2}[^\n]*\n|\W)+)"
        + @"(?:[FƑΦƒφ\uF8FD]U[N\u2229][C¢©][TÞŦƮΘƫτ\u252C\u2564-\u2566][Iı\u0197\uF8F8\uF8FA][OØŒƟΩ\u263A\u263B][N\u2229]"
        + @"|[P₧℘π][R®][OØŒƟΩ\u263A\u263B][C¢©][Eℇðε℮][DÐĐƉðδ\u266A\u266B]U[R®][Eℇðε℮])(?![A-Za-z0-9_$#])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex FunctionClause();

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
