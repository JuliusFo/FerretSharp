namespace FerretSharp.Core.Query;

/// <summary>
/// A statement in a PL/SQL block that would end the workspace's transaction or change the schema or the session (WP-94):
/// <c>COMMIT</c>, <c>ROLLBACK</c>, <c>SAVEPOINT</c>, <c>SET TRANSACTION</c>, <c>ALTER SESSION</c> and DDL.
/// </summary>
/// <param name="Word">The statement's first word in upper case.</param>
/// <param name="Start">Where the word is, within the block's text.</param>
/// <param name="ClosingCommit">
/// A <c>COMMIT;</c> right before the block's last <c>END;</c> and nothing else of the kind: the block can run without it
/// (<see cref="SqlPlSql.WithoutClosingCommit"/>, decision of the user).
/// </param>
public sealed record SqlBlockProblem(string Word, int Start, int Length, bool ClosingCommit);

/// <summary>
/// The text check of a PL/SQL block before it runs in the workspace's transaction (WP-94, ADR 0053): a block must not end
/// that transaction – its savepoint, the undo stack and the explicit commit would be gone. <c>ALTER SESSION DISABLE COMMIT
/// IN PROCEDURE</c> stops stored code only, not the block's own statements (measured, <c>PlSqlBehaviorTests</c>), so they are
/// looked for in the text: at the start of a PL/SQL statement, outside of strings and comments. Not a parser – dynamic SQL
/// (<c>EXECUTE IMMEDIATE 'COMMIT'</c>, <c>DBMS_SQL</c>, <c>DBMS_TRANSACTION.COMMIT</c>) passes; the session sees that
/// afterwards by the transaction ID.
/// </summary>
public static class SqlPlSql
{
    /// <summary>Statements that end the transaction or change the session, besides DDL (<see cref="SqlClassifier.DdlWords"/>).</summary>
    private static readonly HashSet<string> TransactionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "COMMIT", "ROLLBACK", "SAVEPOINT", "SET", "TRUNCATE",
    };

    /// <summary>Words a PL/SQL statement follows: <c>BEGIN COMMIT;</c>, <c>THEN ROLLBACK;</c>, <c>ELSE …</c>, <c>LOOP …</c>.</summary>
    private static readonly HashSet<string> StatementStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "BEGIN", "THEN", "ELSE", "LOOP", "EXCEPTION",
    };

    /// <summary>
    /// <see cref="SqlBlockProblem.Word"/> of an autonomous transaction declared in the block (review 3.75.0, A9, measured in
    /// <c>PlSqlBehaviorTests</c>): its commit passes DISABLE COMMIT IN PROCEDURE and leaves the transaction ID as it was – the
    /// block would stand in the undo stack as one to take back, though what it did is committed.
    /// </summary>
    public const string AutonomousTransaction = "PRAGMA AUTONOMOUS_TRANSACTION";

    /// <summary>The first statement of <paramref name="block"/> that would end the transaction; null if there is none.</summary>
    public static SqlBlockProblem? ProblemOf(string block) => ProblemOf(SqlTokenizer.Significant(block));

    /// <summary>
    /// The pragma's name as a word in any case, or in quotes in upper case – Oracle takes "AUTONOMOUS_TRANSACTION" too, while
    /// "autonomous_transaction" is PLS-00127 (code review R10 #5, measured).
    /// </summary>
    private static bool IsAutonomousTransaction(SqlToken token) =>
        token.IsWord("AUTONOMOUS_TRANSACTION")
        || (token.Kind == SqlTokenKind.QuotedIdentifier && string.Equals(token.Value, "AUTONOMOUS_TRANSACTION", StringComparison.Ordinal));

    /// <summary>The same for the block's tokens without spaces and comments (shared with the session's guard).</summary>
    internal static SqlBlockProblem? ProblemOf(IReadOnlyList<SqlToken> tokens)
    {
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsWord("PRAGMA") && i + 1 < tokens.Count && IsAutonomousTransaction(tokens[i + 1]))
            {
                return new SqlBlockProblem(AutonomousTransaction, token.Start, tokens[i + 1].End - token.Start, ClosingCommit: false);
            }

            if (token.Kind != SqlTokenKind.Word || !StartsStatement(tokens, i)
                || !(TransactionWords.Contains(token.Value) || SqlClassifier.DdlWords.Contains(token.Value)))
            {
                continue;
            }

            return new SqlBlockProblem(token.Value.ToUpperInvariant(), token.Start, token.Length, IsClosingCommit(tokens, i));
        }

        return null;
    }

    /// <summary>
    /// The block without its closing <c>COMMIT;</c> (the user's decision: offered when that is the only problem); null if the
    /// block has none or another problem as well. The rest of the text stays as written.
    /// </summary>
    public static string? WithoutClosingCommit(string block)
    {
        var tokens = SqlTokenizer.Significant(block);
        if (ProblemOf(tokens) is not { ClosingCommit: true } problem)
        {
            return null;
        }

        var at = tokens.FindIndex(t => t.Start == problem.Start);
        var semicolon = tokens.FindIndex(at, t => t.IsSymbol(";"));
        var stripped = block[..problem.Start] + block[tokens[semicolon].End..];
        return ProblemOf(stripped) is null ? stripped : null;
    }

    /// <summary>
    /// A PL/SQL statement starts at <paramref name="i"/>: after <c>;</c>, a label (<c>&lt;&lt;name&gt;&gt;</c>) or a word that
    /// opens a statement list, also <c>$END</c> of conditional compilation (review WP-94, 2: <c>$IF … $THEN NULL; $END
    /// COMMIT;</c> got through). Not after a dot – <c>pkg.commit</c> is a call.
    /// </summary>
    private static bool StartsStatement(IReadOnlyList<SqlToken> tokens, int i)
    {
        var before = tokens[i - 1];
        return before.IsSymbol(";")
               || (before.Kind == SqlTokenKind.Word && StatementStarts.Contains(before.Value))
               || (before.IsWord("END") && i > 1 && tokens[i - 2].IsSymbol("$"))
               || (before.IsSymbol(">") && i > 1 && tokens[i - 2].IsSymbol(">"));
    }

    /// <summary><c>COMMIT [WORK];</c> followed only by <c>END [name];</c> – the block's last statement.</summary>
    private static bool IsClosingCommit(IReadOnlyList<SqlToken> tokens, int i)
    {
        if (!tokens[i].IsWord("COMMIT"))
        {
            return false;
        }

        var next = i + 1;
        if (next < tokens.Count && tokens[next].IsWord("WORK"))
        {
            next++;
        }

        if (next >= tokens.Count || !tokens[next].IsSymbol(";") || ++next >= tokens.Count || !tokens[next].IsWord("END"))
        {
            return false;
        }

        next++;
        if (next < tokens.Count && tokens[next].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
        {
            next++;
        }

        // END without ";" at the end of the text is fine too (the splitter hands a block with its ";", a selection may not).
        return next == tokens.Count || (tokens[next].IsSymbol(";") && next == tokens.Count - 1);
    }
}
