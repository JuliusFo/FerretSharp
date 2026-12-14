using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Connections;

/// <summary>
/// A session of the connection for reads of the committed state that must neither see a workspace's uncommitted work nor wait
/// behind its statements (WP-44, ADR 0047: the data diff; meant for the relationship check of WP-43 too). Only the read path
/// leaves it (<see cref="IDataAccess"/>). Opened on the first read through <see cref="SessionOpening"/>, closed after
/// <see cref="IdleTimeout"/> without a read and when the connection closes; pinged by the keep-alive like the others while
/// open. On a read-only profile it runs in read-only snapshots like a locked workspace. A session found lost is dropped, the
/// next read opens a new one – never by itself: a refused login counts towards <c>FAILED_LOGIN_ATTEMPTS</c>.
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

    /// <summary>The session closes after this long without a read: a diff is read now and then, not all day.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private ConnectionProfile? _profile;
    private CancellationTokenSource _lifetime = new();
    private Task<IDatabaseConnection>? _session;
    private int _reads;
    private ITimer? _idle;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private int _holds;
    private bool _closeAfterReads;

    /// <summary>
    /// Why the database refused to log in (review of WP-44): no further attempt until the connection is opened again – a
    /// comparison of twelve tables tried twelve logins, and every refused one counts towards <c>FAILED_LOGIN_ATTEMPTS</c>.
    /// </summary>
    private string? _refused;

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
                return _session is { IsFaulted: false, IsCanceled: false };
            }
        }
    }

    /// <summary>The open session for the keep-alive; null while none is open.</summary>
    internal IDatabaseConnection? Open
    {
        get
        {
            lock (_lock)
            {
                return _session is { IsCompletedSuccessfully: true } session ? session.Result : null;
            }
        }
    }

    /// <summary>The connection is open: reads may open a session of <paramref name="profile"/>.</summary>
    internal void Attach(ConnectionProfile profile)
    {
        lock (_lock)
        {
            _profile = profile;
            _lifetime = new CancellationTokenSource();
            _refused = null;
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
                return _reads > 0;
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
            _closeAfterReads = false;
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

            if (_reads > 0)
            {
                // A read still runs (an export of all rows, a count of the watched tab): the session closes after it, not
                // under it (review WP-109, 5).
                _closeAfterReads = true;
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
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            session = TakeSession();
        }

        if (session is not null)
        {
            _ = CloseAsync(session);
        }
    }

    /// <summary>The connection closes: the session too; reads still running end with a cancel.</summary>
    internal Task DetachAsync()
    {
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            _lifetime.Cancel(); // not disposed: an open still running holds its token
            _profile = null;
            session = TakeSession();
        }

        return session is null ? Task.CompletedTask : CloseAsync(session);
    }

    /// <summary>
    /// Runs <paramref name="read"/> on the session's read path, opening the session first if there is none (or the last one
    /// failed to open). Runs off the calling thread: opening and reading block on ODP.NET's synchronous parts.
    /// </summary>
    /// <exception cref="RefusedException">The connection is not open, or the database refused to log in before.</exception>
    /// <exception cref="DatabaseException">Opening or reading failed; a lost session is dropped.</exception>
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

            return await read(connection.Data, ct);
        }, cancellationToken);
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
        Task<IDatabaseConnection> session;
        lock (_lock)
        {
            var profile = _profile ?? throw new RefusedException(ConnectionText.ReadSessionNotConnected);
            if (_refused is { } refused)
            {
                throw new RefusedException(TextFormat.Format(ConnectionText.ReadSessionRefused, refused));
            }

            if (_session is null or { IsFaulted: true } or { IsCanceled: true })
            {
                var token = _lifetime.Token;
                _session = Task.Run(() => OpenAsync(profile, token), CancellationToken.None);
            }

            session = _session;
            _reads++;
            _idle?.Dispose();
            _idle = null;
        }

        try
        {
            // A read that does not react to the cancel (silent VPN; ODP.NET may also block synchronously) is left behind, as a
            // workspace's is (review 3.70.0, A1).
            return await Task.Run(async () =>
            {
                var connection = await session.WaitAsync(cancellationToken);
                return await read(connection, cancellationToken);
            }, CancellationToken.None).WaitAsync(cancellationToken);
        }
        catch (DatabaseException ex) when (ex.IsConnectionLost)
        {
            Drop(session);
            throw;
        }
        finally
        {
            var close = false;
            lock (_lock)
            {
                _reads--;
                if (_reads == 0 && ReferenceEquals(_session, session))
                {
                    if (_closeAfterReads)
                    {
                        _closeAfterReads = false;
                        TakeSession();
                        close = true;
                    }
                    else
                    {
                        _idle = _time.CreateTimer(_ => CloseIfIdle(session), null, IdleTimeout, Timeout.InfiniteTimeSpan);
                    }
                }
            }

            if (close)
            {
                _ = CloseAsync(session);
            }
        }
    }

    private void CloseIfIdle(Task<IDatabaseConnection> session)
    {
        lock (_lock)
        {
            if (_reads > 0 || !ReferenceEquals(_session, session))
            {
                return;
            }

            TakeSession();
        }

        _ = CloseAsync(session);
    }

    private void Drop(Task<IDatabaseConnection> session)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            TakeSession();
        }

        _ = CloseAsync(session);
    }

    /// <summary>Removes the session (under the lock); the caller closes it.</summary>
    private Task<IDatabaseConnection>? TakeSession()
    {
        var session = _session;
        _session = null;
        _idle?.Dispose();
        _idle = null;
        return session;
    }

    /// <summary>Closes off the calling thread: ODP.NET closes synchronously and blocks on a silent line.</summary>
    private static Task CloseAsync(Task<IDatabaseConnection> session) =>
        Task.Run(() => WorkspaceSessions.CloseAsync(session), CancellationToken.None);

    private async Task<IDatabaseConnection> OpenAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        try
        {
            // Read-only profile (Prod by default): Oracle itself rejects DML in this session, as in a locked workspace.
            return await OwnSession.OpenAsync(connector, connections, profile, action, _time, readOnlySnapshots || profile.ReadOnly, cancellationToken);
        }
        catch (DatabaseException ex) when (ex is not SessionOpenTimeoutException && !ReconnectPolicy.IsNetworkError(ex.ErrorCode))
        {
            lock (_lock)
            {
                if (_profile == profile)
                {
                    _refused = ex.Display;
                }
            }

            throw;
        }
    }
}
