using FerretSharp.Core.Compare;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The connection's explorer session (WP-101, ADR 0067): the data dictionary, sources, plans – everything the schema reads.
/// Over a VPN that went silent a call there never returned: neither the cancel nor a timeout reaches the server, and the
/// session's gate lets its caller go only when the session closes. Each call therefore runs under
/// <see cref="SessionWaits.ExplorerCallLimit"/>; a call cancelled (by its caller or the limit) that does not answer within
/// <see cref="SessionWaits.CancelGrace"/> gives the session up, without asking – it holds no transaction, nothing is lost.
/// The next call opens a new one; opening is the check whether the network still answers: if it does not, the call fails as a
/// lost connection (the banner, reconnecting). A call that ran into the limit is tried once more on the new session, a
/// cancelled one is not.
/// </summary>
/// <param name="first">The session opened by connecting.</param>
/// <param name="open">Opens another explorer session (attempts with limits, <see cref="SessionOpening"/>).</param>
public sealed class ExplorerSession(IDatabaseConnection first, Func<CancellationToken, Task<IDatabaseConnection>> open, TimeProvider time)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _opening = new(1, 1);
    private IDatabaseConnection? _current = first;
    private int _generation;
    private bool _disposed;

    /// <summary>The session calls go to now; null while one given up has not been replaced yet (the next call opens one).</summary>
    public IDatabaseConnection? Current => Volatile.Read(ref _current);

    /// <summary>How often a session was given up; tests and the log tell a replaced session by it.</summary>
    public int Replaced => Volatile.Read(ref _generation);

    /// <summary>Raised on the thread pool when a session was given up; the argument says whether a limit (not a cancel) did it.</summary>
    public event Action<bool>? GivenUp;

    /// <summary>The schema reads, each through <see cref="RunAsync"/>.</summary>
    public ISchemaReader Schema => _schema ??= new Reader(this);

    private Reader? _schema;

    /// <summary>
    /// Runs <paramref name="call"/> on the current session (opened first if one was given up).
    /// </summary>
    /// <param name="limit">How long the call may run; null for one the user started and can cancel (source search).</param>
    /// <exception cref="DatabaseException">
    /// The call ran past its limit twice, or no new session opens (<see cref="DatabaseException.IsConnectionLost"/>).
    /// </exception>
    public async Task<T> RunAsync<T>(Func<ISchemaReader, CancellationToken, Task<T>> call, TimeSpan? limit, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = await SessionAsync(cancellationToken);
            using var timeLimit = limit is { } span ? new CancellationTokenSource(span, time) : new CancellationTokenSource();
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
            var running = call(session.Schema, both.Token);
            try
            {
                return await running.WaitAsync(both.Token);
            }
            catch (Exception) when (both.IsCancellationRequested || !ReferenceEquals(Current, session))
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
                GiveUp(session, running, byLimit: !cancellationToken.IsCancellationRequested);
            }
            catch (Exception ex)
            {
                ended = ex; // the database answered the cancel, or the session closed under the call
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (attempt == 1 && !ReferenceEquals(Current, session))
            {
                continue; // given up, here or by another call: once more on a new session
            }

            // Answered after the limit (slow, not lost) or given up twice: say so instead of the driver's "cancelled".
            throw ended is null or OperationCanceledException or DatabaseException { ErrorCode: "ORA-01013" }
                ? TookTooLong(limit)
                : ended;
        }
    }

    private static DatabaseException TookTooLong(TimeSpan? limit) =>
        new(TextFormat.Format(ConnectionText.ExplorerNoAnswer, ((int)(limit ?? SessionWaits.ExplorerCallLimit).TotalSeconds).ToString(System.Globalization.CultureInfo.CurrentCulture)));

    /// <summary>The current session, or a new one if it was given up (one open at a time; the others wait for it).</summary>
    private async Task<IDatabaseConnection> SessionAsync(CancellationToken cancellationToken)
    {
        if (Current is { } current)
        {
            return current;
        }

        await _opening.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Current is { } opened)
            {
                return opened;
            }

            IDatabaseConnection session;
            try
            {
                session = await open(cancellationToken);
            }
            catch (DatabaseException ex) when (ex is not MissingPasswordException && ex.ErrorCode != ConnectionManager.WrongPasswordCode)
            {
                // The network does not answer a new session either: the connection is lost (banner, reconnecting).
                throw new DatabaseException(ex.Message, ex.ErrorCode, ex) { IsConnectionLost = true };
            }

            if (_disposed)
            {
                await session.DisposeAsync();
                throw new ObjectDisposedException(nameof(ExplorerSession));
            }

            Volatile.Write(ref _current, session);
            return session;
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
    private void GiveUp(IDatabaseConnection session, Task running, bool byLimit)
    {
        _ = running.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // nobody waits for it any more
        if (Interlocked.CompareExchange(ref _current, null, session) != session)
        {
            return; // another call gave it up already
        }

        Interlocked.Increment(ref _generation);
        _ = Task.Run(async () => await session.DisposeAsync());
        GivenUp?.Invoke(byLimit);
    }

    public async ValueTask DisposeAsync()
    {
        await _opening.WaitAsync();
        try
        {
            _disposed = true;
            if (Interlocked.Exchange(ref _current, null) is { } session)
            {
                await session.DisposeAsync();
            }
        }
        finally
        {
            _opening.Release();
        }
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
