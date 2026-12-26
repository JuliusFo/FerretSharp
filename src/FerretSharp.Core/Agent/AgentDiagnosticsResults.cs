namespace FerretSharp.Core.Agent;

// The answers of the milestone 4 tools (WP-99, ADR 0058), as the MCP server hands them to the agent as JSON.

/// <summary>A statement of the top list, its figures summed since it was loaded; times in milliseconds.</summary>
/// <param name="Sql">The first 1000 bytes without string literals (<see cref="AgentToolbox.StatementText"/>); null once gone from the shared pool.</param>
/// <param name="SqlMayBeCut">True if the text may end before the statement does.</param>
/// <param name="Schema">The user the statement was parsed as.</param>
public sealed record AgentStatementLoad(
    string SqlId, string? Sql, bool? SqlMayBeCut, string? Module, string? Schema, long Executions, double ElapsedMs, double ElapsedMsPerExecution,
    double CpuMs, long BufferGets, long DiskReads, long Rows, double UserIoWaitMs, double ConcurrencyWaitMs, double ApplicationWaitMs, int? Plans,
    DateTime? LastActive);

public sealed record AgentServerLoad(
    string Connection, string SortedBy, IReadOnlyList<AgentStatementLoad> Statements, IReadOnlyList<AgentSession> ActiveSessions,
    bool SessionsTruncated, string Note);

/// <param name="Waiting">Sessions in a call held up by another (<see cref="AgentSession.BlockedBy"/>).</param>
/// <param name="Blockers">The sessions holding them up; one not in a call holds an open transaction.</param>
public sealed record AgentLockWaits(string Connection, IReadOnlyList<AgentSession> Waiting, IReadOnlyList<AgentSession> Blockers, bool Truncated, string Note);

/// <summary>All runs of one statement text of the attached app; times in milliseconds.</summary>
/// <param name="Origin">How EF Core sent it: Linq, LazyLoading, FromSql, ExecuteSql, SaveChanges ….</param>
/// <param name="LastError">The Oracle code of the last error only (ORA-00942), never its text.</param>
/// <param name="Navigation">For lazy loading: the navigation loaded last.</param>
/// <param name="Repeated">True if it ran at least 10 times within 2 s in one DbContext (N+1).</param>
/// <param name="Burst">The most runs within those 2 s in one DbContext.</param>
/// <param name="Canceled">Runs the app cancelled; null if none.</param>
public sealed record AgentAppStatement(
    string Origin, string Sql, int Count, double TotalMs, double AverageMs, double MaxMs, long Rows, int Errors, string? LastError, string? Navigation,
    bool? Repeated, int Burst, int? Canceled = null);

/// <param name="Connection">The app's connection, if FerretSharp found it and it is open and released for agents.</param>
/// <param name="Since">When the recording began.</param>
/// <param name="Commands">Commands recorded, over all statements.</param>
/// <param name="DistinctStatements">Statements recorded; the list holds the top ones.</param>
/// <param name="Truncated">More different statements came than a recording keeps; the others only count in <paramref name="Commands"/>.</param>
/// <param name="Lost">Commands missing in all the figures (<see cref="AppTrace.RecordingSnapshot.Lost"/>); null if none.</param>
public sealed record AgentAppStatements(
    string App, bool Recording, string? Connection, DateTimeOffset? Since, int Commands, double TotalMs, IReadOnlyList<AgentAppStatement> Statements,
    int DistinctStatements, bool Truncated, string Note, int? Lost = null);
