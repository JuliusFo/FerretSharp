using System.Diagnostics;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// R11 A16 (review 3.75.0 write path, WI3): COMMIT and ROLLBACK run through <see cref="OracleTransaction"/>, not as commands
/// like the savepoints – whose synchronous counterparts had frozen the window over a silent VPN. Measured on a path that goes
/// silent (<see cref="BreakProxy.Silent"/>), ODP.NET's calls did not return for 15 s – the round trip runs before they
/// return. On a pool thread (<c>OracleSession.OffCaller</c>) the call returns at once, and giving the session up
/// (as "Disconnect session" does) returns at once too. Every step runs on the pool with a limit, so a block shows as a
/// failure instead of holding the run.
/// </summary>
public sealed class SilentPathTransactionTests(OracleContainerFixture oracle)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Far below what a blocked thread waits on a silent path (the TCP timeout, minutes).</summary>
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Commit_and_rollback_on_a_silent_path_hold_no_thread_and_giving_the_session_up_frees_the_caller(bool commit)
    {
        await using (var setup = new OracleConnection(oracle.RequireConnectionString()))
        {
            await setup.OpenAsync(Ct);
            await using var create = setup.CreateCommand();
            create.CommandText = "CREATE TABLE IF NOT EXISTS SILENT_PATH (N NUMBER)";
            await create.ExecuteNonQueryAsync(Ct);
        }

        var address = (HostPortAddress)oracle.RequireProfile().Profile.Address;
        await using var proxy = new BreakProxy(address.Host, address.Port, UrgentData.Lost);
        var session = await OpenAsync(proxy);
        await session.BeginTransactionAsync(Ct);
        await session.ExecuteNonQueryAsync("INSERT INTO SILENT_PATH VALUES (1)", [], Ct);

        proxy.Silent = true;
        var (ending, returned) = await Task.Run(() =>
        {
            var watch = Stopwatch.StartNew();
            var task = commit ? session.CommitAsync(CancellationToken.None) : session.RollbackAsync(CancellationToken.None);
            return (task, watch.Elapsed);
        }, Ct).WaitAsync(Limit, Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        var waiting = !ending.IsCompleted;

        var given = Stopwatch.StartNew();
        await Task.Run(async () => await session.DisposeAsync(), Ct).WaitAsync(Limit, Ct);
        var givenUp = given.Elapsed;
        var outcome = await Record.ExceptionAsync(() => ending.WaitAsync(Limit, Ct));
        var ended = given.Elapsed;
        proxy.Silent = false;

        var measured =
            $"{(commit ? "COMMIT" : "ROLLBACK")}: returned after {returned.TotalMilliseconds:F0} ms, waiting {waiting}; given up in " +
            $"{givenUp.TotalMilliseconds:F0} ms, ended after {ended.TotalMilliseconds:F0} ms with {outcome?.GetType().Name ?? "success"}";
        TestContext.Current.TestOutputHelper?.WriteLine(measured); // R11: returned after 0-3 ms, given up in 10 s (DisposeWait)

        Assert.True(returned < AtOnce, $"returned after {returned}");
        Assert.True(waiting);
        Assert.True(givenUp < TimeSpan.FromSeconds(10) + AtOnce, $"given up in {givenUp}"); // OracleSession.DisposeWait, then in the background
        Assert.IsNotType<TimeoutException>(outcome);
    }

    private async Task<OracleSession> OpenAsync(BreakProxy proxy)
    {
        var (profile, password) = oracle.RequireProfile();
        var throughProxy = profile with { Address = (HostPortAddress)profile.Address with { Host = "127.0.0.1", Port = proxy.Port } };
        var builder = new OracleConnectionStringBuilder(OracleConnectionStringFactory.Create(throughProxy, password));
        return await OracleSession.OpenAsync(builder.ConnectionString, new SessionContext("FerretSharp", "Silent path test"), Ct);
    }
}
