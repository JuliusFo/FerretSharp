using System.Diagnostics;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// WP-101: a dictionary read of the explorer on a path gone silent (VPN) did not end – its cancel is a break the path
/// swallows, and ODP.NET waits for the answer to it until TCP gives up. Past its limit and the grace after the cancel, the
/// explorer gives the session up and runs the read once more on a new session. The limits pass on a fake clock; the path
/// and the sessions are real.
/// </summary>
public sealed class SilentPathExplorerTests(OracleContainerFixture oracle)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_dictionary_read_on_a_silent_path_gives_its_session_up_and_runs_again_on_a_new_one()
    {
        var (profile, password) = oracle.RequireProfile();
        var address = (HostPortAddress)profile.Address;
        await using var proxy = new BreakProxy(address.Host, address.Port, UrgentData.Lost);
        var throughProxy = profile with { Address = address with { Host = "127.0.0.1", Port = proxy.Port } };
        var connector = new OracleDatabaseConnector();
        var time = new CountingTimeProvider();
        var first = await connector.OpenAsync(throughProxy, password, "Silent explorer", Ct);
        await using var explorer = new ExplorerSession(first, token => connector.OpenAsync(throughProxy, password, "Silent explorer", token), time)
        {
            Limited = true, // as once connected
        };
        var givenUp = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        explorer.GivenUp += byLimit => givenUp.TrySetResult(byLimit);

        proxy.Silent = true;
        var reading = Task.Run(() => explorer.Schema.GetTablesAsync("SYS", Ct), Ct);
        await Wait.UntilAsync(() => time.Timers == 1, "the read's limit");
        await Wait.UntilAsync(() => proxy.Holds, "the statement on the silent path"); // cancelled before it, the read ended at once
        time.Advance(SessionWaits.ExplorerCallLimit);
        await Wait.UntilAsync(() => time.Timers == 2, "the grace after the cancel");
        Assert.False(reading.IsCompleted); // the break went nowhere

        var watch = Stopwatch.StartNew();
        time.Advance(SessionWaits.CancelGrace);
        Assert.True(await givenUp.Task.WaitAsync(Limit, Ct)); // by the limit, not by the caller
        proxy.Silent = false; // the path is back: the new session opens

        var tables = await reading.WaitAsync(Limit, Ct);
        TestContext.Current.TestOutputHelper?.WriteLine($"answered on the new session {watch.ElapsedMilliseconds} ms after giving up");

        Assert.NotEmpty(tables);
        Assert.Equal(1, explorer.Replaced);
        Assert.NotSame(first, explorer.Current);
    }
}
