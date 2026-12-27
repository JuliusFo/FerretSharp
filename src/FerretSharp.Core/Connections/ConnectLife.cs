namespace FerretSharp.Core.Connections;

/// <summary>
/// One connect of a connection, from the first session to the last: until when the database is known to have answered. Whoever
/// keeps something read in it can tell later how long the connection was gone – when the loss is noticed says little: after a
/// night asleep that is in the morning (code review of R35).
/// </summary>
/// <param name="connected">When it connected: the first answer.</param>
public sealed class ConnectLife(DateTimeOffset connected)
{
    private long _answered = connected.UtcTicks;

    /// <summary>
    /// The last answer to the keep-alive, or the connect itself. Statements do not count here: a session in use is not pinged,
    /// but the explorer session rests again within a round or two. With the keep-alive off it stays at the connect.
    /// </summary>
    public DateTimeOffset AnsweredAt => new(Interlocked.Read(ref _answered), TimeSpan.Zero);

    internal void Answered(DateTimeOffset at) => Interlocked.Exchange(ref _answered, at.UtcTicks);
}
