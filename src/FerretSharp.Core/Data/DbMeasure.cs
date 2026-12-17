using System.Diagnostics;
using System.Globalization;

namespace FerretSharp.Core.Data;

/// <summary>What a measured action does on the database (WP-86); the log names it, the UI tells a wait for the model.</summary>
public enum DbAction
{
    /// <summary>Connecting: opening the explorer session, reading the schema, restoring the workspaces.</summary>
    Connect,

    /// <summary>Loading the C# model: it reads the columns of every schema of the model over the explorer session.</summary>
    ModelLoad,

    /// <summary>Checking a schema shown from the cache against the database after connecting (WP-47), over the explorer session.</summary>
    SchemaCheck,

    /// <summary>The structure of a table a tab opens (columns, keys, a view's text).</summary>
    TableStructure,

    /// <summary>
    /// The column search of the quick open box (WP-88): it reads the columns of every schema with listed objects over the
    /// explorer session, once until the schema is read again.
    /// </summary>
    ColumnSearch,

    /// <summary>A block of a grid's rows.</summary>
    Rows,
}

/// <summary>
/// What an action cost on the database (WP-86, ADR 0069): statements, round trips (estimated, <see cref="RoundTrips"/>),
/// rows read, sessions opened and the time spent waiting for a session another caller held.
/// </summary>
/// <param name="RoundTrips">
/// Round trips of the statements: ODP.NET counts none, so they are estimated from the rows read and the fetch size
/// (<c>Oracle.RoundTripEstimate</c>, checked against <c>V$MYSTAT</c> in the integration tests). Opening a session and
/// the session settings sent with it are not in it – see <paramref name="SessionsOpened"/>.
/// </param>
public readonly record struct DbUse(int Statements, int RoundTrips, long Rows, int SessionsOpened, TimeSpan WaitedForSession)
{
    public static readonly DbUse None = default;

    /// <summary>A shorter wait for the session is a busy moment, not worth a word in the log (seen in E2E: "1 ms waiting").</summary>
    private static readonly TimeSpan NoticeableWait = TimeSpan.FromMilliseconds(10);

    public bool IsEmpty => this == None;

    /// <summary>What happened between two readings of the same measure (one step of connecting).</summary>
    public static DbUse operator -(DbUse later, DbUse earlier) => new(
        later.Statements - earlier.Statements, later.RoundTrips - earlier.RoundTrips, later.Rows - earlier.Rows,
        later.SessionsOpened - earlier.SessionsOpened, later.WaitedForSession - earlier.WaitedForSession);

    /// <summary>Two parts together (the steps of connecting).</summary>
    public static DbUse operator +(DbUse a, DbUse b) => new(
        a.Statements + b.Statements, a.RoundTrips + b.RoundTrips, a.Rows + b.Rows, a.SessionsOpened + b.SessionsOpened,
        a.WaitedForSession + b.WaitedForSession);

    /// <summary>"3 statements, ~4 round trips, 120 rows, 1 session opened, 340 ms waiting for the session" – for the log, never translated.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Statements > 0)
        {
            parts.Add(Count(Statements, "statement"));
        }

        if (RoundTrips > 0)
        {
            parts.Add("~" + Count(RoundTrips, "round trip"));
        }

        if (Statements > 0)
        {
            parts.Add(Count(Rows, "row"));
        }

        if (SessionsOpened > 0)
        {
            parts.Add(Count(SessionsOpened, "session") + " opened");
        }

        if (WaitedForSession >= NoticeableWait)
        {
            parts.Add(((long)WaitedForSession.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms waiting for the session");
        }

        return parts.Count == 0 ? "no statements" : string.Join(", ", parts);
    }

    private static string Count(long count, string noun) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? "" : "s");
}

/// <summary>
/// Measures one action of the user on the database (WP-86, ADR 0069): begun where the action starts, it collects what the
/// sessions do in its flow of execution (<see cref="AsyncLocal{T}"/>) – also on a session another action holds, and in work
/// it starts with <c>Task.Run</c>. An action begun inside another counts for both. What comes after <see cref="Dispose"/>
/// is not counted; work that should not count (a session opened ahead) starts with <see cref="ExecutionContext.SuppressFlow"/>.
/// </summary>
/// <remarks>Thread-safe: statements of one action may run on several sessions side by side.</remarks>
public sealed class DbMeasure : IDisposable
{
    private static readonly AsyncLocal<DbMeasure?> CurrentMeasure = new();

    private readonly DbMeasure? _parent;
    private readonly long _started = Stopwatch.GetTimestamp();
    private int _statements;
    private int _roundTrips;
    private long _rows;
    private int _sessions;
    private long _waitedTicks;
    private long _endedTicks = -1;

    private DbMeasure(DbAction action, DbMeasure? parent)
    {
        Action = action;
        _parent = parent;
    }

    /// <summary>
    /// The running measure of the flow of execution, if an action is measured. Work that outlives its action carries the
    /// ended measure in its flow: that one is skipped (Review WP-86, 1).
    /// </summary>
    public static DbMeasure? Current => Running(CurrentMeasure.Value);

    public DbAction Action { get; }

    /// <summary>What was counted so far.</summary>
    public DbUse Use => new(
        Volatile.Read(ref _statements), Volatile.Read(ref _roundTrips), Interlocked.Read(ref _rows), Volatile.Read(ref _sessions),
        TimeSpan.FromTicks(Interlocked.Read(ref _waitedTicks)));

    /// <summary>Since the start; fixed once disposed.</summary>
    public TimeSpan Elapsed => Interlocked.Read(ref _endedTicks) is var ended and >= 0
        ? TimeSpan.FromTicks(ended)
        : Stopwatch.GetElapsedTime(_started);

    /// <summary>Starts measuring <paramref name="action"/> for the calling flow of execution; dispose to end it.</summary>
    public static DbMeasure Begin(DbAction action)
    {
        var measure = new DbMeasure(action, Running(CurrentMeasure.Value));
        CurrentMeasure.Value = measure;
        return measure;
    }

    /// <summary>A statement is sent (one round trip); counts for the current measure and those it was begun in.</summary>
    internal static void CountStatement() => ForEach(m =>
    {
        Interlocked.Increment(ref m._statements);
        Interlocked.Increment(ref m._roundTrips);
    });

    /// <summary>A query's rows were read, with the fetches they took after its execute.</summary>
    internal static void CountFetched(long rows, int furtherRoundTrips) => ForEach(m =>
    {
        Interlocked.Add(ref m._rows, rows);
        Interlocked.Add(ref m._roundTrips, furtherRoundTrips);
    });

    /// <summary>A call that is no statement of its own but a round trip (commit, rollback).</summary>
    internal static void CountRoundTrip() => ForEach(m => Interlocked.Increment(ref m._roundTrips));

    internal static void CountSessionOpened() => ForEach(m => Interlocked.Increment(ref m._sessions));

    /// <summary>The call waited this long for a session another caller held.</summary>
    internal static void CountWait(TimeSpan waited) => ForEach(m => Interlocked.Add(ref m._waitedTicks, waited.Ticks));

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _endedTicks, Stopwatch.GetElapsedTime(_started).Ticks, -1) != -1)
        {
            return;
        }

        if (ReferenceEquals(CurrentMeasure.Value, this))
        {
            CurrentMeasure.Value = Running(_parent);
        }
    }

    private bool Ended => Interlocked.Read(ref _endedTicks) >= 0;

    private static DbMeasure? Running(DbMeasure? measure)
    {
        while (measure is { Ended: true })
        {
            measure = measure._parent;
        }

        return measure;
    }

    private static void ForEach(Action<DbMeasure> count)
    {
        for (var measure = CurrentMeasure.Value; measure is not null; measure = measure._parent)
        {
            if (!measure.Ended)
            {
                count(measure);
            }
        }
    }
}
