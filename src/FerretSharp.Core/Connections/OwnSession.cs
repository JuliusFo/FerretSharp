using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

/// <summary>No password is saved or entered for this run: ask for one, then try again.</summary>
public sealed class MissingPasswordException(ConnectionProfile profile)
    : DatabaseException(TextFormat.Format(ConnectionText.NoPasswordFor, profile.Name));

/// <summary>
/// The database refused this login before (<see cref="ConnectionManager.RequireLoginAllowed"/>): no login was tried. Carries the
/// refusal's code, so whoever tells a refused login from the network by it (<see cref="ReconnectPolicy"/>) sees the same.
/// </summary>
public sealed class LoginRefusedBeforeException(DatabaseException refusal)
    : DatabaseException(TextFormat.Format(ConnectionText.LoginRefusedBefore, refusal.Message), refusal.ErrorCode, refusal);

/// <summary>
/// Opens a session of its own beside the connection's main one – the read session (diff, time travel), a workspace's
/// session, the server load, the schema compare (review 3.70.0, B1: five copies that drifted apart). The open runs in
/// attempts (<see cref="SessionOpening"/>); a refused login is never tried again by it, nor by any other session to the
/// account (<see cref="ConnectionManager.RequireLoginAllowed"/>).
/// </summary>
public static class OwnSession
{
    /// <param name="readOnlySnapshots">A read-only profile (Prod by default): Oracle itself rejects DML in the session.</param>
    /// <param name="inTurn">
    /// Opened by itself on every connection in the same moment: one of an account goes ahead (<see cref="ConnectionManager.LogInInTurnAsync"/>).
    /// </param>
    /// <exception cref="MissingPasswordException">No password for the connection.</exception>
    /// <exception cref="LoginRefusedBeforeException">The login was refused before; no login was tried.</exception>
    /// <exception cref="DatabaseException">Refused, unreachable or every attempt past its limit (<see cref="SessionOpenTimeoutException"/>).</exception>
    public static async Task<IDatabaseConnection> OpenAsync(
        IDatabaseConnector connector,
        ConnectionManager connections,
        ConnectionProfile profile,
        string action,
        TimeProvider time,
        bool readOnlySnapshots,
        CancellationToken cancellationToken,
        bool inTurn = false)
    {
        (ConnectionProfile Profile, string Password) Current() => (profile, connections.GetPassword(profile.Id) ?? throw new MissingPasswordException(profile));
        Task<IDatabaseConnection> OpenWithAsync(ConnectionProfile to, string with) => SessionOpening.OpenAsync(
            (_, token) => LogInAsync(connector, connections, to, with, action, token), time, retrying: null, cancellationToken);

        IDatabaseConnection connection;
        string password;
        if (inTurn)
        {
            (connection, _, password) = await connections.LogInInTurnAsync(Current, OpenWithAsync, waiting: null, cancellationToken);
        }
        else
        {
            (_, password) = Current();
            connections.RequireLoginAllowed(profile, password);
            connection = await OpenWithAsync(profile, password);
        }

        connections.PasswordWorked(profile, password); // a password entered with "save" is saved once it worked (A11)
        if (!readOnlySnapshots)
        {
            return connection;
        }

        // Nobody but this method knows the session yet: a path that goes silent right after the login must not hold whoever waits
        // for the open – disconnecting and connecting again hung with it (review 3.83.0, A6).
        var locking = LockAsync();
        try
        {
            await locking.WaitAsync(SessionWaits.LockLimit, time, cancellationToken);
            return connection;
        }
        catch (TimeoutException)
        {
            Abandon(connection, locking); // also if it ended just now: the caller hears of the limit, never of a bare timeout
            throw new SessionOpenTimeoutException([SessionWaits.LockLimit], lastError: null);
        }
        catch
        {
            if (locking.IsCompleted)
            {
                await connection.DisposeAsync();
            }
            else
            {
                Abandon(connection, locking);
            }

            throw;
        }

        async Task LockAsync() => await connection.UseReadOnlySnapshotsAsync(cancellationToken); // a throw at once is its failure too
    }

    /// <summary>
    /// One login. What it is refused with is remembered here and not where the open ends: ODP.NET goes on with a login nobody waits for any
    /// more, and Oracle counts it towards <c>FAILED_LOGIN_ATTEMPTS</c> all the same – each view left early logged in once more (deep review
    /// 3.86.0 connection-sessions, A8).
    /// </summary>
    internal static async Task<IDatabaseConnection> LogInAsync(
        IDatabaseConnector connector, ConnectionManager connections, ConnectionProfile profile, string password, string action, CancellationToken cancellationToken)
    {
        try
        {
            return await connector.OpenAsync(profile, password, action, cancellationToken);
        }
        catch (DatabaseException ex)
        {
            connections.LoginRefused(profile, password, ex);
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a session opened for it alone and closes the session afterwards (R13 B2: the schema
    /// comparison, the check since the last visit, the connection test). Cancelling ends it at once, also on a path gone silent:
    /// <c>await using</c> alone closed the session only after the call that waited for exactly that (review 3.83.0, A4) – the
    /// work is left behind and the session closes in the background.
    /// </summary>
    public static async Task<T> UseAsync<T>(
        IDatabaseConnection connection, Func<IDatabaseConnection, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(work);
        Task<T>? running = null;
        try
        {
            running = work(connection, cancellationToken);
            return await running.WaitAsync(cancellationToken);
        }
        finally
        {
            if (running is { IsCompleted: false })
            {
                Abandon(connection, running);
            }
            else
            {
                await connection.DisposeAsync();
            }
        }
    }

    /// <summary>Closes a session whose work does not end, in the background; what comes of the work is observed.</summary>
    private static void Abandon(IDatabaseConnection connection, Task work)
    {
        _ = work.ContinueWith(ended => _ = ended.Exception, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _ = Task.Run(async () =>
        {
            try
            {
                await connection.DisposeAsync();
            }
            catch (Exception ex) when (ex is DatabaseException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // A session nobody uses; closing it is all that is left to try.
            }
        });
    }
}
