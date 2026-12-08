using System.Text.RegularExpressions;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>A statement of the SQL editor, checked and bound, ready to run.</summary>
/// <param name="Number">Position in the script (1, 2 …); 0 for a single statement (Ctrl+Enter).</param>
public sealed record PlannedStatement(int Number, SqlStatement Statement, SqlStatementInfo Info, QuerySpec Query);

/// <summary>Why nothing runs: a statement that would be refused, needs an unlocked workspace or a missing value.</summary>
/// <param name="Statement">The statement it is about (marked in the editor).</param>
/// <param name="NeedsUnlock">DML on a read-only workspace: unlocking it would help.</param>
public sealed record PlanProblem(SqlStatement Statement, string Message, bool NeedsUnlock)
{
    /// <summary>Where in the editor the problem is, if it is one place of the statement (a COMMIT in a block); else the statement.</summary>
    public (int Start, int Length)? Mark { get; init; }

    /// <summary>
    /// A PL/SQL block that ends with <c>COMMIT;</c> (WP-94, decision of the user): its text without it, to run instead after
    /// the user chose to; null otherwise.
    /// </summary>
    public string? WithoutClosingCommit { get; init; }
}

/// <summary>
/// What the SQL editor is about to run (WP-17/18, R2 out of the view): every statement is checked before anything runs –
/// allowed at all, a writable workspace for DML, PL/SQL and DDL, no DML or PL/SQL before DDL (WP-22, WP-94), values for all binds – so a script never stops halfway over something
/// that was clear beforehand. Either <see cref="Statements"/> or <see cref="Problem"/>.
/// </summary>
public sealed record SqlScriptPlan(IReadOnlyList<PlannedStatement> Statements, PlanProblem? Problem)
{
    private static readonly Regex QuotedName = new("\"([^\"]+)\"", RegexOptions.CultureInvariant);

    /// <param name="single">Ctrl+Enter: one statement, numbered 0 and named without "Statement n".</param>
    public static SqlScriptPlan Prepare(IReadOnlyList<SqlStatement> statements, IReadOnlyList<SqlVariable> variables, bool writable, bool single)
    {
        var planned = new List<PlannedStatement>();
        int? firstDml = null;
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            var info = SqlScript.Analyze(statement.Text);
            var (problem, needsUnlock) = (info.Rejection, false);
            QuerySpec? query = null;
            if (problem is null && !info.IsQuery && !writable)
            {
                problem = info.IsPlSql ? QueryText.SqlPlanReadOnlyPlSql
                    : TextFormat.Format(info.IsDdl ? QueryText.SqlPlanReadOnlyDdl : QueryText.SqlPlanReadOnly, info.FirstWord);
                needsUnlock = true;
            }
            else if (problem is null && info.IsDdl && firstDml is { } dml)
            {
                // The DDL would commit what the script wrote before it (DML or a PL/SQL block) – silently, without the user's commit.
                problem = TextFormat.Format(QueryText.SqlPlanDmlBeforeDdl, info.FirstWord, dml);
            }
            else if (problem is null)
            {
                try
                {
                    query = SqlBinds.Bind(statement.Text, info.Binds, variables);
                }
                catch (SqlBindException ex)
                {
                    problem = ex.Message;
                }
            }

            if (query is null)
            {
                var message = single ? problem! : TextFormat.Format(QueryText.SqlPlanStatementProblem, i + 1, problem);
                return new SqlScriptPlan([], new PlanProblem(statement, message, needsUnlock)
                {
                    Mark = info.BlockProblem is { } block && info.Rejection is not null ? (statement.Start + block.Start, block.Length) : null,
                    WithoutClosingCommit = info.BlockProblem is { ClosingCommit: true } ? SqlPlSql.WithoutClosingCommit(statement.Text) : null,
                });
            }

            planned.Add(new PlannedStatement(single ? 0 : i + 1, statement, info, query));
            if (info.Writes)
            {
                firstDml ??= i + 1;
            }
        }

        return new SqlScriptPlan(planned, null);
    }

    /// <summary>
    /// The plan with the text binds of each statement national where they are compared with a national column
    /// (<see cref="SqlBinds.FollowColumnsAsync(QuerySpec, SqlStatementInfo, SchemaCache?, IReadOnlyDictionary{string, ColumnInfo}?, CancellationToken)"/>,
    /// review 3.76.0 structure, A3); a plan with a problem as it is.
    /// </summary>
    /// <exception cref="Connections.DatabaseException">A table the plan compares a text bind with could not be read.</exception>
    public Task<SqlScriptPlan> FollowColumnsAsync(SchemaCache? schema, CancellationToken cancellationToken) =>
        FollowColumnsAsync(schema, null, cancellationToken);

    /// <param name="valuesFrom">The column a bind's value was taken from, for a bind compared with none (R12 review, 2).</param>
    private async Task<SqlScriptPlan> FollowColumnsAsync(
        SchemaCache? schema, IReadOnlyDictionary<string, ColumnInfo>? valuesFrom, CancellationToken cancellationToken)
    {
        if (Problem is not null || (schema is null && valuesFrom is null))
        {
            return this;
        }

        var statements = new List<PlannedStatement>(Statements.Count);
        foreach (var statement in Statements)
        {
            statements.Add(statement with
            {
                Query = await SqlBinds.FollowColumnsAsync(statement.Query, statement.Info, schema, valuesFrom, cancellationToken),
            });
        }

        return this with { Statements = statements };
    }

    /// <summary>
    /// <see cref="FollowColumnsAsync(SchemaCache?, CancellationToken)"/> for a run. A plan that writes waits for the columns
    /// however long it takes – a text bound in the database character set stores "?" for what it lacks (R12 review, 1) –, and
    /// a table it cannot read throws (R12 review, 10): nothing of it may run. One that only reads waits up to
    /// <paramref name="limit"/>, or until a table cannot be read, and then runs as typed – <c>AsTyped</c> says so, only
    /// <paramref name="valuesFrom"/> counts then. The schema goes on reading the table, so the next run has its columns.
    /// </summary>
    /// <param name="valuesFrom">The column a bind's value was taken from, for a bind compared with none (R12 review, 2).</param>
    /// <exception cref="Connections.DatabaseException">The plan writes, and a table it compares a text bind with could not be read.</exception>
    public async Task<(SqlScriptPlan Plan, bool AsTyped)> FollowColumnsAsync(
        SchemaCache? schema, IReadOnlyDictionary<string, ColumnInfo>? valuesFrom, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (Statements.Any(s => s.Info.Writes))
        {
            return (await FollowColumnsAsync(schema, valuesFrom, cancellationToken), false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            return (await FollowColumnsAsync(schema, valuesFrom, timeout.Token), false);
        }
        catch (Exception ex) when (ex is Connections.DatabaseException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (await FollowColumnsAsync(null, valuesFrom, cancellationToken), true);
        }
    }

    /// <summary>DDL among the statements (WP-22): asked before, with the open transaction rolled back first.</summary>
    public bool HasDdl => Statements.Any(s => s.Info.IsDdl);

    /// <summary>
    /// Asked before running: DML and PL/SQL on Prod always, UPDATE/DELETE without WHERE everywhere (decision of the user,
    /// WP-17), DDL always (WP-22: it cannot be undone).
    /// </summary>
    public bool NeedsConfirmation(bool prod) =>
        HasDdl || Statements.Any(s => s.Info.AffectsAllRows) || (prod && Statements.Any(s => s.Info.Writes));

    /// <summary>
    /// Where in <paramref name="statement"/> the name an ORA-00904 (invalid identifier) or ORA-00942 (table or view does not
    /// exist) complains about is – to mark it in the editor; null for other errors or a name not found in the text.
    /// </summary>
    /// <returns>Offset and length within the statement.</returns>
    public static (int Start, int Length)? LocateError(string statement, string? errorCode, string message)
    {
        if (errorCode is not ("ORA-00904" or "ORA-00942") || QuotedName.Matches(message) is not { Count: > 0 } names)
        {
            return null;
        }

        // "FERRET"."GIBT_ES_NICHT" – the last quoted part is the name as written (or as Oracle stored it).
        var name = names[^1].Groups[1].Value;
        var at = Regex.Match(statement, $@"(?<![\w$#""]){Regex.Escape(name)}(?![\w$#])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return at.Success ? (at.Index, at.Length) : null;
    }
}
