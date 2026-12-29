using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// Review 3.83.0, A5: a cancelled read whose break the path swallows holds the session, and every call behind it waits. The
/// session says since when, so the window can offer to give it up; a cancel the database answers leaves no trace.
/// </summary>
public sealed class SilentPathReadTests(OracleContainerFixture oracle)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancel_that_stays_unanswered_marks_the_session_until_it_is_given_up(bool silent)
    {
        var (profile, password) = oracle.RequireProfile();
        var address = (HostPortAddress)profile.Address;
        await using var proxy = new BreakProxy(address.Host, address.Port, UrgentData.Lost);
        var throughProxy = profile with { Address = address with { Host = "127.0.0.1", Port = proxy.Port } };
        await using var session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(throughProxy, password), new SessionContext("FerretSharp", "Silent read"), Ct);
        using var cancel = new CancellationTokenSource();
        proxy.Silent = silent;
        var counting = Task.Run(() => session.ExecuteReaderAsync(
            "SELECT COUNT(*) FROM all_objects a CROSS JOIN all_objects b CROSS JOIN all_objects c", [], (reader, ct) => reader.ReadAsync(ct), cancel.Token), Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.Null(session.CancelUnansweredSince);

        await cancel.CancelAsync();
        if (!silent)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting.WaitAsync(Limit, Ct));
            Assert.Null(session.CancelUnansweredSince);
            await session.PingAsync(Ct);
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(counting.IsCompleted);
        Assert.InRange(DateTimeOffset.UtcNow - session.CancelUnansweredSince!.Value, TimeSpan.FromSeconds(1), Limit);

        var closing = Task.Run(async () => await session.DisposeAsync(), Ct); // "Disconnect session"
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting.WaitAsync(Limit, Ct));
        proxy.Silent = false;
        await closing.WaitAsync(Limit, Ct);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A3: in a locked session (Prod by default) the first round trip of a first page is the rollback of the
    /// snapshot before. No cancel reaches it, and nothing said that the session hangs: "Disconnect session" was never offered.
    /// </summary>
    [Fact]
    public async Task A_cancel_during_the_rollback_of_a_locked_session_marks_it_too()
    {
        var (profile, password) = oracle.RequireProfile();
        var address = (HostPortAddress)profile.Address;
        await using var proxy = new BreakProxy(address.Host, address.Port, UrgentData.Lost);
        var throughProxy = profile with { Address = address with { Host = "127.0.0.1", Port = proxy.Port } };
        await using var session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(throughProxy, password), new SessionContext("FerretSharp", "Silent rollback"), Ct);
        await session.UseReadOnlySnapshotsAsync(Ct);
        using var cancel = new CancellationTokenSource();
        proxy.Silent = true;
        var refreshing = Task.Run(() => session.RefreshSnapshotAsync(cancel.Token), Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.False(refreshing.IsCompleted);

        await cancel.CancelAsync();

        Assert.NotNull(session.CancelUnansweredSince);
        var closing = Task.Run(async () => await session.DisposeAsync(), Ct); // "Disconnect session"
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refreshing.WaitAsync(Limit, Ct));
        proxy.Silent = false;
        await closing.WaitAsync(Limit, Ct);
    }
}
