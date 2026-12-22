namespace FerretSharp.Core.Connections;

/// <summary>
/// How long the app waits on a session before it gives the session up or offers to (WP-101). Over a VPN that went silent no
/// cancel and no command timeout ends a call: ODP.NET's break goes over the same connection and is swallowed there, and the
/// session's gate lets its caller go only when the session closes (<c>SessionGate</c>). The waits decide when giving up the
/// session is done or offered; only <see cref="ExplorerCallLimit"/> ends a call by itself – the explorer session holds
/// nothing to lose. Values: proposal (not confirmed), fixed on purpose
/// (no setting – too short a wait costs only a button the user need not press).
/// </summary>
public static class SessionWaits
{
    /// <summary>
    /// A cancel the database has not answered after this was swallowed: the explorer session is replaced
    /// (<see cref="ExplorerSession"/>), a workspace's session offers "Disconnect session".
    /// </summary>
    public static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A write, commit, rollback or statement on a workspace's session that has run this long counts as stuck: the status bar
    /// and the leave dialog offer "Disconnect session" (review 3.40.0, A2).
    /// </summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Locking a session right after its login (<c>SET TRANSACTION READ ONLY</c>, one round trip) may take this long; then the
    /// open failed like one past its attempts and the session is closed (review 3.83.0, A6).
    /// </summary>
    public static readonly TimeSpan LockLimit = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A call of the explorer session (data dictionary, source search) may run this long; then it is cancelled, and after
    /// <see cref="CancelGrace"/> without an answer the session is replaced. Generous: <c>ALL_TAB_COLS</c> of a large schema
    /// takes a few seconds over the VPN even when nothing is wrong.
    /// </summary>
    public static readonly TimeSpan ExplorerCallLimit = TimeSpan.FromSeconds(60);
}
