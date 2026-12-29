using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

public sealed class ReconnectPolicyTests
{
    [Fact]
    public void Pauses_grow_and_then_stay_at_a_minute()
    {
        var pauses = Enumerable.Range(1, 5).Select(attempt => ReconnectPolicy.PauseAfter(attempt, TimeSpan.Zero)).ToList();

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)], pauses);
    }

    [Fact]
    public void No_attempt_starts_later_than_ten_minutes_after_the_loss()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), ReconnectPolicy.PauseAfter(9, TimeSpan.FromMinutes(9)));
        Assert.Null(ReconnectPolicy.PauseAfter(10, TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData("ORA-12170")] // connect timeout
    [InlineData("ORA-12541")] // no listener
    [InlineData("ORA-12543")] // destination host unreachable
    [InlineData("ORA-12514")] // service not registered yet (instance starting)
    [InlineData("ORA-03113")] // lost while logging in
    [InlineData("ORA-01033")] // initialization in progress
    [InlineData("ORA-50000")] // ODP.NET: connection request timed out
    [InlineData("ORA-50201")] // ODP.NET: failed to connect to server (port refused, database stopped)
    public void Tries_again_while_network_or_database_are_away(string code) =>
        Assert.True(ReconnectPolicy.IsWorthRetrying(new ConnectionError("away", code)));

    [Fact]
    public void Tries_again_after_an_open_that_hit_its_limit() =>
        Assert.True(ReconnectPolicy.IsWorthRetrying(new ConnectionError("did not open", null) { TimedOut = true }));

    /// <summary>Another wrong password counts towards FAILED_LOGIN_ATTEMPTS and can lock the account.</summary>
    [Theory]
    [InlineData("ORA-01017")] // invalid username/password
    [InlineData("ORA-28000")] // account locked
    [InlineData("ORA-28001")] // password expired
    [InlineData("ORA-01045")] // no CREATE SESSION
    [InlineData("ORA-12899")] // not TNS, whatever it is
    [InlineData("ORA-50109")] // the driver's own, but a login token (deep review 3.86.0 connection-sessions, A20)
    [InlineData("ORA-50210")] // Kerberos
    [InlineData("ORA-50215")] // native authentication
    [InlineData(null)] // no password saved, bad configuration, anything else
    public void Stops_on_everything_else(string? code) =>
        Assert.False(ReconnectPolicy.IsWorthRetrying(new ConnectionError("refused", code)));

    /// <summary>
    /// Code review R37, third pass: with a workspace still answering nothing is lost, but a loop over tabs, tables or schemas waited 43 s for each –
    /// it stopped only at a loss.
    /// </summary>
    [Fact]
    public void A_session_that_did_not_open_is_unreachable_without_being_a_loss()
    {
        var timeout = new SessionOpenTimeoutException(SessionOpening.AttemptLimits, null);
        Assert.True(ReconnectPolicy.IsUnreachable(new DatabaseException(timeout.Message, null, timeout) { IsConnectionLost = false }));
        Assert.True(ReconnectPolicy.IsUnreachable(new DatabaseException("no listener", "ORA-12541") { IsConnectionLost = false }));
        Assert.True(ReconnectPolicy.IsUnreachable(new DatabaseException("gone") { IsConnectionLost = true }));
        Assert.False(ReconnectPolicy.IsUnreachable(new DatabaseException("no such table", "ORA-00942")));
    }
}
