using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Connections;

/// <summary>An open database session used for browsing (one per workspace from WP-05 on).</summary>
public interface IDatabaseConnection : IAsyncDisposable
{
    string ServerVersion { get; }

    /// <summary>
    /// Tells this session from all others in <c>V$SESSION</c> (<c>CLIENT_INFO</c>, WP-52, ADR 0027); null if the session has
    /// none (stand-ins in tests).
    /// </summary>
    string? SessionTag { get; }

    /// <summary>The measured action whose call holds the session now (WP-86: a tab says it waits for the C# model); null if none.</summary>
    DbAction? HeldFor => null;

    /// <summary>
    /// Since when a cancelled call still holds the session (review 3.83.0, A5): past <see cref="SessionWaits.CancelGrace"/> the
    /// path is silent, and only giving up the session lets the calls behind it go. Null if none does.
    /// </summary>
    DateTimeOffset? CancelUnansweredSince => null;

    ISchemaReader Schema { get; }

    IDataAccess Data { get; }

    /// <summary>The server's load and its statements (WP-75); read on a session of its own, never a workspace's.</summary>
    ServerLoad.IServerLoadReader ServerLoad { get; }

    /// <summary>Updates ACTION in <c>V$SESSION</c>, e.g. after the workspace was renamed.</summary>
    Task SetActionAsync(string action, CancellationToken cancellationToken);

    /// <summary>
    /// Keep-alive round trip if the session has been idle for at least <paramref name="idleFor"/>; a busy or closed
    /// session is skipped. False if it did not ping.
    /// </summary>
    /// <exception cref="DatabaseException">The ping failed, e.g. with <see cref="DatabaseException.IsConnectionLost"/>.</exception>
    Task<bool> PingIfIdleAsync(TimeSpan idleFor, CancellationToken cancellationToken);

    TransactionInfo Transaction { get; }

    /// <summary>Writing in this session's transaction (v2); refused by Oracle on a locked session.</summary>
    IDataEditor Editor { get; }

    /// <summary>
    /// Locks the session for a read-only profile: it runs in <c>SET TRANSACTION READ ONLY</c> from now on, so Oracle
    /// rejects DML. Every new query (first page) starts a new snapshot.
    /// </summary>
    Task UseReadOnlySnapshotsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Unlocks the session (WP-10): ends the read-only transaction, writing becomes possible. Locking again needs the
    /// writing transaction to be committed or rolled back first.
    /// </summary>
    Task StopReadOnlySnapshotsAsync(CancellationToken cancellationToken);

    /// <summary>Locked by <see cref="UseReadOnlySnapshotsAsync"/>: Oracle rejects any DML.</summary>
    bool UsesReadOnlySnapshots { get; }
}

public interface IDatabaseConnector
{
    /// <param name="action">Shown as ACTION in <c>V$SESSION</c>, e.g. the workspace name.</param>
    Task<IDatabaseConnection> OpenAsync(ConnectionProfile profile, string password, string action, CancellationToken cancellationToken);
}
