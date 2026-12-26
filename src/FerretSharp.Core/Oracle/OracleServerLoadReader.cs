using System.Data.Common;
using System.Globalization;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.ServerLoad;
using static FerretSharp.Core.Oracle.OracleReading;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// The server load from the V$ views outside the management packs (WP-75, ADR 0045). The counters come as one row of scalar
/// subqueries: one round trip per look, and <c>MAX</c> because a container database may show a row per container.
/// </summary>
internal sealed class OracleServerLoadReader(OracleSession session) : IServerLoadReader
{
    // Every view the page reads, so a missing right shows before the baseline is read (ORA-00942 fails the whole statement).
    public const string EnvironmentSql = """
        SELECT TO_NUMBER(SYS_CONTEXT('USERENV', 'CON_ID')),
               (SELECT COUNT(*) FROM gv$instance),
               (SELECT MAX(value) FROM v$osstat WHERE stat_name = 'NUM_CPUS'),
               (SELECT COUNT(*) FROM v$sqlstats WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$sql WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$sys_time_model WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$sysstat WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$system_wait_class WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$instance WHERE ROWNUM = 1)
             + (SELECT COUNT(*) FROM v$session WHERE ROWNUM = 1)
          FROM dual
        """;

    // SYSTIMESTAMP in the server's time zone, like LAST_ACTIVE_TIME; as TIMESTAMP, which ODP.NET reads as DateTime.
    public const string CountersSql = """
        SELECT CAST(SYSTIMESTAMP AS TIMESTAMP),
               (SELECT MAX(startup_time) FROM v$instance),
               (SELECT MAX(value) FROM v$osstat WHERE stat_name = 'NUM_CPUS'),
               (SELECT MAX(value) FROM v$osstat WHERE stat_name = 'BUSY_TIME'),
               (SELECT MAX(value) FROM v$osstat WHERE stat_name = 'IDLE_TIME'),
               (SELECT MAX(value) FROM v$sys_time_model WHERE stat_name = 'DB time'),
               (SELECT MAX(value) FROM v$sys_time_model WHERE stat_name = 'DB CPU'),
               (SELECT MAX(value) FROM v$sysstat WHERE name = 'execute count'),
               (SELECT MAX(value) FROM v$sysstat WHERE name = 'session logical reads'),
               (SELECT MAX(value) FROM v$sysstat WHERE name = 'user commits'),
               SYS_EXTRACT_UTC(SYSTIMESTAMP)
          FROM dual
        """;

    // TIME_WAITED_FG: foreground sessions only (what users wait for), in centiseconds.
    public const string WaitClassesSql = """
        SELECT wait_class, MAX(time_waited_fg)
          FROM v$system_wait_class
         WHERE wait_class <> 'Idle'
         GROUP BY wait_class
        """;

    private const string StatementColumns = """
        sql_id, plan_hash_value, con_id, executions, cpu_time, elapsed_time, buffer_gets, disk_reads, rows_processed, parse_calls,
               user_io_wait_time, concurrency_wait_time, application_wait_time
        """;

    public const string AllStatementsSql = $"""
        SELECT {StatementColumns}
          FROM v$sqlstats
        """;

    // One scan, every 30 s also on Prod: V$SQLSTATS keeps one row per SQL_ID and container (documented since 11g, seen on the
    // user's database), so the rows active since are whole statements. A self-join to bring every row of a statement would
    // only matter for a row per plan, and cost a join over fixed tables (review of fix-server-load-plan-change).
    public const string StatementsSinceSql = $"""
        SELECT {StatementColumns}
          FROM v$sqlstats
         WHERE last_active_time >= :since
        """;

    /// <summary>The columns of <see cref="StatementFigures"/> in their order.</summary>
    private static readonly string[] FigureColumns =
    [
        "executions", "cpu_time", "elapsed_time", "buffer_gets", "disk_reads", "rows_processed", "parse_calls",
        "user_io_wait_time", "concurrency_wait_time", "application_wait_time",
    ];

    public const string ActiveSessionsSql = """
        SELECT sid, serial#, username, osuser, machine, program, module, client_info, sql_id,
               CASE WHEN state = 'WAITING' THEN event END, CASE WHEN state = 'WAITING' THEN wait_class END,
               last_call_et,
               CASE WHEN blocking_session_status = 'VALID' AND blocking_instance = SYS_CONTEXT('USERENV', 'INSTANCE') THEN blocking_session END
          FROM v$session
         WHERE status = 'ACTIVE' AND type = 'USER' AND sid <> SYS_CONTEXT('USERENV', 'SID')
         ORDER BY last_call_et DESC, sid
         FETCH FIRST 200 ROWS ONLY
        """;

    // The sessions holding up others (WP-99 M4): BLOCKING_SESSION is a SID of BLOCKING_INSTANCE, so only those of this
    // instance (oracle.md). A blocker is often idle – an open transaction – and then not in the list above.
    public const string BlockingSessionsSql = """
        SELECT sid, serial#, username, osuser, machine, program, module, client_info, sql_id,
               CASE WHEN status = 'ACTIVE' AND state = 'WAITING' THEN event END,
               CASE WHEN status = 'ACTIVE' AND state = 'WAITING' THEN wait_class END,
               last_call_et,
               CASE WHEN blocking_session_status = 'VALID' AND blocking_instance = SYS_CONTEXT('USERENV', 'INSTANCE') THEN blocking_session END,
               CASE WHEN status = 'ACTIVE' THEN 1 ELSE 0 END
          FROM v$session
         WHERE type = 'USER'
           AND sid IN (SELECT blocking_session FROM v$session
                        WHERE blocking_session_status = 'VALID' AND blocking_instance = SYS_CONTEXT('USERENV', 'INSTANCE'))
         ORDER BY sid
         FETCH FIRST 200 ROWS ONLY
        """;

    // The whole text of a statement: from V$SQL while the cursor is there – V$SQLSTATS.SQL_FULLTEXT keeps only the first
    // 1000 bytes after a while (E2E of the review of WP-75: 1000 there, 1539 in V$SQL for the same SQL_ID). The second only
    // when the first is gone, so the source says whether it may be cut.
    public const string FullTextSql = """
        SELECT v.sql_fulltext,
               CASE WHEN v.sql_fulltext IS NULL THEN (SELECT sql_fulltext FROM v$sqlstats WHERE sql_id = :sql_id AND ROWNUM = 1) END
          FROM dual
          LEFT JOIN v$sql v ON v.sql_id = :sql_id AND v.child_number = (SELECT MIN(child_number) FROM v$sql WHERE sql_id = :sql_id)
        """;

    /// <summary>
    /// The top list since loading, with the sort column filled in (<see cref="SortExpression"/>, never text from outside).
    /// The figures from <c>V$SQLSTATS</c>, summed over the plans: it keeps them after a cursor left the library cache, where
    /// <c>V$SQLAREA</c> already lost it (E2E of WP-75: the most expensive statement of a finished batch was missing).
    /// The number of plans comes from the cursors in <c>V$SQL</c> – <c>V$SQLSTATS</c> has one row per statement and container, with
    /// its latest plan only; a statement no longer there, or one without a plan (hash 0: a block), counts as one.
    /// Module and schema come from <c>V$SQL</c> too; a statement no longer there has none and drops out of a filter. A filter
    /// looks at every cursor, not at the list shown (<see cref="UsersList"/>). Only the top statements look up the rest in
    /// <c>V$SQL</c>, by one join (review of WP-75: grouping all of it costs library cache mutexes on a large shared pool).
    /// </summary>
    internal static string TopSinceLoadSql(TopStatementSort sort, bool filtered, bool asAgentsSee = false)
    {
        // Module and schema as agents see them (StatementFilter.AsAgentsSee): the module without '@host' and without a folder,
        // a schema naming an OS account as AgentSession.ExternalUser.
        const string Plain = "REGEXP_REPLACE(c.module, '@[^ (]*')";
        var module = asAgentsSee ? $"SUBSTR({Plain}, GREATEST(INSTR({Plain}, '/', -1), INSTR({Plain}, '\\', -1)) + 1)" : "c.module";
        var schema = asAgentsSee ? ExternalUserSql("c.parsing_schema_name") : "c.parsing_schema_name";
        // The hint: with statistics on V$SQLSTATS the optimizer of 19c takes the top rows for all of them and reads V$SQL whole.
        var order = $"ORDER BY {SortExpression(sort)} DESC NULLS LAST, s.sql_id";
        var where = filtered
            ? $"""

                             WHERE sql_id IN (SELECT c.sql_id
                                                FROM v$sql c
                                               WHERE (:schema_part IS NULL OR INSTR(UPPER({schema}), UPPER(:schema_part)) > 0)
                                                 AND (:module_part IS NULL OR INSTR(UPPER({module}), UPPER(:module_part)) > 0))
              """
            : "";
        return $"""
            WITH a AS (SELECT sql_id, {string.Join(", ", FigureColumns.Select(c => $"SUM({c}) {c}"))},
                              MAX(sql_text) sql_text, MAX(last_active_time) last_active_time
                         FROM v$sqlstats{where}
                        GROUP BY sql_id),
                 s AS (SELECT * FROM a s {order} FETCH FIRST :top ROWS ONLY)
            SELECT s.sql_id, {string.Join(", ", FigureColumns.Select(c => "s." + c))}, GREATEST(NVL(u.plans, 1), 1) plans, s.sql_text, u.users, s.last_active_time
              FROM s
              LEFT JOIN (SELECT sql_id, MAX(plans) plans, {UsersList} users
                           FROM (SELECT sql_id, parsing_schema_name, module, COUNT(DISTINCT NULLIF(plan_hash_value, 0)) OVER (PARTITION BY sql_id) plans,
                                        DENSE_RANK() OVER (PARTITION BY sql_id ORDER BY parsing_schema_name, module) n,
                                        ROW_NUMBER() OVER (PARTITION BY sql_id, parsing_schema_name, module ORDER BY plan_hash_value) twin
                                   FROM (SELECT /*+ LEADING(s) USE_NL(c) */ s.sql_id, c.plan_hash_value, c.parsing_schema_name, {ModuleColumn("c")} module
                                           FROM s
                                           LEFT JOIN v$sql c ON c.sql_id = s.sql_id))
                          GROUP BY sql_id) u
                ON u.sql_id = s.sql_id
             {order}
            """;
    }

    /// <summary>
    /// The first <see cref="StatementInfo.MaxUsers"/> pairs of parsing schema and module of a statement as one text, a line each
    /// with a tab between (<see cref="UsersOf"/>): at most 20 × (128 + 64) bytes, within <c>LISTAGG</c>'s 4000. <c>n</c> numbers the
    /// pairs, <c>twin</c> the cursors of one.
    /// </summary>
    private static readonly string UsersList =
        $"LISTAGG(CASE WHEN parsing_schema_name IS NOT NULL AND twin = 1 AND n <= {StatementInfo.MaxUsers} THEN parsing_schema_name || CHR(9) || module END, CHR(10)) WITHIN GROUP (ORDER BY n)";

    private static string ModuleColumn(string alias) => $"TRANSLATE({alias}.module, CHR(9) || CHR(10), '  ')";

    internal static IReadOnlyList<StatementUser> UsersOf(string? users) =>
        users is null ? [] : [.. users.Split('\n').Select(line => line.Split('\t')).Select(u => new StatementUser(NullIfEmpty(u[0]), NullIfEmpty(u.ElementAtOrDefault(1))))];

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    /// <summary>
    /// <paramref name="column"/> as agents see a database user: <c>AgentSession.ExternalUser</c> where it names an OS account –
    /// the same names as <c>AgentSession.IsExternal</c> (<c>OPS$</c> prefix, <c>@</c> or <c>\</c>); change both together.
    /// </summary>
    internal static string ExternalUserSql(string column) =>
        $"CASE WHEN UPPER({column}) LIKE 'OPS$%' OR INSTR({column}, '@') > 0 OR INSTR({column}, '\\') > 0 THEN '{Agent.AgentSession.ExternalUser}' ELSE {column} END";

    /// <summary>
    /// Text (from <c>V$SQLSTATS</c>, which keeps it longest), module and schema (from <c>V$SQL</c>) of up to
    /// <see cref="ServerLoadMonitor.InfoBatch"/> statements, one bind each. <c>V$SQL</c> only by joining it to the rows of
    /// <c>V$SQLSTATS</c>: with the binds in an IN list of its own Oracle read the whole library cache, at every look (code review of
    /// R27, 1; the test looks at the plan).
    /// </summary>
    internal static string InfoSql(int count)
    {
        var ids = string.Join(", ", Enumerable.Range(0, count).Select(i => $":id{i}"));
        return $"""
            SELECT sql_id, MAX(sql_text), {UsersList}
              FROM (SELECT sql_id, sql_text, parsing_schema_name, module, 1 twin, ROW_NUMBER() OVER (PARTITION BY sql_id ORDER BY parsing_schema_name, module) n
                      FROM (SELECT DISTINCT s.sql_id, s.sql_text, c.parsing_schema_name, {ModuleColumn("c")} module
                              FROM v$sqlstats s
                              LEFT JOIN v$sql c ON c.sql_id = s.sql_id
                             WHERE s.sql_id IN ({ids})))
             GROUP BY sql_id
            """;
    }

    /// <summary>
    /// The statement and its binds for <paramref name="sqlIds"/>, the IN list filled up to the next of
    /// <see cref="QueryBuilder.LookupSizes"/> with the last id: a list of each length was a statement of its own in the shared
    /// pool of the database being watched, up to 100 of them (review 3.70.0, A18).
    /// </summary>
    internal static (string Sql, IReadOnlyList<QueryParameter> Parameters) InfoLookup(IReadOnlyList<string> sqlIds)
    {
        var size = QueryBuilder.LookupSizes.First(s => s >= sqlIds.Count);
        return (InfoSql(size), [.. Enumerable.Range(0, size).Select(i => new QueryParameter($"id{i}", sqlIds[Math.Min(i, sqlIds.Count - 1)]))]);
    }

    internal static string SortExpression(TopStatementSort sort) => sort switch
    {
        TopStatementSort.Cpu => "s.cpu_time",
        TopStatementSort.CpuPerExecution => "s.cpu_time / NULLIF(s.executions, 0)",
        TopStatementSort.Elapsed => "s.elapsed_time",
        TopStatementSort.ElapsedPerExecution => "s.elapsed_time / NULLIF(s.executions, 0)",
        TopStatementSort.Executions => "s.executions",
        TopStatementSort.BufferGets => "s.buffer_gets",
        TopStatementSort.BufferGetsPerExecution => "s.buffer_gets / NULLIF(s.executions, 0)",
        TopStatementSort.DiskReads => "s.disk_reads",
        TopStatementSort.Rows => "s.rows_processed",
        TopStatementSort.UserIoWait => "s.user_io_wait_time",
        TopStatementSort.ConcurrencyWait => "s.concurrency_wait_time",
        TopStatementSort.ApplicationWait => "s.application_wait_time",
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
    };

    public Task<ServerEnvironment> ReadEnvironmentAsync(CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var rows = await session.ReadListAsync(EnvironmentSql, [],
                reader => new ServerEnvironment(Int(reader, 0) ?? 0, Int(reader, 1) ?? 1, Int(reader, 2) ?? 0), cancellationToken);
            return rows[0];
        });

    public Task<LoadCounters> ReadCountersAsync(CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var waits = await session.ReadListAsync(WaitClassesSql, [],
                reader => (Class: Text(reader, 0) ?? "", Micros: (Long(reader, 1) ?? 0) * 10_000), cancellationToken);
            var rows = await session.ReadListAsync(CountersSql, [], reader => new LoadCounters(
                reader.GetDateTime(0),
                Date(reader, 1) ?? DateTime.MinValue,
                Int(reader, 2) ?? 0,
                Long(reader, 3),
                Long(reader, 4),
                Long(reader, 5) ?? 0,
                Long(reader, 6) ?? 0,
                Long(reader, 7) ?? 0,
                Long(reader, 8) ?? 0,
                Long(reader, 9) ?? 0,
                waits.ToDictionary(w => w.Class, w => w.Micros, StringComparer.Ordinal),
                Date(reader, 10)), cancellationToken);
            return rows[0];
        });

    public Task<IReadOnlyList<StatementCounters>> ReadStatementsAsync(DateTime? activeSince, CancellationToken cancellationToken) =>
        GuardAsync<IReadOnlyList<StatementCounters>>(async () => activeSince is { } since
            ? await session.ReadListAsync(StatementsSinceSql, [new QueryParameter("since", since, OracleTypeHint.Date)], ReadCounters, cancellationToken, many: true)
            : await session.ReadListAsync(AllStatementsSql, [], ReadCounters, cancellationToken, many: true));

    public Task<IReadOnlyList<StatementInfo>> ReadStatementInfoAsync(IReadOnlyList<string> sqlIds, CancellationToken cancellationToken)
    {
        if (sqlIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<StatementInfo>>([]);
        }

        var (sql, parameters) = InfoLookup(sqlIds);
        return GuardAsync<IReadOnlyList<StatementInfo>>(async () => await session.ReadListAsync(
            sql, parameters,
            reader => new StatementInfo(Text(reader, 0) ?? "", Text(reader, 1), UsersOf(Text(reader, 2))), cancellationToken));
    }

    public Task<StatementText?> ReadFullTextAsync(string sqlId, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            var rows = await session.ReadListAsync(FullTextSql, [new QueryParameter("sql_id", sqlId)], reader => (Whole: Text(reader, 0), Kept: Text(reader, 1)),
                cancellationToken);
            return rows.FirstOrDefault() switch
            {
                { Whole: { } whole } => new StatementText(whole, false),
                { Kept: { } kept } => new StatementText(kept, StatementInfo.MayBeCutText(kept)),
                _ => null,
            };
        });

    public Task<IReadOnlyList<StatementRow>> ReadTopSinceLoadAsync(TopStatementSort sort, StatementFilter filter, int count, CancellationToken cancellationToken) =>
        GuardAsync<IReadOnlyList<StatementRow>>(async () => await session.ReadListAsync(TopSinceLoadSql(sort, !filter.IsEmpty, filter.AsAgentsSee),
            filter.IsEmpty
                ? [new QueryParameter("top", count)]
                : [
                    new QueryParameter("schema_part", Part(filter.Schema)),
                    new QueryParameter("module_part", Part(filter.Module)),
                    new QueryParameter("top", count),
                ],
            reader =>
            {
                var sqlId = Text(reader, 0) ?? "";
                return new StatementRow(sqlId, Int(reader, 11), ReadFigures(reader, 1),
                    new StatementInfo(sqlId, Text(reader, 12), UsersOf(Text(reader, 13))), Date(reader, 14));
            }, cancellationToken));

    public Task<IReadOnlyList<ActiveSession>> ReadActiveSessionsAsync(CancellationToken cancellationToken) =>
        GuardAsync<IReadOnlyList<ActiveSession>>(async () => await session.ReadListAsync(ActiveSessionsSql, [], reader => new ActiveSession(
            Int(reader, 0) ?? 0, Int(reader, 1) ?? 0, Text(reader, 2), Text(reader, 3), Text(reader, 4), Text(reader, 5), Text(reader, 6),
            Text(reader, 7), Text(reader, 8), Text(reader, 9), Text(reader, 10), TimeSpan.FromSeconds(Long(reader, 11) ?? 0), Int(reader, 12)),
            cancellationToken));

    public Task<IReadOnlyList<ActiveSession>> ReadBlockingSessionsAsync(CancellationToken cancellationToken) =>
        GuardAsync<IReadOnlyList<ActiveSession>>(async () => await session.ReadListAsync(BlockingSessionsSql, [], reader => new ActiveSession(
            Int(reader, 0) ?? 0, Int(reader, 1) ?? 0, Text(reader, 2), Text(reader, 3), Text(reader, 4), Text(reader, 5), Text(reader, 6),
            Text(reader, 7), Text(reader, 8), Text(reader, 9), Text(reader, 10), TimeSpan.FromSeconds(Long(reader, 11) ?? 0), Int(reader, 12),
            Int(reader, 13) == 1),
            cancellationToken));

    private static string? Part(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Without figures if one is more than a counter reaches: Oracle keeps them unsigned, and one that went below zero reads as
    /// about 1.8E19 – beyond a long. As 0, or left out, the statement would count as loaded again, with all its figures.
    /// </summary>
    internal static StatementCounters ReadCounters(DbDataReader reader) =>
        new(Text(reader, 0) ?? "", Long(reader, 1) ?? 0, Int(reader, 2) ?? 0,
            Enumerable.Range(3, FigureColumns.Length).All(i => Figure(reader, i) is not null) ? ReadFigures(reader, 3) : null);

    /// <summary>A figure, 0 for NULL; null beyond a long (<see cref="ReadCounters"/>).</summary>
    private static long? Figure(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? 0
        : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture) is >= long.MinValue and <= long.MaxValue and var value ? (long)value
        : null;

    /// <summary>The figures in the order of <see cref="FigureColumns"/> from <paramref name="first"/> on.</summary>
    private static StatementFigures ReadFigures(DbDataReader reader, int first) =>
        new(Figure(reader, first) ?? 0, Figure(reader, first + 1) ?? 0, Figure(reader, first + 2) ?? 0, Figure(reader, first + 3) ?? 0,
            Figure(reader, first + 4) ?? 0, Figure(reader, first + 5) ?? 0, Figure(reader, first + 6) ?? 0, Figure(reader, first + 7) ?? 0,
            Figure(reader, first + 8) ?? 0, Figure(reader, first + 9) ?? 0);

    private static async Task<T> GuardAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (DatabaseException ex) when (ex.IsAny(OracleErrorCodes.MissingRights))
        {
            throw new ServerLoadUnavailableException(OracleText.ServerLoadNoRights, ex);
        }
    }
}
