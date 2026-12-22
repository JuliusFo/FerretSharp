using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.Core.Workspaces;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Connections;

public sealed class ConnectionKeepAliveTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly IDatabaseConnection _explorer = FakeDatabase.Connection();
    private readonly IDatabaseConnection _workspaceSession = Substitute.For<IDatabaseConnection>();
    private readonly FakeTimeProvider _time = new();
    private readonly WorkspaceManager _workspaces;
    private readonly ActiveConnection _active;
    private readonly AppSettingsService _settings;
    private readonly ConnectionKeepAlive _keepAlive;
    private readonly IDatabaseConnector _connector;
    private readonly ConnectionProfile _profile = TestProfiles.HostPort();
    private readonly List<DatabaseException> _lost = [];

    public ConnectionKeepAliveTests()
    {
        _connector = FakeDatabase.Connector(action => action == ActiveConnection.ExplorerAction ? _explorer : _workspaceSession);
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(_profile.Id, "pw");
        var connections = new ConnectionManager(Substitute.For<IConnectionStore>(), secrets);
        _workspaces = new WorkspaceManager(new InMemoryWorkspaceStore(), connections, _connector);
        _active = new ActiveConnection(connections, _connector, new RecentConnections(_folder.Combine("recent.json")), _workspaces, _time);
        _settings = new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), AppSettings.Default);
        var open = Substitute.For<IOpenConnections>();
        open.All.Returns([_active]);
        _keepAlive = new ConnectionKeepAlive(open, _settings, _time);
        _keepAlive.ConnectionLost += (_, error) => _lost.Add(error);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private int Pings => _explorer.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.PingIfIdleAsync));

    /// <summary>Connected, with the session of the active workspace opened (as after the first grid query).</summary>
    private async Task ConnectAsync()
    {
        await _active.ConnectAsync(_profile, Ct);
        await _workspaces.GetDataAsync(_workspaces.Active!.Id, Ct);
    }

    [Fact]
    public async Task Pings_the_explorer_and_the_open_workspace_sessions_when_idle()
    {
        await ConnectAsync();

        await _keepAlive.TickAsync();

        await _explorer.Received(1).PingIfIdleAsync(ConnectionKeepAlive.IdleFor, Arg.Any<CancellationToken>());
        await _workspaceSession.Received(1).PingIfIdleAsync(ConnectionKeepAlive.IdleFor, Arg.Any<CancellationToken>());
        Assert.Empty(_lost);
    }

    /// <summary>
    /// Review WP-101, 3: while the explorer session given up was not replaced yet (the next schema read opens one), the round
    /// pinged nothing – a workspace's session with an open transaction fell to <c>IDLE_TIME</c> unnoticed.
    /// </summary>
    [Fact]
    public async Task With_the_explorer_session_given_up_the_other_sessions_are_still_pinged()
    {
        await ConnectAsync();
        using var cancel = new CancellationTokenSource();
        var hanging = _active.Explorer!.RunAsync((_, _) => new TaskCompletionSource<int>().Task, null, cancel.Token);
        await cancel.CancelAsync();
        await Wait.UntilAsync(() =>
        {
            _time.Advance(SessionWaits.CancelGrace);
            return _active.Explorer.Current is null;
        }, "the explorer session given up");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);

        await _keepAlive.TickAsync();

        await _explorer.DidNotReceive().PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        await _workspaceSession.Received(1).PingIfIdleAsync(ConnectionKeepAlive.IdleFor, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Timer_pings_every_interval()
    {
        await ConnectAsync();
        _keepAlive.Start();

        _time.Advance(ConnectionKeepAlive.Interval - TimeSpan.FromSeconds(1));
        await _explorer.DidNotReceive().PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());

        _time.Advance(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => Pings == 1, "the first ping");
        await Wait.UntilAsync(() =>
        {
            _time.Advance(ConnectionKeepAlive.Interval); // again if the first round had not quite ended
            return Pings >= 2;
        }, "the next round");
    }

    [Fact]
    public async Task Lost_session_is_reported()
    {
        await ConnectAsync();
        var gone = new DatabaseException("Verbindung beendet", "ORA-03135");
        _workspaceSession.PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Throws(gone);

        await _keepAlive.TickAsync();

        Assert.Same(gone, Assert.Single(_lost));
    }

    [Fact]
    public async Task Other_failures_are_not_reported_and_do_not_stop_the_round()
    {
        await ConnectAsync();
        _explorer.PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Throws(new DatabaseException("Zeitüberschreitung", "ORA-01013"));

        await _keepAlive.TickAsync();

        Assert.Empty(_lost);
        await _workspaceSession.Received(1).PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Review 3.40.0, A4: the timeout only cancelled the ping. One whose cancel the VPN swallowed hung the round – and no
    /// other connection was pinged until TCP gave up.
    /// </summary>
    [Fact]
    public async Task A_ping_that_ignores_its_cancel_ends_the_round_after_the_timeout()
    {
        await ConnectAsync();
        var hanging = new TaskCompletionSource<bool>();
        _explorer.PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(hanging.Task);

        var round = _keepAlive.TickAsync();
        Assert.False(round.IsCompleted);
        _time.Advance(ConnectionKeepAlive.PingTimeout);

        await round.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Empty(_lost);
        hanging.SetResult(true);
    }

    [Fact]
    public async Task Switched_off_in_the_settings_pings_nothing()
    {
        await ConnectAsync();
        await _settings.UpdateAsync(s => s with { KeepAlive = false }, Ct);

        await _keepAlive.TickAsync();

        await _explorer.DidNotReceive().PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task After_waking_from_sleep_pings_once_after_the_delay()
    {
        await ConnectAsync();

        _keepAlive.CheckSoon();
        _time.Advance(ConnectionKeepAlive.ResumeDelay - TimeSpan.FromSeconds(1));
        await _explorer.DidNotReceive().PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());

        _time.Advance(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => Pings == 1, "the ping");
        _time.Advance(ConnectionKeepAlive.ResumeDelay);
        await _keepAlive.TickAsync(); // had the delay fired again, there were three
        Assert.InRange(Pings, 1, 2);
    }

    [Fact]
    public async Task Waking_twice_in_a_row_pings_once()
    {
        await ConnectAsync();

        _keepAlive.CheckSoon();
        _time.Advance(TimeSpan.FromSeconds(2));
        _keepAlive.CheckSoon();
        _time.Advance(ConnectionKeepAlive.ResumeDelay);

        await Wait.UntilAsync(() => Pings > 0, "the ping");
        Assert.Equal(1, Pings);
    }

    [Fact]
    public async Task Without_a_connection_pings_nothing()
    {
        await _keepAlive.TickAsync();

        await _explorer.DidNotReceive().PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    public void Dispose()
    {
        _keepAlive.Dispose();
        _folder.Dispose();
    }
}
