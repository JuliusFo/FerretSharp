using FerretSharp.Core.Compare;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The connection's explorer session (WP-101, ADR 0067): the data dictionary, sources, plans – everything the schema reads.
/// Over a VPN that went silent a call there never returned: neither the cancel nor a timeout reaches the server, and the
/// session's gate lets its caller go only when the session closes. Each dictionary call therefore runs under
/// <see cref="SessionWaits.ExplorerCallLimit"/> (once <see cref="Limited"/>); a call cancelled (by its caller or the limit)
/// that does not answer within <see cref="SessionWaits.CancelGrace"/> gives the session up, without asking – it holds no
/// transaction, nothing is lost. The next call opens a new one. A call that ran into the limit is tried once more on the new
/// session, also one that only waited behind the call that hung; a cancelled one is not. A new session that does not open
/// for a network error makes the connection lost (banner, reconnecting); a refused login is an error, and no call logs in
/// again (<see cref="ConnectionManager.RequireLoginAllowed"/>, asked by <see cref="OwnSession"/>).
/// </summary>
/// <param name="first">The session opened by connecting.</param>
/// <param name="open">Opens another explorer session (attempts with limits, <see cref="SessionOpening"/>).</param>
/// <param name="othersAnswer">
/// Asked when the network lets no new session open: whether another session of the connection still answers – then nothing is lost, only
/// new sessions fail (code review R37). Null: none does (tests).
/// </param>
public sealed class ExplorerSession(
    IDatabaseConnection first, Func<CancellationToken, Task<IDatabaseConnection>> open, TimeProvider time, Func<Task<bool>>? othersAnswer = null)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _opening = new(1, 1);

    /// <summary>Cancelled by <see cref="DisposeAsync"/>: an open or a wait for one ends at once (review WP-101, 1).</summary>
    private readonly CancellationTokenSource _lifetime = new();
    private Held? _current = new(first);
    private int _generation;
    private int _disposed;

    /// <summary>The session calls go to now; null while one given up has not been replaced yet (the next call opens one).</summary>
    public IDatabaseConnection? Current => Volatile.Read(ref _current)?.Session;

    /// <summary>
    /// No call runs on the session or waits for it: work in the background keeps nobody waiting (WP-120). Also when one given up was not
    /// replaced yet and none is opening: a look then opens the next one – left out, the check of the schema rested on that connection until
    /// somebody used the explorer (deep review 3.86.0 connection-sessions, A14).
    /// </summary>
    public bool IsIdle => Volatile.Read(ref _current) is { } held ? Volatile.Read(ref held.Calls) == 0 : !Disposed && _opening.CurrentCount > 0;

    /// <summary>
    /// Pings a session idle for at least <paramref name="idleFor"/>. One that does not answer the cancel within its grace is given up like
    /// under any other call – a ping left behind held the session, and each click waited its whole limit behind it (deep review 3.86.0
    /// connection-sessions, A2) –, and one given up is replaced: opening the next one tells whether the line is gone. So this may take longer
    /// than <paramref name="cancellationToken"/>; whoever has a limit stops waiting, and what it opens stays.
    /// </summary>
    /// <returns>Whether the database answered; false for a session in use, or once closed.</returns>
    /// <exception cref="DatabaseException">The ping failed, or no new session opens (<see cref="DatabaseException.IsConnectionLost"/> for a network error).</exception>
    public async Task<bool> PingIfIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _current) is { } held)
        {
            var ping = Task.Run(() => held.Session.PingIfIdleAsync(idleFor, cancellationToken), CancellationToken.None);
            try
            {
                return await ping.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                try // what came of it, also if it ended just now: a loss told in that moment got lost
                {
                    return await ping.WaitAsync(SessionWaits.CancelGrace, time);
                }
                catch (TimeoutException) when (!ping.IsCompleted)
                {
                    GiveUp(held, ping, byLimit: true);
                }
            }
        }

        if (Disposed)
        {
            return false;
        }

        await SessionAsync(CancellationToken.None); // ends with the explorer session's life
        return true;
    }

    /// <summary>How often a session was given up; tests and the log tell a replaced session by it.</summary>
    public int Replaced => Volatile.Read(ref _generation);

    /// <summary>
    /// Dictionary calls run under <see cref="SessionWaits.ExplorerCallLimit"/>. Off while connecting (review WP-101, 10): a
    /// large schema may answer slowly but rightly there, and connecting has a cancel of its own.
    /// </summary>
    public bool Limited { get; set; }

    /// <summary>Raised on the caller's thread when a session was given up; the argument says whether a limit (not a cancel) did it.</summary>
    public event Action<bool>? GivenUp;

    /// <summary>The schema reads, each through <see cref="RunAsync"/>.</summary>
    public ISchemaReader Schema => _schema ??= new Reader(this);

    private Reader? _schema;

    private bool Disposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Runs <paramref name="call"/> on the current session (opened first if one was given up).
    /// </summary>
    /// <param name="limit">How long the call may run (if <see cref="Limited"/>); null for one the user started and can cancel.</param>
    /// <exception cref="DatabaseException">
    /// The call ran past its limit twice, or no new session opens (<see cref="DatabaseException.IsConnectionLost"/> for a
    /// network error).
    /// </exception>
    /// <exception cref="OperationCanceledException">Cancelled, or the explorer session was closed (disconnect).</exception>
    public async Task<T> RunAsync<T>(Func<ISchemaReader, CancellationToken, Task<T>> call, TimeSpan? limit, CancellationToken cancellationToken)
    {
        limit = Limited ? limit : null;
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var held = await SessionAsync(cancellationToken);
            using var timeLimit = limit is { } span ? new CancellationTokenSource(span, time) : new CancellationTokenSource();
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
            Interlocked.Increment(ref held.Calls);
            var counted = 1;
            void Uncount()
            {
                if (Interlocked.Exchange(ref counted, 0) == 1)
                {
                    Interlocked.Decrement(ref held.Calls);
                }
            }

            // On the thread pool: ODP.NET may block in the call itself on a silent line – then neither the limit nor the cancel was
            // looked at, and the session never given up.
            var token = both.Token;
            var running = Task.Run(() => call(held.Session.Schema, token), CancellationToken.None);
            _ = running.ContinueWith(_ => Uncount(), TaskScheduler.Default);
            try
            {
                var result = await running.WaitAsync(both.Token);
                Uncount(); // before the caller goes on: its call is over, and the session idle for who asks next (IsIdle)
                return result;
            }
            catch (Exception) when (both.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _current), held))
            {
                // Cancelled (by the caller or the limit), or its session was given up under it – it waited behind a call that
                // hung there. Either way the call gets its grace below.
            }

            Exception? ended = null;
            try
            {
                return await running.WaitAsync(SessionWaits.CancelGrace, time);
            }
            catch (TimeoutException) when (!running.IsCompleted)
            {
                GiveUp(held, running, byLimit: !cancellationToken.IsCancellationRequested);
            }
            catch (Exception ex)
            {
                ended = ex; // the database answered the cancel, or the session closed under the call
            }

            Uncount(); // ended or left behind: the check below counts only the others
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfClosed();
            if (ended is not null && attempt == 1 && ReferenceEquals(Volatile.Read(ref _current), held) && Volatile.Read(ref held.Calls) > 0)
            {
                // It ended at its limit while another call still runs on the session – it may have waited behind one that hangs
                // and is given up within its grace (review WP-101, 6): wait for that before telling it took too long.
                await WaitGivenUpAsync(held, cancellationToken);
                ThrowIfClosed();
            }

            if (attempt == 1 && !ReferenceEquals(Volatile.Read(ref _current), held))
            {
                continue; // given up, here or by another call: once more on a new session
            }

            // Answered after the limit (slow, not lost) or given up twice: say so instead of the driver's "cancelled".
            throw ended is null or OperationCanceledException or DatabaseException { ErrorCode: "ORA-01013" }
                ? TookTooLong(limit)
                : ended;
        }
    }

    private async Task WaitGivenUpAsync(Held held, CancellationToken cancellationToken)
    {
        try
        {
            await held.GivenUp.Task.WaitAsync(SessionWaits.CancelGrace, time, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Nothing was given up: the call itself was slow.
        }
    }

    private void ThrowIfClosed()
    {
        if (Disposed)
        {
            // Disconnected or reconnecting (review WP-101, 2): a cancel like the closed session's, not an error to show.
            throw new OperationCanceledException("The explorer session was closed.");
        }
    }

    private static DatabaseException TookTooLong(TimeSpan? limit) =>
        new(TextFormat.Format(ConnectionText.ExplorerNoAnswer, ((int)(limit ?? SessionWaits.ExplorerCallLimit).TotalSeconds).ToString(System.Globalization.CultureInfo.CurrentCulture)));

    /// <summary>The current session, or a new one if it was given up (one open at a time; the others wait for it).</summary>
    private async Task<Held> SessionAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _current) is { } current)
        {
            return current;
        }

        ThrowIfClosed();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await _opening.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfClosed();
            throw;
        }

        try
        {
            ThrowIfClosed();
            if (Volatile.Read(ref _current) is { } opened)
            {
                return opened;
            }

            IDatabaseConnection session;
            try
            {
                session = await open(linked.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ThrowIfClosed();
                throw;
            }
            catch (DatabaseException ex) when (ReconnectPolicy.IsUnreachable(ex))
            {
                // The network does not answer a new session either: the connection is lost (banner, reconnecting). A refused login
                // or a passing limit (too many sessions) is an error, not a loss (review WP-101, 7; second review, C). Nor while a workspace
                // still answers: said as lost, the banner called its transaction gone, and connecting again rolled it back.
                bool lost;
                try
                {
                    lost = othersAnswer is null || !await othersAnswer().WaitAsync(linked.Token);
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfClosed();
                    throw;
                }

                throw new DatabaseException(ex.Message, ex.ErrorCode, ex) { IsConnectionLost = lost };
            }

            var held = new Held(session);
            Interlocked.Exchange(ref _current, held);
            if (Disposed && Interlocked.CompareExchange(ref _current, null, held) == held)
            {
                await session.DisposeAsync(); // closed while it opened
                ThrowIfClosed();
            }

            return held;
        }
        finally
        {
            _opening.Release();
        }
    }

    /// <summary>
    /// The session no longer answers: calls go to a new one from now on. Closing it lets every caller still waiting on it go
    /// (<c>SessionGate</c>); it runs in the background, ODP.NET's close blocks over a silent VPN.
    /// </summary>
    private void GiveUp(Held held, Task running, bool byLimit)
    {
        _ = running.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // nobody waits for it any more
        if (Interlocked.CompareExchange(ref _current, null, held) != held)
        {
            return; // another call gave it up already, or the explorer was closed
        }

        Interlocked.Increment(ref _generation);
        held.GivenUp.TrySetResult();
        _ = Task.Run(async () => await held.Session.DisposeAsync());
        GivenUp?.Invoke(byLimit);
    }

    /// <summary>
    /// Closes the session at once, also while a new one opens (review WP-101, 1: disconnecting waited behind every opening).
    /// Calls still running end as cancelled.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifetime.CancelAsync();
        if (Interlocked.Exchange(ref _current, null) is { } held)
        {
            held.GivenUp.TrySetResult();
            await held.Session.DisposeAsync();
        }
    }

    /// <summary>A session in use, with the calls running on it and whether it was given up.</summary>
    private sealed class Held(IDatabaseConnection session)
    {
        public IDatabaseConnection Session { get; } = session;

        public int Calls;

        public TaskCompletionSource GivenUp { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Every schema read through <see cref="RunAsync"/>: dictionary reads under <see cref="SessionWaits.ExplorerCallLimit"/>,
    /// what the user started and can cancel (source search, plans, a schema snapshot) without a limit.
    /// </summary>
    private sealed class Reader(ExplorerSession owner) : ISchemaReader
    {
        private static readonly TimeSpan? Dictionary = SessionWaits.ExplorerCallLimit;

        private Task<T> Run<T>(Func<ISchemaReader, CancellationToken, Task<T>> call, CancellationToken ct, TimeSpan? limit) =>
            owner.RunAsync(call, limit, ct);

        private Task<T> Read<T>(Func<ISchemaReader, CancellationToken, Task<T>> call, CancellationToken ct) => Run(call, ct, Dictionary);

        public Task<IReadOnlyList<TableSummary>> GetTablesAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetTablesAsync(owner, t), cancellationToken);

        public Task<SynonymTargets> GetSynonymTargetsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSynonymTargetsAsync(owner, t), cancellationToken);

        public Task<IReadOnlyList<PlSqlObjectSummary>> GetPlSqlObjectsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetPlSqlObjectsAsync(owner, t), cancellationToken);

        public Task<IReadOnlyList<ObjectStamp>> GetObjectStampsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetObjectStampsAsync(owner, t), cancellationToken);

        public Task<PlSqlObjectInfo> GetPlSqlInfoAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetPlSqlInfoAsync(unit, t), cancellationToken);

        public Task<PlSqlSource> GetSourceAsync(PlSqlObjectSummary unit, PlSqlPart part, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSourceAsync(unit, part, t), cancellationToken);

        public Task<IReadOnlyList<PlSqlSubprogram>> GetSubprogramsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSubprogramsAsync(unit, t), cancellationToken);

        public Task<IReadOnlyList<string>> GetTriggerColumnsAsync(string owner, string trigger, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetTriggerColumnsAsync(owner, trigger, t), cancellationToken);

        public Task<IReadOnlyList<TableRef>> GetTableTriggersAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetTableTriggersAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetErrorsAsync(unit, t), cancellationToken);

        public Task<ObjectDependencies> GetDependenciesAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetDependenciesAsync(unit, t), cancellationToken);

        public Task<IReadOnlyList<SourceHit>> SearchSourceAsync(string owner, string text, int limit, CancellationToken cancellationToken) =>
            Run((r, t) => r.SearchSourceAsync(owner, text, limit, t), cancellationToken, limit: null);

        public Task<IReadOnlyList<ForeignKeyInfo>> GetForeignKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetForeignKeysAsync(owners, t), cancellationToken);

        public Task<IReadOnlyList<PrimaryKeyInfo>> GetPrimaryKeysAsync(IReadOnlyList<string> owners, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetPrimaryKeysAsync(owners, t), cancellationToken);

        public Task<IReadOnlyList<KeyNamedColumn>> GetKeyNamedColumnsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetKeyNamedColumnsAsync(owner, t), cancellationToken);

        public Task<Quality.SequenceFacts> GetSequencesAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSequencesAsync(owner, t), cancellationToken);

        public Task<IReadOnlyList<Quality.SequenceInfo>> GetSequenceNumbersAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSequenceNumbersAsync(owner, t), cancellationToken);

        public Task<TableDetails> GetDetailsAsync(TableSummary table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetDetailsAsync(table, t), cancellationToken);

        public Task<ObjectInfo> GetObjectInfoAsync(TableSummary table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetObjectInfoAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<ConstraintInfo>> GetConstraintsAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetConstraintsAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<IndexInfo>> GetIndexesAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetIndexesAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<ColumnStatistics>> GetColumnStatisticsAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetColumnStatisticsAsync(table, t), cancellationToken);

        public Task<SchemaNames> GetNamesElsewhereAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetNamesElsewhereAsync(table, t), cancellationToken);

        public Task<Tablespaces> GetTablespacesAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetTablespacesAsync(table, t), cancellationToken);

        public Task<ObjectDependencies> GetDependenciesAsync(TableSummary table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetDependenciesAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<SynonymInfo>> GetSynonymsAsync(TableRef target, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSynonymsAsync(target, t), cancellationToken);

        public Task<IReadOnlyList<SchemaSynonym>> GetSchemaSynonymsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSchemaSynonymsAsync(owner, t), cancellationToken);

        public Task<string?> GetNameTakenAsync(string owner, string name, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetNameTakenAsync(owner, name, t), cancellationToken);

        public Task<IReadOnlyList<ExistingName>> GetExistingAsync(IReadOnlyCollection<TableRef> names, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetExistingAsync(names, t), cancellationToken);

        public Task<IReadOnlyList<ObjectGrant>> GetGrantsAsync(TableRef target, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetGrantsAsync(target, t), cancellationToken);

        public Task<IReadOnlyList<SchemaObjectGrants>> GetSchemaGrantsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSchemaGrantsAsync(owner, t), cancellationToken);

        public Task<IReadOnlyList<string>> GetUserNamesAsync(CancellationToken cancellationToken) =>
            Read((r, t) => r.GetUserNamesAsync(t), cancellationToken);

        public Task<string> GetDdlAsync(TableSummary table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetDdlAsync(table, t), cancellationToken);

        public Task<IReadOnlyList<LockHolder>?> GetLockHoldersAsync(TableRef table, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetLockHoldersAsync(table, t), cancellationToken);

        public Task<SessionActivity?> GetSessionActivityAsync(string sessionTag, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetSessionActivityAsync(sessionTag, t), cancellationToken);

        public Task<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>> GetColumnsAsync(string owner, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetColumnsAsync(owner, t), cancellationToken);

        public Task<SchemaSnapshot> ReadSnapshotAsync(string owner, IProgress<string>? progress, CancellationToken cancellationToken) =>
            Run((r, t) => r.ReadSnapshotAsync(owner, progress, t), cancellationToken, limit: null);

        public Task<ExecutionPlan> ExplainAsync(QuerySpec query, CancellationToken cancellationToken) =>
            Run((r, t) => r.ExplainAsync(query, t), cancellationToken, limit: null);

        public Task<CursorInfo?> GetCursorAsync(string sql, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetCursorAsync(sql, t), cancellationToken);

        public Task<CursorInfo?> GetCursorByIdAsync(string sqlId, CancellationToken cancellationToken) =>
            Read((r, t) => r.GetCursorByIdAsync(sqlId, t), cancellationToken);
    }
}
