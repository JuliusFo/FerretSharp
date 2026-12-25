using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The free SQL editor (WP-17, ADR 0014) against Oracle: statements as the user writes them – split from a script, binds
/// by name (also twice and in another letter case), literals with semicolons – read through the read path, DML and MERGE
/// only in the workspace's transaction, nothing in a locked session.
/// </summary>
public sealed class SqlEditorExecutionTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            if (_created)
            {
                return;
            }

            await using var connection = new OracleConnection(oracle.RequireConnectionString());
            await connection.OpenAsync(Ct);
            foreach (var sql in new[]
            {
                "CREATE TABLE SX_KUNDE (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50 CHAR) NOT NULL, KUERZEL CHAR(3), ANGELEGT DATE, STATUS VARCHAR2(20))",
                "INSERT INTO SX_KUNDE SELECT LEVEL, 'Kunde ' || LEVEL, 'K' || LEVEL, DATE '2026-10-01' + LEVEL, 'AKTIV' FROM DUAL CONNECT BY LEVEL <= 9",
                "CREATE TABLE SX_NEU (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50 CHAR))",
                "INSERT INTO SX_NEU VALUES (1, 'Erste; neu')",
                "INSERT INTO SX_NEU VALUES (42, 'Zweiundvierzig')",
                "CREATE TABLE SX_LOB (ID NUMBER(10) PRIMARY KEY, TEXT CLOB, NTEXT NCLOB, DATA BLOB, NOTHING CLOB)",
                "INSERT INTO SX_LOB SELECT LEVEL, TO_CLOB(RPAD('a', 4000, 'x')) || RPAD('y', 4000, 'y') || RPAD('z', 4000, 'z'), TO_NCLOB(N'Łódź'), HEXTORAW('0102030405'), NULL FROM DUAL CONNECT BY LEVEL <= 3",
                "COMMIT",
                "CREATE TYPE SX_PUNKT AS OBJECT (X NUMBER)",
            })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync(Ct);
            }

            _created = true;
        }
        finally
        {
            Gate.Release();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<IDatabaseConnection> OpenAsync(string action)
    {
        var (profile, password) = oracle.RequireProfile();
        return await new OracleDatabaseConnector().OpenAsync(profile, password, action, Ct);
    }

    /// <summary>The statement at the cursor, bound as the editor does it.</summary>
    private static QuerySpec Prepare(string script, string at, params SqlVariable[] variables)
    {
        var cursor = script.IndexOf(at, StringComparison.Ordinal);
        var statement = SqlScript.StatementAt(script, cursor, cursor)!;
        var info = SqlScript.Analyze(statement.Text);
        Assert.Null(info.Rejection);
        return SqlBinds.Bind(statement.Text, info.Binds, variables);
    }

    private const string Script = """
        -- Kunden ab einem Tag, mit Kürzel
        SELECT id, name, kuerzel FROM sx_kunde
         WHERE angelegt >= :ab AND (kuerzel = :k OR :K IS NULL) AND name <> 'x;y'
         ORDER BY id;

        select q'[a;b]' as text, :Id * 2 as doppelt from dual where :id > 0
        /
        MERGE INTO sx_kunde k USING sx_neu n ON (k.id = n.id)
         WHEN MATCHED THEN UPDATE SET k.name = n.name
         WHEN NOT MATCHED THEN INSERT (id, name, status) VALUES (n.id, n.name, 'NEU');
        """;

    [Fact]
    public async Task Statements_of_a_script_run_with_their_binds()
    {
        await using var connection = await OpenAsync("SQL read");

        var customers = await connection.Data.ReadSqlAsync(Prepare(Script, "Kunden ab",
            new SqlVariable("ab", SqlVariableType.Date, "08.10.2026"), new SqlVariable("k", SqlVariableType.Null, "")), 0, 100, Ct);
        var dual = await connection.Data.ReadSqlAsync(Prepare(Script, "q'[", new SqlVariable("id", SqlVariableType.Number, "21")), 0, 10, Ct);

        Assert.Equal([7m, 8m, 9m], customers.Rows.Select(r => r[0]));
        Assert.Equal(["a;b", 42m], dual.Rows.Single());
    }

    /// <summary>
    /// Review 3.40.0, A12: the SQL editor fetched every LOB whole – also of the rows it skips to reach a page – and kept a
    /// preview only. Now only the preview comes along, and preview and length are the same as before.
    /// </summary>
    [Fact]
    public async Task Lobs_come_as_preview_and_length_also_on_later_pages()
    {
        await using var connection = await OpenAsync("SQL lob");
        var page = await connection.Data.ReadSqlAsync(new QuerySpec("SELECT id, text, ntext, data, nothing FROM sx_lob ORDER BY id", []), 2, 10, Ct);

        var row = Assert.Single(page.Rows);
        Assert.Equal(3m, row[0]);
        var text = Assert.IsType<LobValue>(row[1]);
        Assert.Equal((QueryBuilder.ClobPreviewLength, 12000L), (text.Preview!.Length, text.Length));
        Assert.StartsWith("axx", text.Preview, StringComparison.Ordinal);
        Assert.Equal(new LobValue("Łódź", 4), row[2]);
        Assert.Equal(new LobValue(null, 5), row[3]);
        Assert.Null(row[4]);
    }

    /// <summary>
    /// Review 3.31.0, A35 expected a LONG to end at 32,767 characters, what the session fetches of one with the row
    /// (<see cref="OracleSession.LongFetchSize"/>). The driver gets the rest with <c>GetValue</c>: nothing is cut, on a page and in an export.
    /// </summary>
    [Fact]
    public async Task A_long_comes_whole()
    {
        string[] texts = [string.Concat(Enumerable.Repeat("aü€b", 10_000)), "kurz", string.Concat(Enumerable.Repeat("0123456789", 12_000)) + "Ende"];
        await using (var setup = new OracleConnection(oracle.RequireConnectionString()))
        {
            await setup.OpenAsync(Ct);
            await using var command = setup.CreateCommand();
            command.CommandText = "CREATE TABLE SX_LONG (ID NUMBER(10) PRIMARY KEY, TEXT LONG)";
            await command.ExecuteNonQueryAsync(Ct);
            command.CommandText = "INSERT INTO SX_LONG VALUES (:id, :text)";
            for (var id = 0; id < texts.Length; id++)
            {
                command.Parameters.Clear();
                command.Parameters.Add("id", OracleDbType.Int32, id, System.Data.ParameterDirection.Input);
                command.Parameters.Add("text", OracleDbType.Long, texts[id], System.Data.ParameterDirection.Input);
                await command.ExecuteNonQueryAsync(Ct);
            }

            command.Parameters.Clear();
            command.CommandText = "CREATE VIEW SX_LONG_VIEW AS SELECT 1 AS n FROM dual WHERE 1 IN (" + string.Concat(Enumerable.Repeat("1 +\n", 10_000)) + "1)";
            await command.ExecuteNonQueryAsync(Ct);
        }

        await using var connection = await OpenAsync("SQL long");
        var query = new QuerySpec("SELECT id, text FROM sx_long ORDER BY id", []);
        var page = await connection.Data.ReadSqlAsync(query, 0, 10, Ct);
        var exported = new List<object?>();
        await connection.Data.ReadSqlAllAsync(query, ["ID", "TEXT"], (block, _, _) =>
        {
            exported.AddRange(block.Select(r => r.Values[1]));
            return Task.FromResult(true);
        }, Ct);
        var view = await connection.Data.ReadSqlAsync(new QuerySpec("SELECT text_length, text FROM user_views WHERE view_name = 'SX_LONG_VIEW'", []), 0, 10, Ct);

        Assert.Equal(ColumnCategory.Long, ColumnCategories.Of(page.Columns[1].Column));
        Assert.Equal(texts.Select(t => t.Length), page.Rows.Select(r => (r[1] as string)?.Length ?? -1));
        Assert.Equal(texts, page.Rows.Select(r => r[1]));
        Assert.Equal(texts, exported);
        Assert.Equal((decimal)view.Rows.Single()[0]!, ((string)view.Rows.Single()[1]!).Length);
        Assert.True(((string)view.Rows.Single()[1]!).Length > OracleSession.LongFetchSize);
    }

    /// <summary>
    /// Deep review 3.83.0 SQL run, A9: a value of an object type or a collection broke the whole query with a driver's exception
    /// (ORA-50071), a VECTOR showed the name of a .NET type. A31: the driver calls a ROWID a VARCHAR2.
    /// </summary>
    [Fact]
    public async Task Values_of_every_type_come_as_text_or_as_a_marker()
    {
        await using var connection = await OpenAsync("SQL types");
        var page = await connection.Data.ReadSqlAsync(new QuerySpec("""
            SELECT sx_punkt(id) AS o, SYS.ODCINUMBERLIST(1, 2) AS c, TO_VECTOR('[1,2.5]') AS v, XMLTYPE('<a/>') AS x, JSON('{"a":1}') AS j,
                   CURSOR(SELECT 1 AS n FROM dual) AS r, ROWID AS z
              FROM sx_kunde WHERE id <= 2 ORDER BY id
            """, []), 0, 10, Ct);

        Assert.Equal(2, page.Rows.Count);
        Assert.All(page.Rows, row =>
        {
            Assert.IsType<NotNullMarker>(row[0]);
            Assert.IsType<NotNullMarker>(row[1]);
            Assert.Equal(["[1,2.5]", "<a/>", "{\"a\":1}"], row.Skip(2).Take(3));
            Assert.IsType<string>(row[5]);
        });
        Assert.Equal("ROWID", page.Columns[6].Column.DataType);
    }

    /// <summary>A34: Oracle reads a name behind a literal and a colon as a column. A35: every digit of a long number.</summary>
    [Fact]
    public async Task A_key_of_a_json_object_is_no_bind_and_a_long_number_binds_exactly()
    {
        await using var connection = await OpenAsync("SQL json");

        var json = Prepare("SELECT JSON_OBJECT('id':id, 'name' :name, 'n' : 1) AS j FROM sx_kunde WHERE id = 2", "SELECT");
        Assert.Empty(json.Parameters);
        Assert.Equal("{\"id\":2,\"name\":\"Kunde 2\",\"n\":1}", Assert.Single((await connection.Data.ReadSqlAsync(json, 0, 10, Ct)).Rows)[0]);

        var number = Prepare("SELECT TO_CHAR(:zahl) AS z FROM dual", "SELECT", new SqlVariable("zahl", SqlVariableType.Number, "1234567890123456789012345678901.5"));
        Assert.Equal("1234567890123456789012345678901.5", ((string)Assert.Single((await connection.Data.ReadSqlAsync(number, 0, 10, Ct)).Rows)[0]!).Replace(',', '.'));
    }

    /// <summary>A34: beside a bind the driver takes the value of a key for another one – the editor refuses just what fails there, with the way to write it.</summary>
    [Theory]
    [InlineData("'id':id", false)]
    [InlineData("'id' : id", false)]
    [InlineData("'id': :p", false)]
    [InlineData("'id': 1", false)]
    [InlineData("'id': 'a'", false)]
    [InlineData("KEY 'id' VALUE id", true)]
    [InlineData("'id' VALUE :p", true)]
    public async Task A_json_key_with_a_colon_beside_a_bind_is_refused_as_the_driver_fails_with_it(string entry, bool runs)
    {
        await using var connection = await OpenAsync("SQL json key");
        var sql = $"SELECT JSON_OBJECT({entry}) AS j FROM sx_kunde WHERE id = :p";

        var driver = await Record.ExceptionAsync(() => connection.Data.ReadSqlAsync(new QuerySpec(sql, [new QueryParameter("p", 2m, OracleTypeHint.Number)]), 0, 10, Ct));
        var editor = Record.Exception(() => SqlBinds.Bind(sql, ["p"], [new SqlVariable("p", SqlVariableType.Number, "2")]));

        TestContext.Current.TestOutputHelper!.WriteLine(driver?.Message ?? "runs");
        Assert.Equal(runs, driver is null);
        Assert.Equal(runs, editor is null);
    }

    [Fact]
    public async Task Char_binds_find_blank_padded_values_text_binds_do_not()
    {
        await using var connection = await OpenAsync("SQL char");
        const string sql = "SELECT id FROM sx_kunde WHERE kuerzel = :k";

        var asChar = await connection.Data.ReadSqlAsync(SqlBinds.Bind(sql, ["k"], [new SqlVariable("k", SqlVariableType.Char, "K3")]), 0, 10, Ct);
        var asText = await connection.Data.ReadSqlAsync(SqlBinds.Bind(sql, ["k"], [new SqlVariable("k", SqlVariableType.Text, "K3")]), 0, 10, Ct);

        Assert.Equal([3m], asChar.Rows.Select(r => r[0]));
        Assert.Empty(asText.Rows);
    }

    [Fact]
    public async Task Merge_runs_in_the_workspace_transaction_until_rolled_back()
    {
        await using var connection = await OpenAsync("SQL merge");
        var count = new QuerySpec("SELECT COUNT(*) FROM sx_kunde WHERE status = 'NEU' OR name = 'Erste; neu'", []);

        var rows = (await connection.Editor.ExecuteAsync(Prepare(Script, "MERGE"), Ct)).Rows;

        Assert.Equal(2, rows); // id 1 updated, id 42 inserted
        Assert.Equal(TransactionMode.ReadWrite, connection.Editor.Transaction.Mode);
        Assert.Equal(2m, (await connection.Data.ReadSqlAsync(count, 0, 1, Ct)).Rows[0][0]);
        await connection.Editor.RollbackAsync(Ct);
        Assert.Equal(0m, (await connection.Data.ReadSqlAsync(count, 0, 1, Ct)).Rows[0][0]);
    }

    [Fact]
    public async Task A_locked_session_reads_in_a_snapshot_and_refuses_merge()
    {
        await using var connection = await OpenAsync("SQL locked");
        await connection.UseReadOnlySnapshotsAsync(Ct);

        var page = await connection.Data.ReadSqlAsync(new QuerySpec("SELECT COUNT(*) FROM sx_kunde", []), 0, 1, Ct);
        var error = await Assert.ThrowsAsync<RefusedException>(() => connection.Editor.ExecuteAsync(Prepare(Script, "MERGE"), Ct));

        Assert.NotNull(page.DataAsOf);
        Assert.Contains("schreibgeschützt", error.Message);
    }

    [Theory]
    [InlineData("TRUNCATE TABLE sx_neu")]
    [InlineData("CREATE OR REPLACE PROCEDURE sx_p AS BEGIN DELETE FROM sx_neu; END;")]
    [InlineData("ALTER TABLE sx_neu MODIFY name DEFAULT :n")]
    [InlineData("BEGIN DELETE FROM sx_neu; COMMIT; END;")] // WP-94: a block runs, one that ends the transaction does not
    [InlineData("BEGIN EXECUTE IMMEDIATE 'TRUNCATE TABLE sx_neu'; ROLLBACK; END;")]
    [InlineData("COMMIT")]
    public async Task What_the_editor_rejects_the_session_refuses_too(string sql)
    {
        await using var connection = await OpenAsync("SQL guard");

        Assert.NotNull(SqlScript.Analyze(sql).Rejection);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Data.ReadSqlAsync(new QuerySpec(sql, []), 0, 1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Editor.ExecuteDdlAsync(sql, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Editor.ExecuteAsync(new QuerySpec(sql, []), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Editor.ExecutePlSqlAsync(new QuerySpec(sql, []), Ct));
        await connection.Editor.RollbackAsync(Ct); // ExecuteAsync began a transaction before the guard refused
    }

    /// <summary>WP-22: DDL from the editor runs outside of any transaction – committed at once, visible to every session.</summary>
    [Fact]
    public async Task Ddl_runs_outside_of_a_transaction_and_is_committed_at_once()
    {
        await using var connection = await OpenAsync("SQL ddl");
        await using var other = await OpenAsync("SQL ddl other");
        var script = SqlScriptPlan.Prepare(SqlScript.Split("""
            CREATE TABLE sx_ddl (id NUMBER(10) PRIMARY KEY, name VARCHAR2(20 CHAR));
            COMMENT ON TABLE sx_ddl IS 'Kunde; neu';
            INSERT INTO sx_ddl VALUES (1, 'eins')
            """), [], writable: true, single: false);
        Assert.Null(script.Problem);

        foreach (var statement in script.Statements)
        {
            if (statement.Info.IsDdl)
            {
                await connection.Editor.ExecuteDdlAsync(statement.Query.Sql, Ct);
                Assert.Equal(TransactionMode.None, connection.Editor.Transaction.Mode);
            }
            else
            {
                await connection.Editor.ExecuteAsync(statement.Query, Ct);
            }
        }

        var comment = await other.Data.ReadSqlAsync(new QuerySpec("SELECT comments FROM user_tab_comments WHERE table_name = 'SX_DDL'", []), 0, 1, Ct);
        var rows = await other.Data.ReadSqlAsync(new QuerySpec("SELECT COUNT(*) FROM sx_ddl", []), 0, 1, Ct);
        Assert.Equal("Kunde; neu", comment.Rows.Single()[0]);
        Assert.Equal(0m, rows.Rows.Single()[0]); // the INSERT after the DDL waits in the transaction for the user's commit
        Assert.Equal(TransactionMode.ReadWrite, connection.Editor.Transaction.Mode);

        await connection.Editor.RollbackAsync(Ct);
        await connection.Editor.ExecuteDdlAsync("DROP TABLE sx_ddl", Ct);
    }

    [Fact]
    public async Task Ddl_is_refused_while_the_workspace_has_written_and_in_a_locked_session()
    {
        await using var connection = await OpenAsync("SQL ddl tx");
        await connection.Editor.ExecuteAsync(new QuerySpec("UPDATE sx_kunde SET status = status WHERE id = 9", []), Ct);

        var open = await Assert.ThrowsAsync<RefusedException>(() => connection.Editor.ExecuteDdlAsync("CREATE TABLE sx_nie (id NUMBER)", Ct));

        Assert.Contains("ohne offene Transaktion", open.Message);
        Assert.Equal(TransactionMode.ReadWrite, connection.Editor.Transaction.Mode); // nothing was committed
        Assert.Single(connection.Editor.Actions);
        await connection.Editor.RollbackAsync(Ct);

        await connection.UseReadOnlySnapshotsAsync(Ct);
        var locked = await Assert.ThrowsAsync<RefusedException>(() => connection.Editor.ExecuteDdlAsync("CREATE TABLE sx_nie (id NUMBER)", Ct));
        Assert.Contains("schreibgeschützt", locked.Message);
    }

    /// <summary>
    /// A table another workspace has written to and not committed: DROP does not wait for its locks (DDL_LOCK_TIMEOUT 0) and
    /// fails at once with ORA-00054 – the message says what to do. ALTER TABLE … ADD would wait for that transaction (Oracle
    /// 23: "enq: TX - row lock contention", found when this test hung) – and neither <c>OracleCommand.Cancel</c>, a command
    /// timeout nor closing the session stops that (tried in WP-22). So the schema path takes the table first with
    /// <c>LOCK TABLE … NOWAIT</c> and does not start the ALTER while another session holds it.
    /// </summary>
    [Fact]
    public async Task Ddl_on_a_table_another_session_has_written_to_is_not_started()
    {
        await using var writer = await OpenAsync("SQL busy writer");
        await using var ddl = await OpenAsync("SQL busy ddl");
        await ddl.Editor.ExecuteDdlAsync("CREATE TABLE sx_busy (id NUMBER(10))", Ct);
        await ddl.Editor.ExecuteDdlAsync("CREATE INDEX sx_busy_id ON sx_busy (id)", Ct);
        await writer.Editor.ExecuteAsync(new QuerySpec("INSERT INTO sx_busy VALUES (1)", []), Ct);
        var columns = new QuerySpec("SELECT COUNT(*) FROM user_tab_columns WHERE table_name = 'SX_BUSY'", []);

        var error = await Assert.ThrowsAsync<DatabaseException>(() => ddl.Editor.ExecuteDdlAsync("DROP TABLE sx_busy", Ct));
        Assert.Equal("ORA-00054", error.ErrorCode);
        Assert.Contains("anderer Workspace", error.Message);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var busy = await Assert.ThrowsAsync<TableBusyException>(() => ddl.Editor.ExecuteDdlAsync("ALTER TABLE sx_busy ADD (name VARCHAR2(10))", Ct));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}.");
        Assert.StartsWith("Nicht gestartet: Eine andere Session hat in SX_BUSY geschrieben", busy.Message);

        // Review 3.70.0, A17: ONLINE waits for that transaction too (164 s, past a cancel) – the table is taken first.
        foreach (var online in new[] { "CREATE INDEX sx_busy_id2 ON sx_busy (id, 1) ONLINE", "ALTER INDEX sx_busy_id REBUILD ONLINE" })
        {
            stopwatch.Restart();
            await Assert.ThrowsAsync<TableBusyException>(() => ddl.Editor.ExecuteDdlAsync(online, Ct));
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"{online} took {stopwatch.Elapsed}.");
        }

        var rebuild = await Assert.ThrowsAsync<DatabaseException>(() => ddl.Editor.ExecuteDdlAsync("ALTER INDEX sx_busy_id REBUILD", Ct));
        Assert.Equal("ORA-00054", rebuild.ErrorCode); // without ONLINE it does not wait
        Assert.Equal(TransactionMode.None, ddl.Editor.Transaction.Mode);
        Assert.Equal(1m, (await ddl.Data.ReadSqlAsync(columns, 0, 1, Ct)).Rows.Single()[0]);
        await ddl.Editor.ExecuteDdlAsync("COMMENT ON TABLE sx_busy IS 'kein Konflikt'", Ct); // COMMENT does not take the table

        await writer.Editor.RollbackAsync(Ct);
        await ddl.Editor.ExecuteDdlAsync("ALTER TABLE sx_busy ADD (name VARCHAR2(10))", Ct);
        Assert.Equal(2m, (await ddl.Data.ReadSqlAsync(columns, 0, 1, Ct)).Rows.Single()[0]);
        Assert.Equal(TransactionMode.None, ddl.Editor.Transaction.Mode); // the lock went with the DDL's commit
        await writer.Editor.ExecuteAsync(new QuerySpec("INSERT INTO sx_busy VALUES (2, 'zwei')", []), Ct); // not held any more
        await writer.Editor.RollbackAsync(Ct);
        await ddl.Editor.ExecuteDdlAsync("DROP TABLE sx_busy", Ct);
    }

    [Theory]
    [InlineData("ALTER TABLE sx_gibt_es_nicht ADD (x NUMBER)", "ORA-00942")] // the lock fails, the DDL reports for itself
    [InlineData("ALTER TABLE sx_kunde ADD (id NUMBER)", "ORA-01430")] // column exists: Oracle's own error, nothing held
    public async Task An_alter_table_oracle_refuses_reports_its_own_error(string sql, string code)
    {
        await using var connection = await OpenAsync("SQL alter error");

        var error = await Assert.ThrowsAsync<DatabaseException>(() => connection.Editor.ExecuteDdlAsync(sql, Ct));

        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(TransactionMode.None, connection.Editor.Transaction.Mode);
        await connection.Editor.ExecuteAsync(new QuerySpec("UPDATE sx_kunde SET status = status WHERE id = 2", []), Ct); // the table is free
        await connection.Editor.RollbackAsync(Ct);
    }
}
