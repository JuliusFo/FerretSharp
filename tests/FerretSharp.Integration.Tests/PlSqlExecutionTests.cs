using System.Diagnostics;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The PL/SQL path of the SQL editor (WP-94, ADR 0053) against Oracle: a block or CALL in the workspace's transaction behind
/// a savepoint, stored code that may not commit, a commit through dynamic SQL that the transaction ID shows, the output of
/// DBMS_OUTPUT, failures and cancelling – through <c>IDataEditor</c>, as the app runs it.
/// </summary>
public sealed class PlSqlExecutionTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            if (!_created)
            {
                foreach (var sql in new[]
                {
                    "CREATE TABLE PLE_TEST (ID NUMBER PRIMARY KEY, TXT VARCHAR2(30)) SEGMENT CREATION IMMEDIATE",
                    "CREATE TABLE PLE_LOG (ID NUMBER) SEGMENT CREATION IMMEDIATE",
                    "CREATE TABLE PLE_TRIG (ID NUMBER) SEGMENT CREATION IMMEDIATE",
                    "CREATE OR REPLACE PROCEDURE PLE_INSERT (p_id NUMBER, p_txt VARCHAR2) AS BEGIN INSERT INTO PLE_TEST VALUES (p_id, p_txt); END;",
                    "CREATE OR REPLACE PROCEDURE PLE_COMMIT (p_id NUMBER) AS BEGIN INSERT INTO PLE_TEST VALUES (p_id, 'proc'); COMMIT; END;",
                    """
                    CREATE OR REPLACE TRIGGER PLE_TRIG_LOG AFTER INSERT ON PLE_TRIG FOR EACH ROW
                    DECLARE
                      PRAGMA AUTONOMOUS_TRANSACTION;
                    BEGIN
                      INSERT INTO PLE_LOG VALUES (:new.ID);
                      COMMIT;
                    END;
                    """,
                })
                {
                    await RunAsync(sql);
                }

                _created = true;
            }

            await RunAsync("DELETE FROM PLE_TEST");
            await RunAsync("DELETE FROM PLE_LOG");
            await RunAsync("DELETE FROM PLE_TRIG");
        }
        finally
        {
            Gate.Release();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_block_writes_in_the_transaction_shows_its_output_and_is_undone_through_its_savepoint()
    {
        await using var a = await OpenAsync("PL/SQL A");
        var first = await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);
        var block = new QuerySpec("""
            -- two rows, in a labelled block
            <<two>>
            DECLARE
              n NUMBER;
            BEGIN
              INSERT INTO PLE_TEST VALUES (:id, 'block') RETURNING ID INTO n;
              PLE_INSERT(n + 1, 'proc');
              DBMS_OUTPUT.PUT_LINE('created ' || n);
              DBMS_OUTPUT.PUT_LINE(NULL);
              DBMS_OUTPUT.PUT_LINE('Größe €');
            END;
            """, [new QueryParameter("id", 10m)]);

        var run = await a.Editor.ExecutePlSqlAsync(block, Ct);

        Assert.False(run.TransactionEnded);
        Assert.Equal(["created 10", null, "Größe €"], run.Output);
        Assert.False(run.OutputCut);
        Assert.Equal((WriteActionKind.PlSql, "PL/SQL-Block"), (run.Action!.Kind, run.Action.Description));
        Assert.Equal([first.Id, run.Action.Id], a.Editor.Actions.Select(x => x.Id));
        Assert.Equal(3, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM PLE_TEST")); // nothing committed

        Assert.Equal(run.Action.Id, (await a.Editor.UndoNewestAsync(Ct))?.Id);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
        Assert.Equal([first.Id], a.Editor.Actions.Select(x => x.Id));

        // Output is read once and switched off: the next block hands out only its own lines.
        var again = await a.Editor.ExecutePlSqlAsync(new QuerySpec("CALL PLE_INSERT(20, 'call')", []), Ct);
        Assert.Empty(again.Output);
        Assert.Equal("CALL PLE_INSERT", again.Action!.Description);

        await a.Editor.CommitAsync(Ct);
        Assert.Equal(2, await CountAsync("SELECT COUNT(*) FROM PLE_TEST"));
    }

    /// <summary>Stored code may not commit (ORA-00034): the block fails, the transaction and what was written before stay.</summary>
    [Fact]
    public async Task Stored_code_that_commits_fails_and_keeps_the_open_transaction()
    {
        await using var a = await OpenAsync("PL/SQL commit");
        var first = await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);

        var error = await Assert.ThrowsAsync<PlSqlException>(() => a.Editor.ExecutePlSqlAsync(
            new QuerySpec("BEGIN DBMS_OUTPUT.PUT_LINE('before'); PLE_COMMIT(2); END;", []), Ct));

        Assert.Equal("ORA-00034", error.ErrorCode);
        Assert.Equal(["before"], error.Output);
        Assert.False(error.TransactionEnded);
        Assert.Equal([first.Id], a.Editor.Actions.Select(x => x.Id));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM PLE_TEST"));

        // Commits are allowed again afterwards: a trigger with its own transaction fires as before.
        await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TRIG VALUES (5)", []), Ct);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_LOG"));
        await a.Editor.RollbackAsync(Ct);
    }

    /// <summary>A failing block takes back only its own work; its output up to the error comes along.</summary>
    [Fact]
    public async Task A_failing_block_goes_back_to_its_savepoint_with_its_output()
    {
        await using var a = await OpenAsync("PL/SQL error");
        var first = await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);

        var error = await Assert.ThrowsAsync<PlSqlException>(() => a.Editor.ExecutePlSqlAsync(new QuerySpec("""
            BEGIN
              INSERT INTO PLE_TEST VALUES (2, 'block');
              DBMS_OUTPUT.PUT_LINE('row 2');
              RAISE_APPLICATION_ERROR(-20001, 'stop here');
            END;
            """, []), Ct));

        Assert.Equal("ORA-20001", error.ErrorCode);
        Assert.Contains("stop here", error.Message);
        Assert.Equal(["row 2"], error.Output);
        Assert.Contains("RAISE_APPLICATION_ERROR", error.Statement!.Sql);
        Assert.Equal([first.Id], a.Editor.Actions.Select(x => x.Id));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
        await a.Editor.RollbackAsync(Ct);
    }

    /// <summary>
    /// Dynamic SQL passes the text check and ends the transaction all the same: the transaction ID shows it. What was written
    /// before is committed, the undo stack is empty, the rest of the block runs in a new transaction.
    /// </summary>
    [Fact]
    public async Task A_commit_through_dynamic_sql_shows_as_an_ended_transaction()
    {
        await using var a = await OpenAsync("PL/SQL dynamic");
        await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);
        var started = a.Editor.Transaction.StartedAt;

        var run = await a.Editor.ExecutePlSqlAsync(new QuerySpec(
            "BEGIN EXECUTE IMMEDIATE 'COMMIT'; INSERT INTO PLE_TEST VALUES (2, 'after'); END;", []), Ct);

        Assert.True(run.TransactionEnded);
        Assert.Null(run.Action);
        Assert.Empty(a.Editor.Actions);
        Assert.Equal(TransactionMode.ReadWrite, a.Editor.Transaction.Mode);
        Assert.NotEqual(started, a.Editor.Transaction.StartedAt);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST")); // row 1 committed, row 2 open

        await a.Editor.RollbackAsync(Ct);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST"));
    }

    [Fact]
    public async Task A_block_that_ends_with_dynamic_commit_leaves_no_transaction()
    {
        await using var a = await OpenAsync("PL/SQL dynamic end");
        await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);

        var run = await a.Editor.ExecutePlSqlAsync(new QuerySpec("BEGIN EXECUTE IMMEDIATE 'COMMIT'; END;", []), Ct);

        Assert.True(run.TransactionEnded);
        Assert.Equal(TransactionMode.None, a.Editor.Transaction.Mode);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST"));

        // The next write begins a new transaction as usual.
        await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (2, 'sql')", []), Ct);
        Assert.Equal(TransactionMode.ReadWrite, a.Editor.Transaction.Mode);
        await a.Editor.RollbackAsync(Ct);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST"));
    }

    /// <summary>
    /// Review 3.75.0 write path, C3: a block that commits through dynamic SQL and fails afterwards. The error says the
    /// transaction ended, nothing is left to undo – the savepoints went with it (ORA-01086) – and the next write is undone as usual.
    /// </summary>
    [Fact]
    public async Task A_block_that_fails_after_a_dynamic_commit_says_so_and_leaves_nothing_to_undo()
    {
        await using var a = await OpenAsync("PL/SQL dynamic fail");
        await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);

        var error = await Assert.ThrowsAsync<PlSqlException>(() => a.Editor.ExecutePlSqlAsync(new QuerySpec(
            "BEGIN EXECUTE IMMEDIATE 'COMMIT'; RAISE_APPLICATION_ERROR(-20001, 'after the commit'); END;", []), Ct));

        Assert.True(error.TransactionEnded);
        Assert.Empty(a.Editor.Actions);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST")); // row 1 committed by the block
        var next = await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (2, 'sql')", []), Ct);
        Assert.Equal([next], await a.Editor.UndoToAsync(next.Id, next.Id, Ct));
        await a.Editor.RollbackAsync(Ct);
    }

    /// <summary>
    /// A cancel goes back to the savepoint before the block: DBMS_SESSION.SLEEP ignores the break, the block runs to its end
    /// and ODP.NET still reports ORA-01013 – its row would stay otherwise (measured in the WP-94 spike; SQL and plain PL/SQL stop at once, a loop of
    /// short queries also runs to its end).
    /// </summary>
    [Fact]
    public async Task A_cancelled_block_leaves_nothing_behind_even_when_it_ran_to_its_end()
    {
        await using var a = await OpenAsync("PL/SQL cancel");
        var first = await a.Editor.ExecuteAsync(new QuerySpec("INSERT INTO PLE_TEST VALUES (1, 'sql')", []), Ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.Editor.ExecutePlSqlAsync(
            new QuerySpec("BEGIN INSERT INTO PLE_TEST VALUES (2, 'block'); DBMS_SESSION.SLEEP(3); END;", []), cancel.Token));

        // The canary (code review R10 #4): the block ran to its end despite the cancel. Should a driver stop it at once, the
        // row would go with the block and this test would no longer prove the rollback to the savepoint.
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(2.5), $"The block stopped after {watch.Elapsed} – it no longer runs to its end.");
        Assert.Equal([first.Id], a.Editor.Actions.Select(x => x.Id));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
        await a.Editor.RollbackAsync(Ct);
    }

    [Fact]
    public async Task Output_beyond_the_limit_is_cut()
    {
        await using var a = await OpenAsync("PL/SQL output");
        var watch = Stopwatch.StartNew();

        var run = await a.Editor.ExecutePlSqlAsync(new QuerySpec(
            $"BEGIN FOR i IN 1 .. {PlSqlRun.MaxOutputLines + 5} LOOP DBMS_OUTPUT.PUT_LINE('line ' || i); END LOOP; END;", []), Ct);

        Assert.Equal(PlSqlRun.MaxOutputLines, run.Output.Count);
        Assert.Equal($"line {PlSqlRun.MaxOutputLines}", run.Output[^1]);
        Assert.True(run.OutputCut);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        await a.Editor.RollbackAsync(Ct);
    }

    /// <summary>Review WP-94, 3: long lines passed the line limit – up to ~300 MB through a round trip nobody can cancel.</summary>
    [Fact]
    public async Task Output_beyond_the_character_limit_is_cut_at_a_whole_line()
    {
        await using var a = await OpenAsync("PL/SQL output chars");
        const int length = 32_767;
        var fitting = PlSqlRun.MaxOutputChars / (length + 1);

        var run = await a.Editor.ExecutePlSqlAsync(new QuerySpec(
            $"BEGIN FOR i IN 1 .. {fitting + 5} LOOP DBMS_OUTPUT.PUT_LINE(RPAD('x', {length}, 'x')); END LOOP; END;", []), Ct);

        Assert.Equal(fitting, run.Output.Count);
        Assert.All(run.Output, line => Assert.Equal(length, line!.Length));
        Assert.True(run.OutputCut);
        await a.Editor.RollbackAsync(Ct);
    }

    /// <summary>
    /// Review WP-94, second pass A: the amount of <c>DBMS_LOB.WRITEAPPEND</c> on a CLOB counts UTF-16 code units, not the
    /// characters <c>LENGTH</c> counts – a character outside the BMP is two of them.
    /// </summary>
    [Fact]
    public async Task Lines_with_characters_outside_the_bmp_arrive_whole()
    {
        await using var a = await OpenAsync("PL/SQL output surrogates");

        var run = await a.Editor.ExecutePlSqlAsync(new QuerySpec(
            @"BEGIN DBMS_OUTPUT.PUT_LINE(UNISTR('a\D83D\DE00b')); DBMS_OUTPUT.PUT_LINE(UNISTR('\00E4\D83D\DE00\D83D\DE00')); DBMS_OUTPUT.PUT_LINE('end'); END;", []), Ct);

        Assert.Equal(["a😀b", "ä😀😀", "end"], run.Output);
        Assert.False(run.OutputCut);
        await a.Editor.RollbackAsync(Ct);
    }

    [Fact]
    public async Task A_locked_session_refuses_a_block()
    {
        await using var a = await OpenAsync("PL/SQL locked");
        await a.UseReadOnlySnapshotsAsync(Ct);

        await Assert.ThrowsAsync<RefusedException>(() => a.Editor.ExecutePlSqlAsync(new QuerySpec("BEGIN INSERT INTO PLE_TEST VALUES (1, 'x'); END;", []), Ct));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM PLE_TEST", a));
    }

    private async Task<IDatabaseConnection> OpenAsync(string action)
    {
        var (profile, password) = oracle.RequireProfile();
        return await new OracleDatabaseConnector().OpenAsync(profile, password, action, Ct);
    }

    private async Task RunAsync(string sql)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>A count in the workspace's own session (with its open transaction), or in a session of its own (committed only).</summary>
    private async Task<int> CountAsync(string sql, IDatabaseConnection? within = null)
    {
        if (within is not null)
        {
            var page = await within.Data.ReadSqlAsync(new QuerySpec(sql, []), 0, 1, Ct);
            return Convert.ToInt32(page.Rows[0][0], System.Globalization.CultureInfo.InvariantCulture);
        }

        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
