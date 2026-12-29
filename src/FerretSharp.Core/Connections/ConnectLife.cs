namespace FerretSharp.Core.Connections;

/// <summary>
/// One connect of a connection, from the first session to the last – or to a gap longer than <see cref="LongestGap"/>: until when the database is known to have answered. Whoever
/// keeps something read in it can tell later how long the connection was gone – when the loss is noticed says little: after a
/// night asleep that is in the morning (code review of R35).
/// </summary>
/// <param name="connected">When it connected: the first answer.</param>
public sealed class ConnectLife(DateTimeOffset connected)
{
    /// <summary>
    /// A connection silent for this long was gone (decision of the user, R35, LB3): what was read before does not count any more,
    /// also when it answers again.
    /// </summary>
    public static readonly TimeSpan LongestGap = TimeSpan.FromHours(1);

    private long _answered = connected.UtcTicks;

    /// <summary>
    /// The last answer to the keep-alive, or the connect itself. Statements do not count here: a session in use is not pinged,
    /// but the explorer session rests again within a round or two. With the keep-alive off it stays at the connect.
    /// </summary>
    public DateTimeOffset AnsweredAt => new(Interlocked.Read(ref _answered), TimeSpan.Zero);

    /// <summary>
    /// Not after a <see cref="LongestGap"/>: a session opened in the morning, in place of one gone silent over night, answers
    /// before the loss of the others is noticed – yesterday's last answer stays the last.
    /// </summary>
    /// <returns>Whether it counted.</returns>
    internal bool Answered(DateTimeOffset at)
    {
        if (at - AnsweredAt >= LongestGap)
        {
            return false;
        }

        Interlocked.Exchange(ref _answered, at.UtcTicks);
        return true;
    }
}
