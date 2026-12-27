using System.Globalization;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.ServerLoad;
using FerretSharp.Testing;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The server load (WP-75, ADR 0045) against a real database: every statement of the reader runs, a statement another
/// session runs shows up with its figures and text, a waiting session is listed with what it waits for, and without rights
/// the reader says what is missing.
/// </summary>
public sealed class ServerLoadTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string NoRightsUser = "FS_LOAD_NORIGHTS";
    private const string NoRightsPassword = "Load2026x";

    /// <summary>A user named like an externally identified one (OPS$ prefix), with a password so the test can log in.</summary>
    private const string ExternalNamedUser = "OPS$FS_LOAD_EXT";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Owner => oracle.RequireProfile().Profile.EffectiveSchema;

    public async ValueTask InitializeAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            if (_created)
            {
                return;
            }

            await oracle.GrantCatalogRoleAsync();
            await ExecuteAsync(System(),
                $"CREATE USER {NoRightsUser} IDENTIFIED BY {NoRightsPassword}",
                $"GRANT CREATE SESSION TO {NoRightsUser}",
                $"CREATE USER {ExternalNamedUser} IDENTIFIED BY {NoRightsPassword}",
                $"GRANT CREATE SESSION TO {ExternalNamedUser}");
            _created = true;
        }
        finally
        {
            Gate.Release();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// The tracker's count of a statement next to what V$SQLSTATS and V$SQL hold for it right now (executions, last active,
    /// plan, container) – only for the failure message.
    /// </summary>
    private async Task<string> CursorStateAsync(string sqlId, ServerLoadTracker tracker, string label)
    {
        var counted = tracker.Top(null, TopStatementSort.Executions, StatementFilter.None, 10_000).SingleOrDefault(r => r.SqlId == sqlId)?.Figures.Executions;
        await using var connection = new OracleConnection(System());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = """
            SELECT TO_CHAR(SYSTIMESTAMP, 'HH24:MI:SS.FF3'),
                   (SELECT LISTAGG(executions || '@' || TO_CHAR(last_active_time, 'HH24:MI:SS') || ' p' || plan_hash_value || ' c' || con_id, '; ')
                      FROM v$sqlstats WHERE sql_id = :sql_id),
                   (SELECT LISTAGG(child_number || ':' || executions || '@' || TO_CHAR(last_active_time, 'HH24:MI:SS') || ' c' || con_id, '; ')
                      FROM v$sql WHERE sql_id = :sql_id)
              FROM dual
            """;
        command.Parameters.Add(new OracleParameter("sql_id", sqlId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        return $"  {label}: counted {counted?.ToString() ?? "-"} | now {reader.GetString(0)} | V$SQLSTATS {(reader.IsDBNull(1) ? "-" : reader.GetString(1))}"
            + $" | V$SQL {(reader.IsDBNull(2) ? "-" : reader.GetString(2))}";
    }

    /// <summary>The executions of a statement as the server counts them right now (V$SQLSTATS).</summary>
    private async Task<long> ServerExecutionsAsync(string sqlId)
    {
        await using var connection = new OracleConnection(System());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = "SELECT NVL(SUM(executions), 0) FROM v$sqlstats WHERE sql_id = :sql_id";
        command.Parameters.Add(new OracleParameter("sql_id", sqlId));
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private string System() => new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = "system" }.ConnectionString;

    /// <summary>Statistics on fixed tables take SYS; the container's password is the same.</summary>
    private string Sys() => new OracleConnectionStringBuilder(System()) { UserID = "sys", DBAPrivilege = "SYSDBA", Pooling = false }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, params string[] statements)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    private async Task<IDatabaseConnection> OpenAsync(string? user = null, string? password = null)
    {
        var (profile, defaultPassword) = oracle.RequireProfile();
        if (user is not null)
        {
            profile = profile with { User = user };
        }

        return await new OracleDatabaseConnector().OpenAsync(profile, password ?? defaultPassword, "Serverlast", Ct);
    }

    /// <summary>
    /// The SID of a session as <c>V$SESSION</c> shows it. Tests run in parallel against one container, so a test on
    /// <c>V$SESSION</c> picks its own sessions by SID, never the first that waits.
    /// </summary>
    private static async Task<int> SidAsync(OracleConnection session)
    {
        await using var command = session.CreateCommand();
        command.CommandText = "SELECT TO_NUMBER(SYS_CONTEXT('USERENV', 'SID')) FROM dual";
        return Convert.ToInt32(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_statement_another_session_runs_shows_up_with_its_figures_text_and_plan()
    {
        await using var connection = await OpenAsync();
        var monitor = new ServerLoadMonitor(connection.ServerLoad, new ServerLoadTracker());
        await monitor.OpenAsync(null, Ct);
        Assert.Equal(1, monitor.Environment!.Instances);
        Assert.True(monitor.Environment.Cpus > 0);
        var counters = await connection.ServerLoad.ReadCountersAsync(Ct);
        Assert.Equal(0, (counters.At - counters.Utc!.Value).Ticks % TimeSpan.TicksPerMinute); // the offset exactly: every look compares it

        // Longer than SQL_TEXT, which keeps 1000 bytes – with umlauts about 500 characters (second review of WP-75): the list
        // marks it as maybe cut, the details bring the whole text.
        var sql = $"SELECT /* fs_load_{Guid.NewGuid():N} {new string('ä', 700)} */ COUNT(*) FROM all_objects WHERE ROWNUM <= 50";
        await RunAsync(sql, 12);

        await Task.Delay(TimeSpan.FromSeconds(1.2), Ct); // the next look must be at least a second later (LAST_ACTIVE_TIME)
        var sample = await monitor.LookAsync(null, Ct);

        Assert.NotNull(sample);
        Assert.True(sample.ExecutionsPerSecond > 0);
        var sqlId = Plans.SqlId(sql);

        // The page must count what the server counted – not the 12 executions sent: Oracle does not always count all of them
        // (CI on main after 3.67.0: V$SQLSTATS and V$SQL held 9 for 30 s, the page counted 9). V$SQLSTATS may also bring its
        // figures late (CI after WP-75: 4 right after): the next looks bring the rest.
        StatementRow? row = null;
        var again = 0;
        var looks = new List<string> { await CursorStateAsync(sqlId, monitor.Tracker, "first look") };
        try
        {
            await Wait.UntilAsync(async () =>
            {
                row = monitor.Tracker.Top(null, TopStatementSort.Executions, StatementFilter.None, 10_000).SingleOrDefault(r => r.SqlId == sqlId);
                if (row is not null && row.Info?.Schema is null)
                {
                    again++;
                    await RunAsync(sql, 1); // its cursor left the shared pool before the look asked whose it is (CI 2026-12-27)
                }
                else if (row is not null && row.Figures.Executions == await ServerExecutionsAsync(sqlId))
                {
                    return true;
                }

                await Task.Delay(TimeSpan.FromSeconds(1.1), Ct); // a second apart: LAST_ACTIVE_TIME has whole seconds
                var since = ServerLoadMonitor.ActiveSince(monitor.Tracker.StatementsSince!.Value);
                await monitor.LookAsync(null, Ct);
                looks.Add(await CursorStateAsync(sqlId, monitor.Tracker, $"look since {since:HH:mm:ss}"));
                return false;
            }, "the executions the server counted, and whose statement it is");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // What the server held at each look, to tell late figures from figures a look missed.
            Assert.Fail($"{e.Message} SQL_ID {sqlId}:{Environment.NewLine}{string.Join(Environment.NewLine, looks)}");
        }

        Assert.InRange(row!.Figures.Executions, 1, 12 + again);
        Assert.StartsWith(row.Info!.Text!, sql, StringComparison.Ordinal);
        Assert.True(row.Info.Text!.Length < 1000);
        Assert.True(row.Info.MayBeCut);
        Assert.Equal(Owner, row.Info?.Schema);

        Assert.Equal(new StatementText(sql, false), await connection.ServerLoad.ReadFullTextAsync(sqlId, Ct));
        Assert.Null(await connection.ServerLoad.ReadFullTextAsync("0000000000000", Ct));
        // Oracle may have dropped the plan meanwhile (CI 2026-11-10: text and figures there, no steps): run it once more.
        var plan = await CursorPlans.ReadAsync(() => connection.Schema.GetCursorByIdAsync(sqlId, Ct), () => RunAsync(sql, 1));
        Assert.Equal(sql, plan.Sql);
        Assert.NotEmpty(plan.Steps);
        Assert.Null(await connection.Schema.GetCursorByIdAsync("0000000000000", Ct));
    }

    [Fact]
    public async Task A_cursor_whose_plan_oracle_dropped_keeps_its_figures_and_has_the_plan_again_after_the_next_run()
    {
        await using var connection = await OpenAsync();
        var sql = $"SELECT /* fs_drop_{Guid.NewGuid():N} */ COUNT(*) FROM all_objects WHERE ROWNUM <= 50";
        var sqlId = Plans.SqlId(sql);
        await RunAsync(sql, 3);
        await Wait.UntilAsync(async () =>
        {
            if (await CursorPlans.DropAsync(System(), sqlId, Ct))
            {
                return true;
            }

            await RunAsync(sql, 1); // under the suite's load the whole cursor may be gone already: load it again
            return false;
        }, "the cursor to drop the plan of");
        var dropped = await connection.Schema.GetCursorByIdAsync(sqlId, Ct);

        // What CI saw: the children stay in V$SQL with their figures, the plan is gone – an empty plan, no error. The plan
        // hash stays, so it is not taken for a statement without plan.
        Assert.NotNull(dropped);
        Assert.Equal(sql, dropped.Plan.Sql);
        Assert.True(dropped.Executions >= 1);
        Assert.Empty(dropped.Plan.Steps);
        Assert.False(dropped.HasPlan);
        Assert.False(dropped.HasNoPlanAtAll);

        await RunAsync(sql, 1);
        var again = await connection.Schema.GetCursorByIdAsync(sqlId, Ct);
        Assert.NotNull(again);
        Assert.True(again.HasPlan);
        Assert.NotEmpty(again.Plan.Steps);
    }

    [Fact]
    public async Task A_pl_sql_block_is_found_with_its_figures_and_marked_as_having_no_plan_at_all()
    {
        // Like EF's SaveChanges on Oracle (a block): never any plan rows – not a plan Oracle dropped (review of the fix).
        await using var connection = await OpenAsync();
        var sql = $"BEGIN /* fs_block_{Guid.NewGuid():N} */ DBMS_SESSION.SET_IDENTIFIER(NULL); END;";
        await RunAsync(sql, 2);

        // Aged out under the suite's load, or gone between the lookup's reads: run it again.
        var cursor = await CursorPlans.FindAsync(() => connection.Schema.GetCursorByIdAsync(Plans.SqlId(sql), Ct), () => RunAsync(sql, 1));

        Assert.True(cursor.Executions >= 1);
        Assert.False(cursor.HasPlan);
        Assert.True(cursor.HasNoPlanAtAll);
        Assert.Equal(0, cursor.PlanHashValue);
    }

    /// <summary>Runs <paramref name="sql"/> <paramref name="times"/> times in a session of its own (another program).</summary>
    private async Task RunAsync(string sql, int times)
    {
        await using var other = new OracleConnection(oracle.RequireConnectionString());
        await other.OpenAsync(Ct);
        for (var i = 0; i < times; i++)
        {
            await using var command = other.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteScalarAsync(Ct);
        }
    }

    [Theory]
    [InlineData(TopStatementSort.Cpu)]
    [InlineData(TopStatementSort.CpuPerExecution)]
    [InlineData(TopStatementSort.Elapsed)]
    [InlineData(TopStatementSort.ElapsedPerExecution)]
    [InlineData(TopStatementSort.Executions)]
    [InlineData(TopStatementSort.BufferGets)]
    [InlineData(TopStatementSort.BufferGetsPerExecution)]
    [InlineData(TopStatementSort.DiskReads)]
    [InlineData(TopStatementSort.Rows)]
    [InlineData(TopStatementSort.UserIoWait)]
    [InlineData(TopStatementSort.ConcurrencyWait)]
    [InlineData(TopStatementSort.ApplicationWait)]
    public async Task The_list_since_loading_is_sorted_filtered_and_cut_on_the_server(TopStatementSort sort)
    {
        await using var connection = await OpenAsync();

        var rows = await ReadOwnAsync();
        for (var again = 0; again < 5 && rows.Any(r => r.Info!.Users.Count == 0); again++)
        {
            rows = await ReadOwnAsync(); // a cursor aged out between the filter and its users (CI 2026-12-27): the next list is without it
        }

        Task<IReadOnlyList<StatementRow>> ReadOwnAsync() => connection.ServerLoad.ReadTopSinceLoadAsync(sort, new StatementFilter(Owner.ToLowerInvariant()), 5, Ct);
        var all = await connection.ServerLoad.ReadTopSinceLoadAsync(sort, StatementFilter.None, 5, Ct); // review: the top first, then V$SQL

        Assert.InRange(rows.Count, 1, 5); // this session's own statements at least
        Assert.All(rows, r => Assert.Contains(Owner, r.Info!.Schema, StringComparison.Ordinal));
        Assert.Equal(5, all.Count);
        foreach (var list in new[] { rows, all })
        {
            Assert.Equal(list.Select(r => r.Figures.ValueOf(sort)).OrderDescending(), list.Select(r => r.Figures.ValueOf(sort)));
            Assert.All(list, r => Assert.True(r.Plans >= 1));
        }
    }

    /// <summary>
    /// Backlog 2026-11-07: V$SQLSTATS holds one row per statement (its latest plan), so counted there a statement whose plan
    /// changed had one plan like every other.
    /// </summary>
    [Fact]
    public async Task The_list_since_loading_counts_the_plans_of_a_statement()
    {
        await using var connection = await OpenAsync();
        var tag = $"FS{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var sql = $"SELECT /* {tag} */ MAX(text) FROM {tag} WHERE id BETWEEN 5 AND 9";
        // One session per environment: ODP.NET runs a statement it has cached again with the plan it had.
        // Not from the pool: one opened before the role was granted does not see V$SQL, and the changed optimizer setting would go back into it.
        var unpooled = new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { Pooling = false }.ConnectionString;
        await using var app = new OracleConnection(unpooled);
        await using var other = new OracleConnection(unpooled);
        await app.OpenAsync(Ct);
        await other.OpenAsync(Ct);
        async Task<object?> RunAsync(string text, OracleConnection? session = null)
        {
            await using var command = (session ?? app).CreateCommand();
            command.CommandText = text;
            return await command.ExecuteScalarAsync(Ct);
        }

        await RunAsync($"CREATE TABLE {tag} (id NUMBER PRIMARY KEY, text VARCHAR2(100))");
        try
        {
            await RunAsync($"INSERT INTO {tag} SELECT LEVEL, RPAD('x', 100, 'x') FROM dual CONNECT BY LEVEL <= 5000");
            await RunAsync($"BEGIN DBMS_STATS.GATHER_TABLE_STATS(USER, '{tag}'); END;");
            foreach (var session in new[] { app, other })
            {
                await RunAsync($"BEGIN DBMS_APPLICATION_INFO.SET_MODULE('{tag}', NULL); END;", session);
            }

            await RunAsync("ALTER SESSION SET optimizer_index_cost_adj = 10000", other);
            await Wait.UntilAsync(async () =>
            {
                await RunAsync(sql); // over the index
                await RunAsync(sql, other); // full scan
                return Convert.ToInt32(await RunAsync($"SELECT COUNT(DISTINCT plan_hash_value) FROM v$sql WHERE sql_id = '{Plans.SqlId(sql)}'"), CultureInfo.InvariantCulture) == 2;
            }, "two plans in V$SQL");

            foreach (var filter in new[] { new StatementFilter(Module: tag), StatementFilter.None })
            {
                var rows = await connection.ServerLoad.ReadTopSinceLoadAsync(TopStatementSort.Executions, filter, 100_000, Ct);
                Assert.Equal(2, rows.Single(r => r.SqlId == Plans.SqlId(sql)).Plans);
            }
        }
        finally
        {
            await RunAsync($"DROP TABLE {tag} PURGE");
        }
    }

    [Fact]
    public async Task A_waiting_session_is_listed_with_its_wait_and_the_reading_session_is_not()
    {
        await using var connection = await OpenAsync();
        await using var other = new OracleConnection(oracle.RequireConnectionString());
        await other.OpenAsync(Ct);
        var otherSid = await SidAsync(other); // other tests sleep in parallel too
        await using var command = other.CreateCommand();
        command.CommandText = "BEGIN DBMS_SESSION.SLEEP(4); END;";
        var sleeping = command.ExecuteNonQueryAsync(Ct);

        bool Sleeps(ActiveSession s) => s.Sid == otherSid && s.Event?.Contains("timer", StringComparison.OrdinalIgnoreCase) == true;
        IReadOnlyList<ActiveSession> sessions = [];
        await Wait.UntilAsync(async () =>
        {
            sessions = await connection.ServerLoad.ReadActiveSessionsAsync(Ct);
            return sessions.Any(Sleeps);
        }, "the sleeping session");
        await sleeping;

        var waiting = sessions.Single(Sleeps);
        Assert.Equal(Owner, waiting.User);
        Assert.False(waiting.OnCpu);
        Assert.DoesNotContain(sessions, s => s.ClientInfo == connection.SessionTag);
    }

    /// <summary>
    /// Review of WP-99 M4: for agents the module filter looks at the module without the host Oracle appends and without a
    /// folder – a filter on the host part finds nothing, so it cannot spell out the machine; the whole module still filters
    /// for the page.
    /// </summary>
    [Fact]
    public async Task A_module_filter_without_host_does_not_find_the_host_part()
    {
        await using var connection = await OpenAsync();
        var tag = $"fs{Guid.NewGuid():N}"[..12];
        var sql = $"SELECT /* {tag} */ COUNT(*) FROM dual";
        await using (var app = new OracleConnection(oracle.RequireConnectionString()))
        {
            await app.OpenAsync(Ct);
            await using var command = app.CreateCommand();
            command.CommandText = $"BEGIN DBMS_APPLICATION_INFO.SET_MODULE('C:\\Apps\\{tag}app@{tag}host (TNS)', NULL); END;";
            await command.ExecuteNonQueryAsync(Ct);
            command.CommandText = sql;
            await command.ExecuteScalarAsync(Ct);
        }

        async Task<bool> FoundAsync(string part, bool withoutHost) =>
            (await connection.ServerLoad.ReadTopSinceLoadAsync(TopStatementSort.Executions, new StatementFilter(null, part) { AsAgentsSee = withoutHost }, 50, Ct))
                .Any(r => r.Info?.Text?.Contains(tag, StringComparison.Ordinal) == true);

        await Wait.UntilAsync(() => FoundAsync($"{tag}app", withoutHost: true), "the statement by its module without host");
        Assert.True(await FoundAsync($"{tag}host", withoutHost: false)); // the page filters the whole module
        Assert.False(await FoundAsync($"{tag}host", withoutHost: true));
        Assert.False(await FoundAsync("Apps", withoutHost: true)); // nor the folder
    }

    /// <summary>
    /// Code review of R27, 1: a look must not read the whole library cache (V$SQL without its index on SQL_ID), on production every
    /// 30 s. The plans of both statements, for the optimizer of 19c and of 23ai, without and with statistics on the fixed tables,
    /// as a DBA gathers them (second pass, K4).
    /// </summary>
    [Theory]
    [InlineData("19.1.0", false, false)]
    [InlineData("19.1.0", false, true)]
    [InlineData("19.1.0", true, false)]
    [InlineData("19.1.0", true, true)]
    [InlineData("23.1.0", false, false)]
    [InlineData("23.1.0", false, true)]
    [InlineData("23.1.0", true, false)]
    [InlineData("23.1.0", true, true)]
    public async Task Texts_and_users_are_read_over_the_index_of_the_library_cache(string optimizer, bool list, bool statistics)
    {
        // V$SQLSTATS; Oracle refuses them on the table of V$SQL.
        const string table = "'SYS', 'X$KKSSQLSTAT'";
        if (statistics)
        {
            await ExecuteAsync(Sys(), $"BEGIN DBMS_STATS.GATHER_TABLE_STATS({table}); END;");
        }

        try
        {
            await AssertReadOverTheIndexAsync(optimizer, list);
        }
        finally
        {
            if (statistics)
            {
                await ExecuteAsync(Sys(), $"BEGIN DBMS_STATS.DELETE_TABLE_STATS({table}); END;");
            }
        }
    }

    private async Task AssertReadOverTheIndexAsync(string optimizer, bool list)
    {
        await using var connection = await OpenAsync();
        var top = await connection.ServerLoad.ReadTopSinceLoadAsync(TopStatementSort.Executions, StatementFilter.None, 50, Ct);
        var (info, ids) = OracleServerLoadReader.InfoLookup([.. top.Select(r => r.SqlId)]);
        var tag = $"/* fs{Guid.NewGuid():N} */ ";
        var sql = (list ? OracleServerLoadReader.TopSinceLoadSql(TopStatementSort.Cpu, filtered: false) : info) + tag;
        await using var session = new OracleConnection(new OracleConnectionStringBuilder(System()) { Pooling = false }.ConnectionString);
        await session.OpenAsync(Ct);
        await using var command = session.CreateCommand();
        command.CommandText = $"ALTER SESSION SET optimizer_features_enable = '{optimizer}'";
        await command.ExecuteNonQueryAsync(Ct);
        command.BindByName = true;
        command.CommandText = sql;
        foreach (var (name, value) in list ? [("top", 50)] : ids.Select(p => (p.Name, p.Value!)))
        {
            command.Parameters.Add(new OracleParameter(name, value));
        }

        var plan = new List<string>();
        await Wait.UntilAsync(async () => // again should Oracle have dropped the plan already
        {
            await using (var rows = await command.ExecuteReaderAsync(Ct))
            {
                while (await rows.ReadAsync(Ct))
                {
                }
            }

            await using var steps = session.CreateCommand();
            steps.CommandText = "SELECT operation || ' ' || options || ' ' || object_name FROM v$sql_plan WHERE sql_id = :id ORDER BY child_number, id";
            steps.Parameters.Add(new OracleParameter("id", Plans.SqlId(sql)));
            plan.Clear();
            await using var reader = await steps.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                plan.Add(reader.GetString(0));
            }

            return plan.Count > 0;
        }, "the plan");

        var cursors = plan.Where(s => s.Contains("X$KGLCURSOR", StringComparison.Ordinal)).ToList();
        Assert.True(cursors.Count > 0 && cursors.All(s => s.Contains("FIXED INDEX", StringComparison.Ordinal)), string.Join(Environment.NewLine, plan));
        Assert.True(list || plan.Count(s => s.Contains("X$KKSSQLSTAT", StringComparison.Ordinal)) == 1, string.Join(Environment.NewLine, plan)); // V$SQLSTATS once
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS5: the same app in two schemas sends the same text, one SQL_ID. The list named only the last
    /// schema and module by name, and a filter on the other found nothing.
    /// </summary>
    [Fact]
    public async Task A_statement_two_schemas_run_names_both_and_is_found_by_each()
    {
        await using var connection = await OpenAsync();
        var tag = $"fs{Guid.NewGuid():N}"[..12];
        var sql = $"SELECT /* {tag} */ COUNT(*) FROM dual";
        var own = new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { Pooling = false };
        var external = new OracleConnectionStringBuilder(own.ConnectionString) { UserID = ExternalNamedUser, Password = NoRightsPassword };
        await using var first = new OracleConnection(own.ConnectionString);
        await using var second = new OracleConnection(external.ConnectionString);
        foreach (var (session, module) in new[] { (first, $"{tag}\tweb"), (second, $"{tag}job") })
        {
            await session.OpenAsync(Ct);
            await using var command = session.CreateCommand();
            command.CommandText = $"BEGIN DBMS_APPLICATION_INFO.SET_MODULE('{module}', NULL); END;";
            await command.ExecuteNonQueryAsync(Ct);
            // A cursor of its own, as with tables of its own: over the same objects Oracle shares one, with the first schema only.
            command.CommandText = $"ALTER SESSION SET optimizer_index_cost_adj = {(session == first ? 90 : 80)}";
            await command.ExecuteNonQueryAsync(Ct);
        }

        async Task<StatementRow?> FindAsync(string? schema, string? module) =>
            (await connection.ServerLoad.ReadTopSinceLoadAsync(TopStatementSort.Executions, new StatementFilter(schema, module), 100_000, Ct))
                .SingleOrDefault(r => r.SqlId == Plans.SqlId(sql));

        await Wait.UntilAsync(async () =>
        {
            foreach (var session in new[] { first, second }) // again if Oracle dropped the cursors meanwhile
            {
                await using var command = session.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteScalarAsync(Ct);
            }

            return (await FindAsync(null, null))?.Info?.Users.Count == 2;
        }, "both cursors in V$SQL");

        StatementUser[] users = [new(Owner, $"{tag} web"), new(ExternalNamedUser.Trim('"').ToUpperInvariant(), $"{tag}job")];
        foreach (var row in new[] { await FindAsync(Owner, tag), await FindAsync(users[1].Schema, "job"), await FindAsync(null, "web") })
        {
            Assert.Equal(users.OrderBy(u => u.Schema, StringComparer.Ordinal), row!.Info!.Users);
        }

        Assert.Null(await FindAsync(Owner, $"{tag}job"));
        var info = Assert.Single(await connection.ServerLoad.ReadStatementInfoAsync([Plans.SqlId(sql), "0000000000000"], Ct));
        Assert.Equal(users.OrderBy(u => u.Schema, StringComparer.Ordinal), info.Users);
        Assert.StartsWith("SELECT", info.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Decision of the user 2026-12-04: a database user naming an OS account (OPS$…) reaches agents as "(external user)" – so
    /// the schema filter for agents finds the statement by that, never by the OS account's name; the page filters the name.
    /// </summary>
    [Fact]
    public async Task A_schema_filter_as_agents_see_it_does_not_find_an_external_users_name()
    {
        await using var connection = await OpenAsync();
        var tag = $"fs{Guid.NewGuid():N}"[..12];
        var builder = new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = ExternalNamedUser, Password = NoRightsPassword };
        await using (var external = new OracleConnection(builder.ConnectionString))
        {
            await external.OpenAsync(Ct);
            await using var command = external.CreateCommand();
            command.CommandText = $"SELECT /* {tag} */ COUNT(*) FROM dual";
            await command.ExecuteScalarAsync(Ct);
        }

        async Task<bool> FoundAsync(string part, bool asAgentsSee) =>
            (await connection.ServerLoad.ReadTopSinceLoadAsync(TopStatementSort.Executions, new StatementFilter(part) { AsAgentsSee = asAgentsSee }, 50, Ct))
                .Any(r => r.Info?.Text?.Contains(tag, StringComparison.Ordinal) == true);

        await Wait.UntilAsync(() => FoundAsync("FS_LOAD_EXT", asAgentsSee: false), "the statement by its schema");
        Assert.True(await FoundAsync("external user", asAgentsSee: true));
        Assert.False(await FoundAsync("FS_LOAD_EXT", asAgentsSee: true));
        Assert.False(await FoundAsync("OPS$", asAgentsSee: true));
    }

    /// <summary>
    /// WP-99 M4 (lock_waits): a session waiting for a row lock names its blocker, and the blocker – idle, holding an open
    /// transaction, so not among the active sessions – is found as one.
    /// </summary>
    [Fact]
    public async Task A_lock_wait_names_its_blocker_and_an_idle_blocker_is_found()
    {
        var table = $"FS_LOCK_{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var owner = oracle.RequireConnectionString();
        await ExecuteAsync(owner, $"CREATE TABLE {table} (id NUMBER PRIMARY KEY)", $"INSERT INTO {table} VALUES (1)");
        try
        {
            await using var connection = await OpenAsync();
            await using var holder = new OracleConnection(owner);
            await holder.OpenAsync(Ct);
            await using var transaction = holder.BeginTransaction();
            await using (var update = holder.CreateCommand())
            {
                update.CommandText = $"UPDATE {table} SET id = id WHERE id = 1";
                await update.ExecuteNonQueryAsync(Ct);
            }

            await using var waiter = new OracleConnection(owner);
            await waiter.OpenAsync(Ct);
            // Other tests run in parallel and may have sessions waiting for locks of their own: look only at these two.
            var holderSid = await SidAsync(holder);
            var waiterSid = await SidAsync(waiter);
            await using var blocked = waiter.CreateCommand();
            blocked.CommandText = $"UPDATE {table} SET id = id WHERE id = 1";
            var waiting = blocked.ExecuteNonQueryAsync(Ct);

            IReadOnlyList<ActiveSession> active = [];
            await Wait.UntilAsync(async () =>
            {
                // The holder, not any blocker: for a moment Oracle also names one for waits that are no lock (a block another session reads).
                active = await connection.ServerLoad.ReadActiveSessionsAsync(Ct);
                return active.Any(s => s.Sid == waiterSid && s.BlockingSid == holderSid);
            }, "the session waiting for the holder's lock");
            var blockers = await connection.ServerLoad.ReadBlockingSessionsAsync(Ct);
            await transaction.RollbackAsync(Ct);
            await waiting;

            Assert.Equal(holderSid, active.Single(s => s.Sid == waiterSid).BlockingSid);
            var blocker = Assert.Single(blockers, b => b.Sid == holderSid);
            Assert.Equal((Owner, false, false), (blocker.User, blocker.Active, blocker.OnCpu));
            Assert.Null(blocker.Event);
            Assert.DoesNotContain(active, s => s.Sid == blocker.Sid);
        }
        finally
        {
            await ExecuteAsync(owner, $"DROP TABLE {table} PURGE");
        }
    }

    [Fact]
    public async Task Without_rights_on_the_v_views_the_reader_says_what_is_missing()
    {
        await using var connection = await OpenAsync(NoRightsUser, NoRightsPassword);

        var refused = await Assert.ThrowsAsync<ServerLoadUnavailableException>(() => connection.ServerLoad.ReadEnvironmentAsync(Ct));

        Assert.Contains("SELECT_CATALOG_ROLE", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<PlanUnavailableException>(() => connection.Schema.GetCursorByIdAsync("0000000000000", Ct));
    }
}
