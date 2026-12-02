using System.Data;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// How Oracle and ODP.NET (managed) behave when PL/SQL runs inside the open transaction of a workspace (WP-94) – the facts
/// a PL/SQL path would rely on: <c>ALTER SESSION DISABLE COMMIT IN PROCEDURE</c>, what slips through it, how a commit inside
/// a block shows, statement-level rollback, cancelling, <c>DBMS_OUTPUT</c>. Plain driver calls, no FerretSharp code.
/// </summary>
public sealed class PlSqlBehaviorTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string DisableCommit = "ALTER SESSION DISABLE COMMIT IN PROCEDURE";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            await using var connection = await OpenAsync();
            if (!_created)
            {
                foreach (var sql in Schema)
                {
                    await ExecuteAsync(connection, null, sql);
                }

                _created = true;
            }

            // Tests of this class run one after the other; each starts from an empty, committed table.
            await ExecuteAsync(connection, null, "DELETE FROM PLX_TEST");
        }
        finally
        {
            Gate.Release();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static readonly string[] Schema =
    [
        // Deferred segment creation would make the first insert under a snapshot fail (see TransactionBehaviorTests).
        "CREATE TABLE PLX_TEST (ID NUMBER PRIMARY KEY, TXT VARCHAR2(40)) SEGMENT CREATION IMMEDIATE",
        "CREATE OR REPLACE PROCEDURE PLX_COMMIT(p_id NUMBER) IS BEGIN INSERT INTO PLX_TEST VALUES (p_id, 'commit'); COMMIT; END;",
        "CREATE OR REPLACE PROCEDURE PLX_ROLLBACK(p_id NUMBER) IS BEGIN INSERT INTO PLX_TEST VALUES (p_id, 'rollback'); ROLLBACK; END;",
        """
        CREATE OR REPLACE PROCEDURE PLX_OWN_SAVEPOINT(p_id NUMBER) IS
        BEGIN
          SAVEPOINT plx_inner;
          INSERT INTO PLX_TEST VALUES (p_id, 'own savepoint');
          ROLLBACK TO SAVEPOINT plx_inner;
        END;
        """,
        "CREATE OR REPLACE PROCEDURE PLX_ROLLBACK_TO_OUTER IS BEGIN ROLLBACK TO SAVEPOINT plx_outer; END;",
        // Invoker rights: the test user has CREATE TABLE through a role, which a definer-rights unit does not see.
        "CREATE OR REPLACE PROCEDURE PLX_DDL(p_table VARCHAR2) AUTHID CURRENT_USER IS BEGIN EXECUTE IMMEDIATE 'CREATE TABLE ' || p_table || ' (ID NUMBER)'; END;",
        """
        CREATE OR REPLACE PROCEDURE PLX_AUTONOMOUS(p_id NUMBER) IS
          PRAGMA AUTONOMOUS_TRANSACTION;
        BEGIN
          INSERT INTO PLX_TEST VALUES (p_id, 'autonomous');
          COMMIT;
        END;
        """,
        "CREATE OR REPLACE PROCEDURE PLX_INSERT_FAIL(p_id NUMBER) IS BEGIN INSERT INTO PLX_TEST VALUES (p_id, 'fail'); RAISE_APPLICATION_ERROR(-20001, 'plx failed'); END;",
    ];

    private async Task<OracleConnection> OpenAsync()
    {
        var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task<int> ExecuteAsync(OracleConnection connection, OracleTransaction? transaction, string sql, CancellationToken? cancellationToken = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        return await command.ExecuteNonQueryAsync(cancellationToken ?? Ct);
    }

    /// <summary>Whether the row is there for this connection: its own transaction, or committed when asked from another one.</summary>
    private static async Task<bool> ExistsAsync(OracleConnection connection, int id)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM PLX_TEST WHERE ID = :id";
        command.Parameters.Add(new OracleParameter("id", id));
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct)) == 1;
    }

    private static async Task<bool> TableExistsAsync(OracleConnection connection, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_tables WHERE table_name = :n";
        command.Parameters.Add(new OracleParameter("n", name));
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct)) == 1;
    }

    private static Task DropIfExistsAsync(OracleConnection connection, string table) =>
        ExecuteAsync(connection, null, $"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {table} PURGE'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");

    /// <summary>A workspace session: open writing transaction with one uncommitted row, commits in PL/SQL disabled or not.</summary>
    private async Task<(OracleConnection Connection, OracleTransaction Transaction)> WorkspaceAsync(int pendingRow, bool disableCommit)
    {
        var connection = await OpenAsync();
        var transaction = connection.BeginTransaction();
        await ExecuteAsync(connection, transaction, $"INSERT INTO PLX_TEST VALUES ({pendingRow}, 'pending')");
        if (disableCommit)
        {
            await ExecuteAsync(connection, transaction, DisableCommit);
        }

        return (connection, transaction);
    }

    private static async Task<string?> TransactionIdAsync(OracleConnection connection, OracleTransaction transaction, bool create)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"BEGIN :id := DBMS_TRANSACTION.LOCAL_TRANSACTION_ID({(create ? "TRUE" : "FALSE")}); END;";
        var id = new OracleParameter("id", OracleDbType.Varchar2, 200) { Direction = ParameterDirection.Output };
        command.Parameters.Add(id);
        await command.ExecuteNonQueryAsync(Ct);
        return id.Value is OracleString { IsNull: false } text ? text.Value : null;
    }

    [Fact]
    public async Task Disabling_commit_in_procedure_neither_commits_nor_ends_the_open_transaction()
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        await using var check = await OpenAsync();

        Assert.False(await ExistsAsync(check, 1));
        await transaction.RollbackAsync(Ct);
        Assert.False(await ExistsAsync(connection, 1));
    }

    /// <summary>ORA-00034: cannot COMMIT or ROLLBACK in current PL/SQL session – the block's own work goes back, the open transaction stays.</summary>
    [Theory]
    [InlineData("BEGIN PLX_COMMIT(2); END;")]
    [InlineData("CALL PLX_COMMIT(2)")]
    [InlineData("BEGIN PLX_ROLLBACK(2); END;")]
    [InlineData("BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); COMMIT; END;")]
    [InlineData("BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); ROLLBACK; END;")]
    [InlineData("BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); EXECUTE IMMEDIATE 'COMMIT'; END;")]
    public async Task With_commit_disabled_a_commit_or_rollback_in_pl_sql_fails_and_keeps_the_open_transaction(string block)
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        await using var check = await OpenAsync();

        var error = await Assert.ThrowsAsync<OracleException>(() => ExecuteAsync(connection, transaction, block));

        Assert.Equal(34, error.Number);
        Assert.True(await ExistsAsync(connection, 1));
        Assert.False(await ExistsAsync(connection, 2));
        Assert.False(await ExistsAsync(check, 1));
        await transaction.RollbackAsync(Ct);
    }

    /// <summary>Disabling from inside the block (one round trip) already applies to the rest of that block.</summary>
    [Fact]
    public async Task Disabling_commit_inside_the_block_applies_to_that_block()
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: false);
        await using var _ = connection;
        await using var check = await OpenAsync();

        var error = await Assert.ThrowsAsync<OracleException>(() =>
            ExecuteAsync(connection, transaction, $"BEGIN EXECUTE IMMEDIATE '{DisableCommit}'; PLX_COMMIT(2); END;"));

        Assert.Equal(34, error.Number);
        Assert.False(await ExistsAsync(check, 1));
        Assert.True(await ExistsAsync(connection, 1));
        await transaction.RollbackAsync(Ct);
    }

    [Theory]
    [InlineData("BEGIN PLX_DDL('PLX_DDL_PROC'); END;", "PLX_DDL_PROC")]
    [InlineData("BEGIN EXECUTE IMMEDIATE 'CREATE TABLE PLX_DDL_BLOCK (ID NUMBER)'; END;", "PLX_DDL_BLOCK")]
    public async Task With_commit_disabled_ddl_in_pl_sql_fails_and_commits_nothing(string block, string table)
    {
        await using var check = await OpenAsync();
        await DropIfExistsAsync(check, table);
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        try
        {
            var error = await Assert.ThrowsAsync<OracleException>(() => ExecuteAsync(connection, transaction, block));

            Assert.Equal(34, error.Number);
            Assert.False(await TableExistsAsync(check, table));
            Assert.False(await ExistsAsync(check, 1));
            Assert.True(await ExistsAsync(connection, 1));
            await transaction.RollbackAsync(Ct);
        }
        finally
        {
            await DropIfExistsAsync(check, table);
        }
    }

    /// <summary>The known gap: an autonomous transaction commits its own work despite the setting; the open transaction stays uncommitted.</summary>
    [Fact]
    public async Task With_commit_disabled_an_autonomous_transaction_still_commits_its_own_work()
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        await using var check = await OpenAsync();

        await ExecuteAsync(connection, transaction, "BEGIN PLX_AUTONOMOUS(2); END;");
        await transaction.RollbackAsync(Ct);

        Assert.True(await ExistsAsync(check, 2));
        Assert.False(await ExistsAsync(check, 1));
    }

    /// <summary>
    /// Savepoints inside PL/SQL: the procedure's own one works; rolling back to one of the caller's (the undo stack's)
    /// decides whether a block can undo pending work of the workspace behind its back.
    /// </summary>
    [Theory]
    [InlineData("BEGIN PLX_OWN_SAVEPOINT(3); END;", true)]
    [InlineData("BEGIN PLX_ROLLBACK_TO_OUTER; END;", false)]
    public async Task With_commit_disabled_rolling_back_to_a_savepoint_in_pl_sql(string block, bool rowAfterOuterSavepointStays)
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        await ExecuteAsync(connection, transaction, "SAVEPOINT plx_outer");
        await ExecuteAsync(connection, transaction, "INSERT INTO PLX_TEST VALUES (2, 'after savepoint')");

        await ExecuteAsync(connection, transaction, block);

        Assert.True(await ExistsAsync(connection, 1));
        Assert.Equal(rowAfterOuterSavepointStays, await ExistsAsync(connection, 2));
        Assert.False(await ExistsAsync(connection, 3));
        await transaction.RollbackAsync(Ct);
    }

    /// <summary>Statement-level atomicity: an unhandled error takes back everything the call did, nothing before it.</summary>
    [Theory]
    [InlineData("BEGIN PLX_INSERT_FAIL(2); END;", 20001)]
    [InlineData("BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); RAISE_APPLICATION_ERROR(-20002, 'block failed'); END;", 20002)]
    [InlineData("BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); INSERT INTO PLX_TEST VALUES (1, 'duplicate'); END;", 1)]
    public async Task An_error_in_a_block_takes_back_only_the_block_s_own_work(string block, int expectedError)
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;

        var error = await Assert.ThrowsAsync<OracleException>(() => ExecuteAsync(connection, transaction, block));

        Assert.Equal(expectedError, error.Number);
        Assert.True(await ExistsAsync(connection, 1));
        Assert.False(await ExistsAsync(connection, 2));
        await transaction.RollbackAsync(Ct);
    }

    /// <summary>The setting only stops PL/SQL: the driver's commit and top-level DDL (the schema path) work as before.</summary>
    [Fact]
    public async Task With_commit_disabled_the_driver_commit_and_top_level_ddl_still_work()
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        await using var check = await OpenAsync();
        await DropIfExistsAsync(check, "PLX_TOP");
        try
        {
            await ExecuteAsync(connection, transaction, "BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); END;");
            await transaction.CommitAsync(Ct);
            Assert.True(await ExistsAsync(check, 1));
            Assert.True(await ExistsAsync(check, 2));

            await ExecuteAsync(connection, null, "CREATE TABLE PLX_TOP (ID NUMBER)");
            Assert.True(await TableExistsAsync(check, "PLX_TOP"));
        }
        finally
        {
            await DropIfExistsAsync(check, "PLX_TOP");
        }
    }

    /// <summary>
    /// Detecting what slipped through (commits not stopped, e.g. without the setting): the transaction ID forced before the
    /// block differs afterwards, and the savepoint before the block is gone (ORA-01086) – the undo stack cannot go back.
    /// </summary>
    [Theory]
    [InlineData("BEGIN PLX_COMMIT(2); END;", null)]
    [InlineData("BEGIN PLX_COMMIT(2); INSERT INTO PLX_TEST VALUES (3, 'after commit'); END;", null)]
    [InlineData("BEGIN PLX_DDL('PLX_DDL_ID'); END;", "PLX_DDL_ID")]
    public async Task A_commit_inside_a_block_shows_in_the_transaction_id_and_ends_the_savepoint(string block, string? table)
    {
        await using var check = await OpenAsync();
        if (table is not null)
        {
            await DropIfExistsAsync(check, table);
        }

        await using var connection = await OpenAsync();
        await using var transaction = connection.BeginTransaction();
        try
        {
            Assert.Null(await TransactionIdAsync(connection, transaction, create: false));
            await ExecuteAsync(connection, transaction, "SAVEPOINT plx_before");
            var before = await TransactionIdAsync(connection, transaction, create: true);
            Assert.NotNull(before);
            Assert.Equal(before, await TransactionIdAsync(connection, transaction, create: false));

            await ExecuteAsync(connection, transaction, block);

            Assert.NotEqual(before, await TransactionIdAsync(connection, transaction, create: false));
            var error = await Assert.ThrowsAsync<OracleException>(() => ExecuteAsync(connection, transaction, "ROLLBACK TO SAVEPOINT plx_before"));
            Assert.Equal(1086, error.Number); // savepoint never established in this session or is invalid
            await transaction.RollbackAsync(Ct);
        }
        finally
        {
            await ExecuteAsync(check, null, "DELETE FROM PLX_TEST WHERE ID IN (2, 3)");
            if (table is not null)
            {
                await DropIfExistsAsync(check, table);
            }
        }
    }

    /// <summary>Cancelling a running block: the call goes back like an error (ORA-01013), the open transaction stays, the session works.</summary>
    [Fact]
    public async Task A_cancelled_block_takes_back_its_own_work_and_keeps_the_open_transaction()
    {
        var (connection, transaction) = await WorkspaceAsync(pendingRow: 1, disableCommit: true);
        await using var _ = connection;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(1));

        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            ExecuteAsync(connection, transaction, "BEGIN INSERT INTO PLX_TEST VALUES (2, 'block'); DBMS_SESSION.SLEEP(30); END;", cancel.Token));

        Assert.True(error is OperationCanceledException or OracleException { Number: 1013 }, error.ToString());
        Assert.True(await ExistsAsync(connection, 1));
        Assert.False(await ExistsAsync(connection, 2));
        await transaction.RollbackAsync(Ct);
    }

    private static async Task<IReadOnlyList<string?>> GetLinesAsync(OracleConnection connection, int max = 100)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "BEGIN DBMS_OUTPUT.GET_LINES(:lines, :count); END;";
        var lines = new OracleParameter("lines", OracleDbType.Varchar2, ParameterDirection.Output)
        {
            CollectionType = OracleCollectionType.PLSQLAssociativeArray,
            Size = max,
            ArrayBindSize = Enumerable.Repeat(32767, max).ToArray(),
        };
        var count = new OracleParameter("count", OracleDbType.Int32, ParameterDirection.InputOutput) { Value = max };
        command.Parameters.Add(lines);
        command.Parameters.Add(count);
        await command.ExecuteNonQueryAsync(Ct);

        var n = ((OracleDecimal)count.Value).ToInt32();
        return ((OracleString[])lines.Value).Take(n).Select(s => s.IsNull ? null : s.Value).ToList();
    }

    /// <summary>DBMS_OUTPUT: enabled per session, read after the call; a line still open (PUT without NEW_LINE) is not handed out.</summary>
    [Fact]
    public async Task Dbms_output_hands_out_the_finished_lines_once()
    {
        await using var connection = await OpenAsync();
        await ExecuteAsync(connection, null, "BEGIN DBMS_OUTPUT.ENABLE(NULL); END;");

        await ExecuteAsync(connection, null, """
            BEGIN
              DBMS_OUTPUT.PUT_LINE('eins');
              DBMS_OUTPUT.PUT_LINE('Größe ä €');
              DBMS_OUTPUT.PUT_LINE(NULL);
              DBMS_OUTPUT.PUT('a');
              DBMS_OUTPUT.PUT('b');
              DBMS_OUTPUT.NEW_LINE;
              DBMS_OUTPUT.PUT('halb');
            END;
            """);

        Assert.Equal(["eins", "Größe ä €", null, "ab"], await GetLinesAsync(connection));
        Assert.Empty(await GetLinesAsync(connection));
    }

    /// <summary>Output written before an error stays in the buffer – the debug lines that lead up to the failure.</summary>
    [Fact]
    public async Task Dbms_output_keeps_the_lines_written_before_an_error()
    {
        await using var connection = await OpenAsync();
        await ExecuteAsync(connection, null, "BEGIN DBMS_OUTPUT.ENABLE(NULL); END;");

        await Assert.ThrowsAsync<OracleException>(() => ExecuteAsync(connection, null,
            "BEGIN DBMS_OUTPUT.PUT_LINE('vor dem Fehler'); RAISE_APPLICATION_ERROR(-20003, 'x'); END;"));

        Assert.Equal(["vor dem Fehler"], await GetLinesAsync(connection));
    }
}
