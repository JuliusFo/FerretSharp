using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Workspaces;

/// <summary>
/// The database sessions of the open workspaces (R2, out of <see cref="WorkspaceManager"/>): one per workspace, opened
/// on first use, locked in a read-only transaction on read-only profiles unless the workspace was unlocked (WP-10).
/// Thread-safe; the manager calls the synchronous members while it holds its own lock (always in that order), so opening
/// a session and closing its workspace cannot cross.
/// </summary>
/// <param name="time">The clock of the limits on opening a session (<see cref="SessionOpening"/>).</param>
internal sealed class WorkspaceSessions(ConnectionManager connections, IDatabaseConnector connector, TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Task<IDatabaseConnection>> _sessions = [];
    private readonly HashSet<Guid> _unlocked = [];
    private ConnectionProfile? _profile;
    private CancellationTokenSource _lifetime = new();

    /// <summary>Sessions open for <paramref name="profile"/> from now on; attached to it already (a session opened ahead), nothing changes.</summary>
    public void Attach(ConnectionProfile profile)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_profile, profile))
            {
                return; // WP-86: the session opened ahead keeps its lifetime, so detaching still cancels its opening
            }

            _profile = profile;
            _lifetime = new CancellationTokenSource();
        }
    }

    /// <summary>Attached to exactly this profile (the one a session was opened ahead for, WP-86).</summary>
    public bool IsAttachedTo(ConnectionProfile? profile)
    {
        lock (_lock)
        {
            return profile is not null && ReferenceEquals(_profile, profile);
        }
    }

    /// <summary>
    /// A session opened ahead (WP-86) that nobody may ever wait for: its failure is seen here, not by the finalizer; the next
    /// <see cref="GetOrOpen"/> opens a new one.
    /// </summary>
    public static async Task ObserveAsync(Task<IDatabaseConnection> session)
    {
        try
        {
            await session;
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // the tab that needs it opens a new one and reports what fails then
        }
    }

    /// <summary>Forgets every session and unlock; the sessions are returned to be closed by the caller.</summary>
    public IReadOnlyList<Task<IDatabaseConnection>> Detach()
    {
        lock (_lock)
        {
            _lifetime.Cancel(); // not disposed: sessions still opening hold its token
            var sessions = _sessions.Values.ToList();
            _sessions.Clear();
            _unlocked.Clear();
            _profile = null;
            return sessions;
        }
    }

    /// <summary>The workspace's session; opened (in the background) if there is none or the last attempt failed.</summary>
    public Task<IDatabaseConnection> GetOrOpen(Guid workspaceId, string action)
    {
        lock (_lock)
        {
            var profile = _profile ?? throw new WorkspaceClosedException();
            if (!_sessions.TryGetValue(workspaceId, out var session) || session.IsFaulted || session.IsCanceled)
            {
                var token = _lifetime.Token;
                session = Task.Run(() => OpenAsync(profile, workspaceId, action, token), CancellationToken.None);
                _sessions[workspaceId] = session;
            }

            return session;
        }
    }

    /// <summary>The session, if one was opened or is opening.</summary>
    public Task<IDatabaseConnection>? Find(Guid workspaceId)
    {
        lock (_lock)
        {
            return _sessions.GetValueOrDefault(workspaceId);
        }
    }

    /// <summary>The workspace is closed: its session leaves the pool (closed by the caller), the unlock ends.</summary>
    public Task<IDatabaseConnection>? Remove(Guid workspaceId)
    {
        lock (_lock)
        {
            _unlocked.Remove(workspaceId); // reopened later, it starts locked again
            _sessions.Remove(workspaceId, out var session);
            return session;
        }
    }

    /// <summary>The session is given up (it hangs): it leaves the pool (closed by the caller); the unlock stays for the next one.</summary>
    public Task<IDatabaseConnection>? Drop(Guid workspaceId)
    {
        lock (_lock)
        {
            _sessions.Remove(workspaceId, out var session);
            return session;
        }
    }

    /// <summary>Sessions that are open (for the keep-alive); those still opening or failed are left out.</summary>
    public IReadOnlyList<IDatabaseConnection> Open()
    {
        lock (_lock)
        {
            return _sessions.Values.Where(s => s.IsCompletedSuccessfully).Select(s => s.Result).ToList();
        }
    }

    /// <summary>The open session's connection; null while it is not open (yet).</summary>
    public IDatabaseConnection? Connection(Guid workspaceId)
    {
        lock (_lock)
        {
            return _sessions.GetValueOrDefault(workspaceId) is { IsCompletedSuccessfully: true } session ? session.Result : null;
        }
    }

    public bool IsWritable(Guid workspaceId)
    {
        lock (_lock)
        {
            return _profile is { } profile && (!profile.ReadOnly || _unlocked.Contains(workspaceId));
        }
    }

    public bool IsUnlocked(Guid workspaceId)
    {
        lock (_lock)
        {
            return _profile is { ReadOnly: true } && _unlocked.Contains(workspaceId);
        }
    }

    /// <summary>Marks the workspace unlocked; false if the profile is not read-only or it already was.</summary>
    public bool MarkUnlocked(Guid workspaceId)
    {
        lock (_lock)
        {
            return _profile is { ReadOnly: true } && _unlocked.Add(workspaceId);
        }
    }

    /// <summary>
    /// Unlocking failed: locked again. "Disconnect session" meanwhile may have opened another session, which saw the workspace
    /// unlocked and has no read-only transaction – shown locked, Oracle would not have refused a write there (review 3.83.0,
    /// A12). That one leaves the pool; the caller closes it. Null if the session is protected, or there is none.
    /// </summary>
    public Task<IDatabaseConnection>? LockAfterFailedUnlock(Guid workspaceId)
    {
        lock (_lock)
        {
            _unlocked.Remove(workspaceId);
            if (!_sessions.TryGetValue(workspaceId, out var session) || session is { IsCompletedSuccessfully: true, Result.UsesReadOnlySnapshots: true })
            {
                return null;
            }

            _sessions.Remove(workspaceId);
            return session;
        }
    }

    /// <summary>
    /// Locks an unlocked workspace again: its session goes back into a read-only transaction. A writing transaction must
    /// be committed or rolled back first. A session that cannot be locked again is dropped – the next one starts locked.
    /// </summary>
    public async Task LockAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        Task<IDatabaseConnection>? session;
        lock (_lock)
        {
            if (!_unlocked.Contains(workspaceId))
            {
                return;
            }

            session = _sessions.GetValueOrDefault(workspaceId);
            if (session is { IsCompletedSuccessfully: true } && session.Result.Transaction.Mode == TransactionMode.ReadWrite)
            {
                throw new RefusedException(WorkspaceText.CommitOrDiscardBeforeLock);
            }

            _unlocked.Remove(workspaceId);
        }

        if (session is null)
        {
            return;
        }

        try
        {
            var connection = await session;
            await connection.UseReadOnlySnapshotsAsync(cancellationToken);
        }
        catch (RefusedException)
        {
            // A statement of another tab began writing after the check above: the session keeps its transaction, so the
            // workspace stays unlocked (R4a: it showed locked while its session could still write).
            lock (_lock)
            {
                _unlocked.Add(workspaceId);
            }

            throw;
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException)
        {
            lock (_lock)
            {
                if (_sessions.GetValueOrDefault(workspaceId) == session)
                {
                    _sessions.Remove(workspaceId);
                }
            }

            _ = CloseAsync(session);
            throw;
        }
    }

    /// <summary>Sets ACTION of the session (after renaming the workspace); nothing if it never opened or was closed.</summary>
    public static async Task SetActionAsync(Task<IDatabaseConnection> session, string action)
    {
        try
        {
            var connection = await session;
            await connection.SetActionAsync(action, CancellationToken.None);
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException)
        {
            // The session failed to open or was closed meanwhile; a new one picks up the current name.
        }
    }

    public static async Task CloseAsync(Task<IDatabaseConnection> session)
    {
        try
        {
            var connection = await session;
            await connection.DisposeAsync();
        }
        catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Never opened, or already gone: nothing to close – never stop closing the others (review 3.31.0, ST-9).
        }
    }

    /// <summary>Read-only profile (Prod by default): Oracle itself rejects DML in the session, until the workspace is unlocked.</summary>
    private Task<IDatabaseConnection> OpenAsync(ConnectionProfile profile, Guid workspaceId, string action, CancellationToken cancellationToken) =>
        OwnSession.OpenAsync(connector, connections, profile, action, time, profile.ReadOnly && !IsUnlocked(workspaceId), cancellationToken);
}
