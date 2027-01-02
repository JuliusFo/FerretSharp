using System.Globalization;

namespace FerretSharp.Core.Connections;

/// <summary>
/// When reconnecting by itself (<see cref="Settings.AppSettings.AutoReconnect"/>) tries again: while the network or the
/// database is away – the VPN after sleep, a restarting instance –, with growing pauses for up to <see cref="GiveUpAfter"/>.
/// Never after a refused login: another wrong password counts towards <c>FAILED_LOGIN_ATTEMPTS</c> and can lock the account.
/// </summary>
public static class ReconnectPolicy
{
    /// <summary>The pauses before the second, third … attempt; after the last one <see cref="LaterPause"/>.</summary>
    public static readonly IReadOnlyList<TimeSpan> Pauses = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    public static readonly TimeSpan LaterPause = TimeSpan.FromMinutes(1);

    /// <summary>No attempt starts later than this after the connection was lost, or after the computer woke up since.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(10);

    /// <summary>Errors that say the database is not reachable or not open yet; everything else ends the attempts.</summary>
    private static readonly HashSet<string> Unavailable =
    [
        "ORA-01033", // initialization or shutdown in progress
        "ORA-01034", // not available
        "ORA-01089", // immediate shutdown in progress
        "ORA-01090", // shutdown in progress
    ];

    /// <summary>
    /// The pause before attempt <paramref name="attempt"/> + 1, after <paramref name="sinceLost"/> since the loss; null to give up.
    /// </summary>
    /// <param name="attempt">Attempts made so far (at least one).</param>
    public static TimeSpan? PauseAfter(int attempt, TimeSpan sinceLost)
    {
        var pause = attempt <= Pauses.Count ? Pauses[Math.Max(attempt, 1) - 1] : LaterPause;
        return sinceLost + pause <= GiveUpAfter ? pause : null;
    }

    /// <summary>The attempt failed in a way another one may fix: the network, the listener or the instance is away.</summary>
    public static bool IsWorthRetrying(ConnectionError? error) =>
        error is not null && (error.TimedOut || IsNetworkError(error.ErrorCode));

    /// <summary>The network, the listener or the instance is away (<paramref name="code"/> e.g. <c>ORA-12570</c>); never a refused login.</summary>
    public static bool IsNetworkError(string? code) =>
        code is not null && (DatabaseException.IsConnectionLostCode(code) || Unavailable.Contains(code) || IsOfNetworkLayer(code) && !Authentication.Contains(int.Parse(code.AsSpan(4), CultureInfo.InvariantCulture)));

    /// <summary>
    /// Nothing answered in time, or the network, the listener or the instance is away – also if only new sessions fail and the connection
    /// itself is not lost (<see cref="DatabaseException.IsConnectionLost"/>). Whoever reads one thing after the other stops then: each further
    /// one waited 43 s for a session of its own.
    /// </summary>
    public static bool IsUnreachable(DatabaseException error) =>
        error is SessionOpenTimeoutException or { IsConnectionLost: true } or { InnerException: SessionOpenTimeoutException } || IsNetworkError(error?.ErrorCode);

    /// <summary>
    /// Within the TNS range or among the driver's own errors, but no matter of the network: native authentication and encryption refused (review 3.83.0, A18) –
    /// tried again they fail the same way, the server load every 30 s. Proposal (not confirmed) – which codes; from the messages of
    /// Oracle and the driver, not measured.
    /// </summary>
    private static readonly HashSet<int> Authentication =
    [
        12631, // username retrieval failed
        12638, // credential retrieval failed
        12649, 12650, // no common encryption or data integrity algorithm
        12660, // encryption or crypto-checksumming parameters incompatible
        50109, 50127, // configuration of a login token, credentials of the wallet
        50210, 50211, // Kerberos handshake failed
        50215, // invalid status of native authentication
    ];

    /// <summary>
    /// ORA-12150 … ORA-12699: TNS and network (no listener, host unreachable, connect timeout, service not registered yet).
    /// ORA-50000 … ORA-50999: the managed driver's own errors – a refused port is ORA-50201 "Failed to connect to server or failed
    /// to parse connect string" (seen with the database stopped; the connect string had worked before), a timeout ORA-50000.
    /// Logins are refused with ORA-01017 and its kin. A timeout may hide a refusal the server answers too late: the database
    /// counts that login all the same. The texts of all of them may name server, port or a path, also of those that are no matter of the
    /// network (<see cref="Authentication"/>): an agent gets the code only (code review R37, 6).
    /// </summary>
    public static bool IsOfNetworkLayer(string? code) =>
        code is not null && code.StartsWith("ORA-", StringComparison.Ordinal) && int.TryParse(code.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number is >= 12150 and <= 12699 or >= 50000 and <= 50999;
}
