using System.Data;
using System.Runtime.ExceptionServices;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace FerretSharp.Core.Oracle;

/// <summary>What a PL/SQL block did (WP-94): its <c>DBMS_OUTPUT</c> and whether it ended the transaction.</summary>
/// <param name="Output">The lines of <c>DBMS_OUTPUT</c>; a null line is an empty <c>PUT_LINE</c>.</param>
/// <param name="OutputCut">More than <see cref="PlSqlRun.MaxOutputLines"/> lines or <see cref="PlSqlRun.MaxOutputChars"/> characters: the rest was dropped.</param>
/// <param name="TransactionEnded">
/// The block ended the transaction it ran in (dynamic SQL past the text check): its transaction ID changed or is gone.
/// </param>
internal sealed record PlSqlResult(IReadOnlyList<string?> Output, bool OutputCut, bool TransactionEnded);

/// <summary>
/// The PL/SQL path (WP-94, ADR 0053), next to the write and the schema path and just as narrow: a single block or CALL
/// (<see cref="IsPlSqlStatement"/>) only inside the open writing transaction, never in a locked session.
/// </summary>
public sealed partial class OracleSession
{

    /// <summary>
    /// Before the block, one round trip: stored code may not commit or roll back (ORA-00034 – also autonomous transactions
    /// and triggers), <c>DBMS_OUTPUT</c> collects, and the transaction gets its ID now, so that the one afterwards tells
    /// whether the block ended it (measured: <c>PlSqlBehaviorTests</c>).
    /// </summary>
    private const string BeforeBlockSql = """
        BEGIN
          EXECUTE IMMEDIATE 'ALTER SESSION DISABLE COMMIT IN PROCEDURE';
          DBMS_OUTPUT.ENABLE(NULL);
          :txid := DBMS_TRANSACTION.LOCAL_TRANSACTION_ID(TRUE);
        END;
        """;

    /// <summary>
    /// After the block, also after a failure or a cancel, one round trip: commits allowed again (grid writes may fire triggers
    /// with their own transaction), the transaction ID now (null: none open), the output up to <c>:max_lines</c> lines and
    /// <c>:max_chars</c> characters as one text, appended in place – then <c>DBMS_OUTPUT</c> off, which drops what was not read.
    /// </summary>
    private const string AfterBlockSql = """
        DECLARE
          line VARCHAR2(32767);
          status INTEGER;
          lines PLS_INTEGER := 0;
          chars PLS_INTEGER := 0;
          len PLS_INTEGER;
          text CLOB;
        BEGIN
          EXECUTE IMMEDIATE 'ALTER SESSION ENABLE COMMIT IN PROCEDURE';
          :txid := DBMS_TRANSACTION.LOCAL_TRANSACTION_ID;
          :cut := 0;
          LOOP
            DBMS_OUTPUT.GET_LINE(line, status);
            EXIT WHEN status <> 0;
            len := NVL(LENGTH2(line), 0); -- UTF-16 code units: what WRITEAPPEND counts on a CLOB, and what .NET counts
            IF lines = :max_lines OR chars + len + 1 > :max_chars THEN
              :cut := 1;
              EXIT;
            END IF;
            IF text IS NULL THEN
              DBMS_LOB.CREATETEMPORARY(text, TRUE);
            END IF;
            IF len > 0 THEN
              DBMS_LOB.WRITEAPPEND(text, len, line);
            END IF;
            DBMS_LOB.WRITEAPPEND(text, 1, CHR(10));
            lines := lines + 1;
            chars := chars + len + 1;
          END LOOP;
          DBMS_OUTPUT.DISABLE;
          :lines := lines;
          :output := text;
        END;
        """;

    /// <summary>A single PL/SQL block or CALL the PL/SQL path takes (WP-94).</summary>
    internal static bool IsPlSqlStatement(string sql) => StatementGuard.IsPlSql(sql);

    /// <summary>
    /// The PL/SQL path (WP-94, ADR 0053): a single block or CALL (<see cref="IsPlSqlStatement"/>: no COMMIT, ROLLBACK,
    /// SAVEPOINT, ALTER SESSION or DDL in its text) inside the open writing transaction – never autocommit, never in a locked
    /// session. Around it stored code may not commit (<c>DISABLE COMMIT IN PROCEDURE</c>), and the transaction ID before and
    /// after tells whether dynamic SQL ended the transaction all the same; then a new one counts (or none, if Oracle has none
    /// open). The caller sets the savepoint before it and goes back there on any failure or cancel.
    /// </summary>
    /// <exception cref="PlSqlException">
    /// The block failed, with its output up to the error; or it was stopped after it had ended the transaction – then the
    /// savepoint before it is gone too (<see cref="PlSqlException.TransactionEnded"/>).
    /// </exception>
    internal async Task<PlSqlResult> ExecutePlSqlAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken)
    {
        if (!IsPlSqlStatement(sql))
        {
            throw new InvalidOperationException("The PL/SQL path only takes a single block or CALL that does not end the transaction.");
        }

        return await ExclusiveAsync(async () =>
        {
            _ = WritingTransaction();
            string? before;
            try
            {
                before = await BeforeBlockCoreAsync(cancellationToken);
            }
            catch
            {
                await AfterBlockQuietlyAsync();
                throw;
            }

            ExceptionDispatchInfo? failure = null;
            try
            {
                await RunAsync(sql, parameters, (command, ct) => command.ExecuteNonQueryAsync(ct), cancellationToken);
            }
            catch (Exception ex) when (ex is OracleStatementException or OperationCanceledException)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }

            AfterBlock after;
            try
            {
                after = await AfterBlockCoreAsync();
            }
            catch when (failure is not null)
            {
                // The session is in doubt (the connection is usually gone): the block's own failure says more.
                failure.Throw();
                throw;
            }

            var ended = after.TransactionId != before;
            if (ended)
            {
                await TransactionEndedCoreAsync(after.TransactionId);
            }

            if (failure?.SourceException is OracleStatementException statement && OracleErrors.Translate(statement) is { } error)
            {
                throw new PlSqlException(error, after.Output, after.Cut, ended);
            }

            if (ended && failure?.SourceException is OperationCanceledException)
            {
                // Review 3.75.0, B7: the caller learns it from the exception, not from the transaction's start time.
                throw new PlSqlException(new DatabaseException(OracleText.PlSqlCancelledAfterTransactionEnded), after.Output, after.Cut, transactionEnded: true);
            }

            failure?.Throw();
            return new PlSqlResult(after.Output, after.Cut, ended);
        }, cancellationToken);
    }

    private sealed record AfterBlock(string? TransactionId, IReadOnlyList<string?> Output, bool Cut);

    /// <returns>The transaction's ID.</returns>
    private Task<string?> BeforeBlockCoreAsync(CancellationToken cancellationToken) =>
        RunAsync(BeforeBlockSql, [], async (command, ct) =>
        {
            var id = command.Parameters.Add(new OracleParameter("txid", OracleDbType.Varchar2, 200) { Direction = ParameterDirection.Output });
            await command.ExecuteNonQueryAsync(ct);
            return TextOf(id);
        }, cancellationToken);

    /// <summary>Not cancelled: commits must be allowed again whatever happened to the block.</summary>
    private Task<AfterBlock> AfterBlockCoreAsync() =>
        RunAsync(AfterBlockSql, [], async (command, ct) =>
        {
            var id = command.Parameters.Add(new OracleParameter("txid", OracleDbType.Varchar2, 200) { Direction = ParameterDirection.Output });
            var cut = command.Parameters.Add(new OracleParameter("cut", OracleDbType.Int32) { Direction = ParameterDirection.Output });
            command.Parameters.Add(new OracleParameter("max_lines", OracleDbType.Int32) { Value = PlSqlRun.MaxOutputLines });
            command.Parameters.Add(new OracleParameter("max_chars", OracleDbType.Int32) { Value = PlSqlRun.MaxOutputChars });
            var lines = command.Parameters.Add(new OracleParameter("lines", OracleDbType.Int32) { Direction = ParameterDirection.Output });
            var output = command.Parameters.Add(new OracleParameter("output", OracleDbType.Clob) { Direction = ParameterDirection.Output });
            await command.ExecuteNonQueryAsync(ct);
            return new AfterBlock(TextOf(id), LinesOf(output.Value, IntOf(lines)), IntOf(cut) == 1);
        }, CancellationToken.None);

    /// <summary>After a failure before the block ran: commits allowed again, if the session still answers.</summary>
    private async Task AfterBlockQuietlyAsync()
    {
        try
        {
            await AfterBlockCoreAsync();
        }
        catch (Exception ex) when (ex is OracleStatementException or OracleException or InvalidOperationException)
        {
            // The connection is gone: so is the session setting.
        }
    }

    /// <summary>
    /// The block ended the transaction (WP-94): with another one open now, that one is the workspace's transaction from now on
    /// (a new start – the writes before it ended with the old one); with none open, the ODP.NET transaction ends too (its
    /// rollback finds nothing). Caller holds the gate.
    /// </summary>
    private async Task TransactionEndedCoreAsync(string? transactionId)
    {
        if (transactionId is null)
        {
            await EndTransactionCoreAsync(rollback: true);
        }
        else if (_open is { } open)
        {
            _open = open with { Info = new TransactionInfo(TransactionMode.ReadWrite, DateTimeOffset.Now) };
        }
    }

    private static string? TextOf(OracleParameter parameter) =>
        parameter.Value is OracleString { IsNull: false } text ? text.Value : null;

    private static int IntOf(OracleParameter parameter) =>
        parameter.Value is OracleDecimal { IsNull: false } number ? number.ToInt32() : 0;

    /// <summary>The CLOB of lines, each ended with a line feed, back into lines (an empty one stands for a null line).</summary>
    private static IReadOnlyList<string?> LinesOf(object? value, int count)
    {
        using var clob = value as OracleClob;
        if (count == 0 || clob is null || clob.IsNull)
        {
            return [];
        }

        var lines = clob.Value.Split('\n');
        return [.. lines.Take(lines.Length - 1).Select(l => l.Length == 0 ? null : l)];
    }
}
