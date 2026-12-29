using System.Runtime.ExceptionServices;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Connections;

/// <summary>
/// A session of the connection for reads of the committed state that must neither see a workspace's uncommitted work nor wait
/// behind its statements (WP-44, ADR 0047: the data diff). Only the read path
/// leaves it (<see cref="IDataAccess"/>). Opened on the first read through <see cref="SessionOpening"/>, closed after
/// <see cref="IdleTimeout"/> without a read and when the connection closes; pinged by the keep-alive like the others while
/// open. On a read-only profile it runs in read-only snapshots like a locked workspace. A session found lost is dropped, the
/// next read opens a new one; the connection counts as lost only if its explorer session is gone too. A read that does not
/// answer its cancel within <see cref="SessionWaits.CancelGrace"/> gives the session up as well: it holds nothing to lose, and
/// every later read waited behind it (review 3.83.0, A5).
/// </summary>
/// <param name="time">The clock of the idle timeout and the limits on opening (tests); the system's if null.</param>
/// <param name="action">ACTION of the session in <c>V$SESSION</c>: <see cref="Action"/>, the agents' <see cref="AgentAction"/>.</param>
/// <param name="readOnlySnapshots">
/// Always in read-only snapshots, whatever the profile says (the agents' session, WP-99 M2: a further guard that costs
/// nothing a reader would miss); otherwise only on a read-only profile.
/// </param>
public sealed class ReadSession(
    ConnectionManager connections, IDatabaseConnector connector, TimeProvider? time = null, string action = ReadSession.Action, bool readOnlySnapshots = false)
{
    /// <summary>ACTION of the session in <c>V$SESSION</c>.</summary>
    public const string Action = "Reads";

    /// <summary>ACTION of the agents' session (WP-99 M2) in <c>V$SESSION</c>.</summary>
    public const string AgentAction = "Agent";

    /// <summary>ACTION of the session watched tabs read on (WP-109) in <c>V$SESSION</c>.</summary>
    public const string WatchAction = "Watch";

    /// <summary>ACTION of the session the data quality check reads on (WP-43) in <c>V$SESSION</c>.</summary>
    public const string CheckAction = "Check";

    /// <summary>The session closes after this long without a read: a diff is read now and then, not all day.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private ConnectionProfile? _profile;
    private Func<Task<bool>>? _lineGone;
    private Lease? _current;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private int _holds;

    /// <summary>
    /// One session with what belongs to it alone (R13 B3): how it opens, the reads on it, its idle timer. Counted for the read
    /// session as a whole, a read still waiting for a session given up kept the next one from ever closing (review 3.83.0, A14).
    /// </summary>
    private sealed class Lease
    {
        private readonly CancellationTokenSource _opening = new(); // not disposed: an open still running holds its token

        public Lease(Func<CancellationToken, Task<IDatabaseConnection>> open) =>
            Session = Task.Run(() => open(_opening.Token), CancellationToken.None);

        public Task<IDatabaseConnection> Session { get; }

        /// <summary>It did not open: the next read opens another.</summary>
        public bool Failed => Session is { IsFaulted: true } or { IsCanceled: true };

        /// <summary>Reads running on it, also one whose caller was let go.</summary>
        public int Reads { get; set; }

        /// <summary>The last hold ended while reads ran: it closes after them, not under them (review WP-109, 5).</summary>
        public bool CloseAfterReads { get; set; }

        public ITimer? Idle { get; set; }

        /// <summary>
        /// Given up because a read left behind did not answer its cancel. That read held the session's gate, so every other one on
        /// it only waited: it may run on the next session (code review R13, 5).
        /// </summary>
        public bool GivenUp { get; set; }

        /// <summary>
        /// Closes it off the calling thread (ODP.NET closes synchronously and blocks on a silent line). Still opening, no further
        /// login is tried and the reads waiting for it end.
        /// </summary>
        public Task CloseAsync() => Task.Run(async () =>
        {
            await _opening.CancelAsync();
            await WorkspaceSessions.CloseAsync(Session);
        }, CancellationToken.None);
    }

    /// <summary>
    /// <c>V$DATABASE</c> could not be read (WP-78): the current SCN is mapped from the time until the connection is opened again
    /// – one failing statement per connection, not one per start point.
    /// </summary>
    private bool _noExactScn;

    /// <summary>Whether a session is open or opening (tests, diagnostics).</summary>
    internal bool HasSession
    {
        get
        {
            lock (_lock)
            {
                return _current is { Failed: false };
            }
        }
    }

    /// <summary>The last session did not open: the next read tries again, with as many logins (deep review 3.86.0 connection-sessions, A1).</summary>
    public bool OpenFailed
    {
        get
        {
            lock (_lock)
            {
                return _current is { Failed: true };
            }
        }
    }

    /// <summary>
    /// Keep-alive: pings the session if one is open and idle. One found gone is dropped – it holds nothing to lose, the next read
    /// opens another – and its error returned; other failures are left to the next read. One that does not answer the cancel is given up as
    /// under a read (deep review 3.86.0 connection-sessions, A2).
    /// </summary>
    internal async Task<DatabaseException?> PingIfIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken)
    {
        Lease? lease;
        lock (_lock)
        {
            lease = _current;
        }

        if (lease?.Session is not { IsCompletedSuccessfully: true } session)
        {
            return null;
        }

        var ping = Task.Run(() => session.Result.PingIfIdleAsync(idleFor, cancellationToken), CancellationToken.None);
        try
        {
            try
            {
                await ping.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await ping.WaitAsync(SessionWaits.CancelGrace, _time); // a loss told now is one, too
            }

            return null;
        }
        catch (DatabaseException ex) when (ex.IsConnectionLost)
        {
            DropLost(lease);
            return ex;
        }
        catch (TimeoutException) when (!ping.IsCompleted)
        {
            GiveUp(lease, ping);
            return null;
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException or TimeoutException)
        {
            return null; // cancelled, closed meanwhile or another error: not a lost session
        }
    }

    /// <summary>
    /// The session is gone. A read that only waited behind the one that found out runs once on the next session: it ended as
    /// "cancelled", without a word, and its block stayed empty (review of fix-backlog-core).
    /// </summary>
    /// <returns>Whether this call is the first to find out.</returns>
    private bool DropLost(Lease lease)
    {
        bool found;
        lock (_lock)
        {
            (found, lease.GivenUp) = (!lease.GivenUp, true);
        }

        Drop(lease);
        return found;
    }

    /// <summary>The connection is open: reads may open a session of <paramref name="profile"/>.</summary>
    /// <param name="lineGone">
    /// Asked when this session was lost: whether the whole connection is. Null: it counts as lost with this session (tests).
    /// </param>
    internal void Attach(ConnectionProfile profile, Func<Task<bool>>? lineGone = null)
    {
        lock (_lock)
        {
            _profile = profile;
            _lineGone = lineGone;
            _noExactScn = false;
        }
    }

    /// <summary>
    /// The read path of the committed state as it is now (watched tabs, WP-109): every call a read of its own on this session –
    /// for a watched tab what a workspace's data access is for the other tabs.
    /// </summary>
    public IDataAccess Current => new ReadSessionData(this, null);

    /// <summary>
    /// A read runs on the session now (an export, a count, another watched tab's round): a watch round waits instead of
    /// queueing behind it – its time limit would give up the session under that read (review WP-109, N1).
    /// </summary>
    public bool IsBusy
    {
        get
        {
            lock (_lock)
            {
                return _current is { Reads: > 0 };
            }
        }
    }

    /// <summary>
    /// Someone keeps using the session (a watched tab, WP-109): the session closes when the last hold ends, not only after
    /// <see cref="IdleTimeout"/>. Disposing the hold twice ends it once.
    /// </summary>
    public IDisposable Hold()
    {
        lock (_lock)
        {
            _holds++;
            if (_current is { } current)
            {
                current.CloseAfterReads = false;
            }
        }

        return new SessionHold(this);
    }

    private void Release()
    {
        lock (_lock)
        {
            if (--_holds > 0)
            {
                return;
            }

            if (_current is { Reads: > 0 } busy)
            {
                busy.CloseAfterReads = true; // an export of all rows, a count of the watched tab
                return;
            }
        }

        Reset();
    }

    private sealed class SessionHold(ReadSession reads) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                reads.Release();
            }
        }
    }

    /// <summary>
    /// The read path as it was at <paramref name="scn"/> (time travel, WP-78): every call a read of its own on this session, each
    /// table <c>AS OF SCN</c> – for a time travel tab what a workspace's data access is for the other tabs.
    /// </summary>
    public IDataAccess AsOf(long scn) => new ReadSessionData(this, scn);

    /// <summary>
    /// The database's current SCN, the start of a data diff (WP-44): exactly from <c>V$DATABASE</c> where the right is there,
    /// otherwise mapped from the time – a few seconds back (decision of the user, 2026-11-09). Without the right that is
    /// learned once per connection.
    /// </summary>
    public Task<DatabasePoint> CurrentPointAsync(CancellationToken cancellationToken) => ReadAsync(async (data, ct) =>
    {
        bool exact;
        lock (_lock)
        {
            exact = !_noExactScn;
        }

        if (exact)
        {
            try
            {
                return await data.CurrentPointAsync(exact: true, ct);
            }
            catch (DatabaseException ex) when (ex.IsAny(OracleErrorCodes.MissingRights))
            {
                lock (_lock)
                {
                    _noExactScn = true;
                }
            }
        }

        return await data.CurrentPointAsync(exact: false, ct);
    }, cancellationToken);

    /// <summary>
    /// "Disconnect session" of a diff or time travel tab whose read hangs (review 3.70.0, A1): the session leaves at once and
    /// closes in the background, reads on it end, the next read opens a new one. A workspace's session is never touched.
    /// </summary>
    public void Reset()
    {
        Lease? given;
        lock (_lock)
        {
            given = Take();
        }

        _ = given?.CloseAsync();
    }

    /// <summary>The connection closes: the session too; reads still running end with a cancel.</summary>
    internal Task DetachAsync()
    {
        Lease? given;
        lock (_lock)
        {
            _profile = null;
            given = Take();
        }

        return given?.CloseAsync() ?? Task.CompletedTask;
    }

    /// <summary>
    /// Runs <paramref name="read"/> on the session's read path, opening the session first if there is none (or the last one
    /// failed to open). Runs off the calling thread: opening and reading block on ODP.NET's synchronous parts.
    /// </summary>
    /// <exception cref="RefusedException">The connection is not open.</exception>
    /// <exception cref="DatabaseException">
    /// Opening or reading failed. A lost session is dropped; <see cref="DatabaseException.IsConnectionLost"/> only if the whole
    /// connection is gone. Never read again by itself: an export would write its rows twice.
    /// </exception>
    public Task<T> ReadAsync<T>(Func<IDataAccess, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return ReadOnSessionAsync((connection, ct) => read(connection.Data, ct), cancellationToken);
    }

    /// <summary>
    /// Like <see cref="ReadAsync{T}"/>, in a new snapshot first if the session runs in read-only snapshots – always (the agents'
    /// session, WP-99 M2) or on a read-only profile (a watched tab on Prod, WP-109): a count or a later page reads the database
    /// as it is now, not as of an earlier call – the snapshot stayed until the session closed after five idle minutes (review
    /// WP-99 M2), and a watched tab would never see a change. A first page and a free query start one themselves.
    /// </summary>
    public Task<T> ReadInNewSnapshotAsync<T>(Func<IDataAccess, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return ReadInNewSnapshotOnSessionAsync((connection, ct) => read(connection.Data, ct), cancellationToken);
    }

    private Task<T> ReadInNewSnapshotOnSessionAsync<T>(Func<IDatabaseConnection, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        bool snapshots;
        lock (_lock)
        {
            snapshots = readOnlySnapshots || _profile?.ReadOnly == true; // as the session was opened (OpenAsync)
        }

        return ReadOnSessionAsync(async (connection, ct) =>
        {
            if (snapshots)
            {
                await connection.UseReadOnlySnapshotsAsync(ct); // restarts the snapshot of a locked session
            }

            return await read(connection, ct);
        }, cancellationToken);
    }

    /// <summary>
    /// The data dictionary on this session (WP-43): a check reads it beside its scans, not on the explorer session, whose limit ends a
    /// slow call. As it is now, like <see cref="ReadInNewSnapshotAsync"/>: in the snapshot of the scan before, the dictionary of a
    /// read-only profile was as old as that scan (measured; review WP-43, 2).
    /// </summary>
    public Task<T> ReadSchemaAsync<T>(Func<Schema.ISchemaReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return ReadInNewSnapshotOnSessionAsync((connection, ct) => read(connection.Schema, ct), cancellationToken);
    }

    /// <summary>
    /// The server's load on this session (WP-99 M4, <see cref="AgentDiagnostics"/>): the V$ views, not the database's rows, so no
    /// new snapshot is needed.
    /// </summary>
    internal Task<T> ReadServerLoadAsync<T>(Func<ServerLoad.IServerLoadReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return ReadOnSessionAsync((connection, ct) => read(connection.ServerLoad, ct), cancellationToken);
    }

    /// <summary>
    /// One agent read at a time on this session (review 3.75.0, A10): the agents of a connection share it, and the session's own
    /// gate lets them wait one behind the other anyway. A read given up on while it holds the turn leaves the session at once
    /// (<see cref="Reset"/>, WP-99 M2: a read hanging over a silent VPN would hold every later call); one given up on while it
    /// waits leaves the running read of another agent alone.
    /// </summary>
    internal async Task<T> ReadInTurnAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        await _turn.WaitAsync(cancellationToken);
        try
        {
            return await read(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Reset();
            throw;
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task<T> ReadOnSessionAsync<T>(Func<IDatabaseConnection, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadOnceAsync(read, first: true, cancellationToken);
        }
        catch (WaitedBehindHangException)
        {
            // Ended without its own doing, the tab stayed empty and said nothing (code review R13, 5). Once: a line that hangs
            // again ends it.
            return await ReadOnceAsync(read, first: false, cancellationToken);
        }
    }

    /// <summary>The session did not open: no call ran.</summary>
    private sealed class NotOpenedException(DatabaseException error) : Exception(error.Message, error)
    {
        public DatabaseException Error => error;
    }

    /// <summary>The session went under a read that only waited there, given up for another one.</summary>
    private sealed class WaitedBehindHangException(Exception inner) : OperationCanceledException(inner.Message, inner);

    /// <param name="first">Not run again yet: a loss another call found out about is no error of this one.</param>
    private async Task<T> ReadOnceAsync<T>(Func<IDatabaseConnection, CancellationToken, Task<T>> read, bool first, CancellationToken cancellationToken)
    {
        Lease lease;
        Func<Task<bool>>? lineGone;
        lock (_lock)
        {
            lineGone = _lineGone;
            var profile = _profile ?? throw new RefusedException(ConnectionText.ReadSessionNotConnected);
            if (_current is null or { Failed: true })
            {
                // Read-only profile (Prod by default): Oracle itself rejects DML in this session, as in a locked workspace.
                _current = new Lease(token => OwnSession.OpenAsync(connector, connections, profile, action, _time, readOnlySnapshots || profile.ReadOnly, token));
            }

            lease = _current;
            lease.Reads++;
            lease.Idle?.Dispose();
            lease.Idle = null;
        }

        var reading = Task.Run(async () =>
        {
            try
            {
                IDatabaseConnection connection;
                try
                {
                    connection = await lease.Session.WaitAsync(cancellationToken);
                }
                catch (DatabaseException ex)
                {
                    throw new NotOpenedException(ex);
                }

                return await read(connection, cancellationToken);
            }
            finally
            {
                Ended(lease);
            }
        }, CancellationToken.None);
        try
        {
            // A read that does not react to the cancel (silent VPN; ODP.NET may also block synchronously) is left behind, as a
            // workspace's is (review 3.70.0, A1).
            return await reading.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !reading.IsCompleted)
        {
            _ = GiveUpUnlessAnsweredAsync(lease, reading);
            throw;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && MayRunAgain(lease))
        {
            throw new WaitedBehindHangException(ex);
        }
        catch (NotOpenedException ex)
        {
            // The network does not answer a new session: a loss like one under a read, if the explorer session does not answer either.
            if (ReconnectPolicy.IsUnreachable(ex.Error) && (lineGone is null || await lineGone()))
            {
                throw new DatabaseException(ex.Error.Message, ex.Error.ErrorCode, ex.Error) { IsConnectionLost = true };
            }

            ExceptionDispatchInfo.Throw(ex.Error);
            throw; // never reached
        }
        catch (DatabaseException ex) when (ex.IsConnectionLost)
        {
            // Another read or the keep-alive found out first, and this one came to the dead session before it was closed.
            if (!DropLost(lease) && first && MayRunAgain(lease))
            {
                throw new WaitedBehindHangException(ex);
            }

            if (lineGone is null || await lineGone())
            {
                throw;
            }

            // Only this session: said as lost, the banner offered to reconnect and threw away transactions that are alive.
            throw new DatabaseException(ex.Message, ex.ErrorCode, ex)
            {
                IsConnectionLost = false,
                Statement = ex.Statement,
                SessionHistory = ex.SessionHistory,
            };
        }
    }

    /// <summary>Not once the connection closed: the read ends with it.</summary>
    private bool MayRunAgain(Lease lease)
    {
        lock (_lock)
        {
            return lease.GivenUp && _profile is not null;
        }
    }

    /// <summary>
    /// A read left behind by its cancel holds the session (its gate): one the database answers in time ends, otherwise the
    /// session is given up. A read that only waited behind another one ends with the cancel and gives up nothing.
    /// </summary>
    private async Task GiveUpUnlessAnsweredAsync(Lease lease, Task reading)
    {
        try
        {
            await reading.WaitAsync(SessionWaits.CancelGrace, _time);
        }
        catch (TimeoutException) when (!reading.IsCompleted)
        {
            GiveUp(lease, reading);
        }
        catch (Exception)
        {
            // It ended; its caller has been told already.
        }
    }

    /// <summary>The session does not answer: the next read opens another, what is <paramref name="left"/> behind is observed.</summary>
    private void GiveUp(Lease lease, Task left)
    {
        lock (_lock)
        {
            lease.GivenUp = true;
        }

        Drop(lease);
        _ = left.ContinueWith(ended => _ = ended.Exception, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Ended(Lease lease)
    {
        lock (_lock)
        {
            if (--lease.Reads > 0 || !ReferenceEquals(_current, lease))
            {
                return;
            }

            if (!lease.CloseAfterReads)
            {
                lease.Idle = _time.CreateTimer(_ => CloseIfIdle(lease), null, IdleTimeout, Timeout.InfiniteTimeSpan);
                return;
            }

            Take();
        }

        _ = lease.CloseAsync();
    }

    private void CloseIfIdle(Lease lease)
    {
        lock (_lock)
        {
            if (lease.Reads > 0 || !ReferenceEquals(_current, lease))
            {
                return;
            }

            Take();
        }

        _ = lease.CloseAsync();
    }

    private void Drop(Lease lease)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_current, lease))
            {
                return;
            }

            Take();
        }

        _ = lease.CloseAsync();
    }

    /// <summary>Removes the session (under the lock); the caller closes it.</summary>
    private Lease? Take()
    {
        var lease = _current;
        _current = null;
        lease?.Idle?.Dispose();
        return lease;
    }
}
