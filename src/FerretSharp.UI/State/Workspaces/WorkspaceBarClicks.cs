namespace FerretSharp.UI.State;

/// <summary>
/// What the first click of a double click in the workspace bar met (WP-121). Showing or closing something moves the bar, and
/// the second click lands on whatever stands there now: a double click on a connection's folded name closed one of its
/// workspaces through the × that came under the mouse (review WP-121).
/// </summary>
public sealed class WorkspaceBarClicks
{
    private ConnectionScope? _connection;
    private Guid? _chip;

    /// <summary>A first click on a chip, or on something else of a connection (its name, a ×).</summary>
    public void First(ConnectionScope connection, Guid? chip = null) => (_connection, _chip) = (connection, chip);

    /// <summary>Both clicks met this chip: it is renamed.</summary>
    public bool IsDoubleClickOn(Guid chip) => _chip == chip;

    /// <summary>
    /// The second click may close a workspace too, as it always did in the bar of one connection – not with several side by
    /// side, and not if the first one was about another connection.
    /// </summary>
    public bool MayCloseAgain(ConnectionScope connection, bool amongConnections) => !amongConnections && _connection == connection;
}
