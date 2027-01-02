using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>
/// The life of a connection's sessions across the classes that own them (deep review 3.83.0): each one is given up on every
/// way out, a path gone silent holds nobody up, and a refused login stays refused. What a class decides alone is in its own tests.
/// </summary>
public sealed class SessionLifetimeTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private readonly TestFolder _folder = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly CountingTimeProvider _time = new();
    private readonly ConnectionProfile _profile = TestProfiles.HostPort();
    private readonly List<(string Action, IDatabaseConnection Connection)> _opened = [];
    private readonly ISchemaReader _reader = FakeDatabase.Reader(new TableSummary("APP_USER", "KUNDEN", TableKind.Table));
    private readonly IDatabaseConnector _connector;
    private readonly ConnectionManager _connections;

    public SessionLifetimeTests()
    {
        _secrets.SetPassword(_profile.Id, "pw");
        _connections = Connections();
        _connector = FakeDatabase.Connector(action =>
        {
            var connection = FakeDatabase.Connection(_reader);
            lock (_opened)
            {
                _opened.Add((action, connection));
            }

            return connection;
        });
    }

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConnectionManager Connections() => new(Substitute.For<IConnectionStore>(), _secrets);

    private ActiveConnection Active() => new(_connections, _connector, new RecentConnections(_folder.Combine("recent.json")),
        new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, _connector), _time);

    private static bool Disposed(IDatabaseConnection c) => c.ReceivedCalls().Any(x => x.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync));

    private static int Opens(IDatabaseConnector c) => c.ReceivedCalls().Count(x => x.GetMethodInfo().Name == nameof(IDatabaseConnector.OpenAsync));

    /// <summary>Review 3.83.0, A1: every grid block loaded again after "Disconnect session" logged in with the refused password – ten of them locked the account.</summary>
    [Fact]
    public async Task A_login_refused_to_a_workspace_is_not_tried_again_by_any_of_its_reads()
    {
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs<Task<IDatabaseConnection>>(
            _ => Task.FromException<IDatabaseConnection>(new DatabaseException("invalid credential", "ORA-01017")));
        var manager = new WorkspaceManager(new InMemoryWorkspaceStore(), Connections(), connector, _time);
        await manager.AttachAsync(_profile, Ct);
        for (var block = 0; block < 10; block++) // the blocks of a grid loaded again
        {
            await Assert.ThrowsAnyAsync<Exception>(() => manager.GetDataAsync(manager.Active!.Id, Ct));
        }

        Assert.Equal(1, Opens(connector));
    }

    /// <summary>Review 3.83.0, A6: on a read-only profile, disconnecting and connecting again hung with the session nobody but its open knew.</summary>
    [Fact]
    public async Task Detaching_does_not_wait_for_a_session_gone_silent_right_after_its_login()
    {
        var profile = _profile with { ReadOnly = true };
        var session = Substitute.For<IDatabaseConnection>();
        session.UseReadOnlySnapshotsAsync(Ct).ReturnsForAnyArgs(new TaskCompletionSource().Task);
        var manager = new WorkspaceManager(new InMemoryWorkspaceStore(), Connections(), FakeDatabase.Connector(session), _time);
        await manager.AttachAsync(profile, Ct);
        _ = manager.GetDataAsync(manager.Active!.Id, Ct);
        await Wait.UntilAsync(() => session.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.UseReadOnlySnapshotsAsync)), "locking");

        await manager.DetachAsync().WaitAsync(Limit, Ct);
    }

    /// <summary>Review 3.83.0, A7: the connect runs in Task.Run and may start late.</summary>
    [Fact]
    public async Task A_connect_that_starts_after_the_connection_was_closed_opens_nothing()
    {
        var active = Active();
        await active.DisconnectAsync();
        await active.DisposeAsync();

        await active.ConnectAsync(_profile, Ct); // Task.Run that started late

        Assert.Equal(0, Opens(_connector));
        Assert.False(active.IsConnected);
    }

    /// <summary>Review 3.83.0, A4.</summary>
    [Fact]
    public async Task Cancelling_a_comparison_on_a_silent_path_ends_it_and_closes_its_session()
    {
        var store = Substitute.For<IConnectionStore>();
        store.LoadAsync(Ct).ReturnsForAnyArgs(new ConnectionsFile([_profile]));
        var connections = new ConnectionManager(store, _secrets);
        await connections.LoadAsync(Ct);
        var reader = Substitute.For<ISchemaReader>();
        var reading = new TaskCompletionSource<SchemaSnapshot>();
        reader.ReadSnapshotAsync(default!, default, Ct).ReturnsForAnyArgs(reading.Task);
        var session = FakeDatabase.Connection(reader);
        using var cancel = new CancellationTokenSource();
        var loading = new SchemaCompareLoader(connections, FakeDatabase.Connector(session)).LoadAsync([new CompareSide(_profile.Id)], null, cancel.Token);
        await Wait.UntilAsync(() => reader.ReceivedCalls().Any(), "the snapshot being read");

        await cancel.CancelAsync();

        await Record.ExceptionAsync(() => loading.WaitAsync(TimeSpan.FromSeconds(8), Ct));
        Assert.True(loading.IsCompleted, "the comparison still waits");
        await Wait.UntilAsync(() => Disposed(session), "the session to close");
    }

    /// <summary>Review 3.83.0, A4.</summary>
    [Fact]
    public async Task Cancelling_a_connection_test_that_hangs_in_its_ping_ends_it()
    {
        var session = FakeDatabase.Connection();
        session.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(new TaskCompletionSource<bool>().Task);
        using var cancel = new CancellationTokenSource();
        var testing = new OracleConnectionTester(FakeDatabase.Connector(session), _time).TestAsync(_profile, "pw", cancel.Token);
        await Wait.UntilAsync(() => session.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.PingIfIdleAsync)), "the ping");

        await cancel.CancelAsync();

        await Record.ExceptionAsync(() => testing.WaitAsync(TimeSpan.FromSeconds(8), Ct));
        Assert.True(testing.IsCompleted, "the test still waits");
    }

    /// <summary>Review 3.83.0, A8.</summary>
    [Fact]
    public async Task A_loss_the_ping_tells_only_after_its_timeout_is_reported()
    {
        var explorer = FakeDatabase.Connection();
        var connections = Connections();
        var connector = FakeDatabase.Connector(explorer);
        var active = new ActiveConnection(connections, connector, new RecentConnections(_folder.Combine("recent.json")),
            new WorkspaceManager(new InMemoryWorkspaceStore(), connections, connector), _time);
        await active.ConnectAsync(_profile, Ct);
        var open = Substitute.For<IOpenConnections>();
        open.All.Returns([active]);
        var lost = new List<DatabaseException>();
        using var keepAlive = new ConnectionKeepAlive(open, new AppSettingsService(new SettingsStore(_folder.Combine("s.json")), AppSettings.Default), _time);
        keepAlive.ConnectionLost += (_, e) => lost.Add(e);
        var ping = new TaskCompletionSource<bool>();
        explorer.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(ping.Task);
        var round = keepAlive.TickAsync();
        _time.Advance(ConnectionKeepAlive.PingTimeout);
        await round.WaitAsync(Limit, Ct);

        ping.SetException(new DatabaseException("error reading packet", "ORA-12570")); // TCP gave up

        await Wait.UntilAsync(() => lost.Count > 0, "the loss is reported");
        Assert.Single(lost);
    }

    /// <summary>Review 3.83.0, A8 (decision of the user, 2026-12-22): one after another it took six minutes.</summary>
    [Fact]
    public async Task Twelve_silent_connections_are_all_pinged_within_one_timeout()
    {
        var connections = Connections();
        var pinged = 0;
        var actives = new List<ActiveConnection>();
        for (var i = 0; i < 12; i++)
        {
            var explorer = FakeDatabase.Connection();
            explorer.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(_ =>
            {
                Interlocked.Increment(ref pinged);
                return new TaskCompletionSource<bool>().Task;
            });
            var connector = FakeDatabase.Connector(explorer);
            var active = new ActiveConnection(connections, connector, new RecentConnections(_folder.Combine($"recent{i}.json")),
                new WorkspaceManager(new InMemoryWorkspaceStore(), connections, connector), _time);
            await active.ConnectAsync(_profile, Ct);
            actives.Add(active);
        }

        var open = Substitute.For<IOpenConnections>();
        open.All.Returns(actives);
        using var keepAlive = new ConnectionKeepAlive(open, new AppSettingsService(new SettingsStore(_folder.Combine("s.json")), AppSettings.Default), _time);
        var round = keepAlive.TickAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref pinged) == 12, "all pings side by side");

        _time.Advance(ConnectionKeepAlive.PingTimeout);

        await round.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>Review 3.83.0, A12: "Disconnect session" during the unlock opened a session that saw the workspace unlocked.</summary>
    [Fact]
    public async Task A_failed_unlock_leaves_no_unprotected_session_behind()
    {
        var profile = _profile with { ReadOnly = true };
        var first = new TaskCompletionSource<IDatabaseConnection>();
        var second = Substitute.For<IDatabaseConnection>();
        second.Data.Returns(Substitute.For<IDataAccess>());
        var calls = 0;
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Interlocked.Increment(ref calls) == 1 ? first.Task : Task.FromResult(second));
        var manager = new WorkspaceManager(new InMemoryWorkspaceStore(), Connections(), connector, _time);
        await manager.AttachAsync(profile, Ct);
        var id = manager.Active!.Id;
        var unlocking = manager.UnlockAsync(id, Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref calls) == 1, "the first open");

        _ = manager.ResetSessionAsync(id);
        await manager.GetDataAsync(id, Ct);
        first.SetException(new DatabaseException("no listener", "ORA-12541"));
        await Record.ExceptionAsync(() => unlocking.WaitAsync(Limit, Ct));

        Assert.False(manager.IsWritable(id));
        Assert.True(Disposed(second) || second.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.UseReadOnlySnapshotsAsync)),
            "shown locked, but the session is open without a read-only transaction");
    }

    /// <summary>Review 3.83.0, A14.</summary>
    [Fact]
    public async Task A_read_waiting_for_a_session_given_up_does_not_keep_the_next_one_open()
    {
        var first = new TaskCompletionSource<IDatabaseConnection>();
        var second = FakeDatabase.Connection();
        var data = Substitute.For<IDataAccess>();
        data.CurrentPointAsync(default, Ct).ReturnsForAnyArgs(new DatabasePoint(1, "X"));
        second.Data.Returns(data);
        var calls = 0;
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Interlocked.Increment(ref calls) == 1 ? first.Task : Task.FromResult(second));
        var reads = new ReadSession(Connections(), connector, _time);
        reads.Attach(_profile);
        var waiting = reads.ReadAsync((d, ct) => d.CurrentPointAsync(false, ct), Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref calls) == 1, "the first open");
        reads.Reset();
        await reads.ReadAsync((d, ct) => d.CurrentPointAsync(false, ct), Ct);
        first.SetException(new DatabaseException("no listener", "ORA-12541"));
        await Record.ExceptionAsync(() => waiting.WaitAsync(Limit, Ct));

        _time.Advance(ReadSession.IdleTimeout);

        await Wait.UntilAsync(() => Disposed(second), "the second session to close");
    }

    /// <summary>Review 3.83.0, A13.</summary>
    [Fact]
    public async Task Production_marked_while_the_old_sessions_close_applies()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", Color: 3);
        var profile = _profile.InEnvironment(staging);
        var closing = new TaskCompletionSource();
        var old = FakeDatabase.Connection();
        old.DisposeAsync().Returns(_ => new ValueTask(closing.Task));
        var calls = 0;
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(_ => Task.FromResult(Interlocked.Increment(ref calls) == 1 ? old : FakeDatabase.Connection()));
        var connections = Connections();
        var active = new ActiveConnection(connections, connector, new RecentConnections(_folder.Combine("recent.json")),
            new WorkspaceManager(new InMemoryWorkspaceStore(), connections, connector));
        await active.ConnectAsync(profile, Ct);
        var first = Task.Run(() => active.ConnectAsync(profile, Ct), Ct);
        await Wait.UntilAsync(() => Disposed(old), "the old session closing");
        var second = Task.Run(() => active.ConnectAsync(profile, Ct), Ct); // waits at the gate with the profile from before
        await Task.Delay(200, Ct);

        var production = profile.InEnvironment(staging with { IsProduction = true });
        await connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging with { IsProduction = true }], Ct);
        await connections.SaveAsync(production, null, Ct);
        active.UseSaved(production);
        closing.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Limit, Ct);

        Assert.True(active.Profile!.IsProduction);
    }

    /// <summary>Review 3.83.0, C8.</summary>
    [Fact]
    public async Task An_explorer_session_that_opens_as_the_explorer_closes_is_closed_too()
    {
        var late = FakeDatabase.Connection();
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        var openingStarted = new TaskCompletionSource();
        var explorer = new ExplorerSession(FakeDatabase.Connection(), _ => { openingStarted.TrySetResult(); return opening.Task; }, _time);
        using var cancel = new CancellationTokenSource();
        var hanging = explorer.RunAsync((_, _) => new TaskCompletionSource<int>().Task, null, cancel.Token);
        await cancel.CancelAsync();
        await Wait.UntilAsync(() => { _time.Advance(SessionWaits.CancelGrace); return explorer.Current is null; }, "given up");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);
        var next = explorer.RunAsync((_, _) => Task.FromResult(1), null, Ct);
        await openingStarted.Task.WaitAsync(Wait.Limit, Ct);

        await explorer.DisposeAsync();
        opening.SetResult(late); // opened although cancelled

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Wait.Limit, Ct));
        Assert.True(Disposed(late));
    }

    /// <summary>Review 3.83.0, C7.</summary>
    [Fact]
    public async Task Detaching_the_read_session_while_it_opens_returns_at_once_and_closes_it_later()
    {
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(opening.Task);
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var read = reads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        await Wait.UntilAsync(() => _connector.ReceivedCalls().Any(), "the opening");

        await reads.DetachAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        var late = FakeDatabase.Connection();
        opening.SetResult(late);
        await Wait.UntilAsync(() => Disposed(late), "the late session closed");
    }

    /// <summary>Review 3.83.0, C10.</summary>
    [Fact]
    public async Task Cancelling_a_connect_does_not_block_the_caller()
    {
        var active = Active();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<CancellationToken>().Register(() => release.Wait(TimeSpan.FromSeconds(3))); // the break blocks
            entered.TrySetResult();
            return new TaskCompletionSource<IDatabaseConnection>().Task;
        });
        var connecting = active.ConnectAsync(_profile, Ct);
        await entered.Task.WaitAsync(Wait.Limit, Ct);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        active.CancelPendingConnect();
        var took = watch.Elapsed;
        release.Set();
        await connecting.WaitAsync(Wait.Limit, Ct);
        Assert.True(took < TimeSpan.FromSeconds(1), $"blocked {took}");
    }

    /// <summary>Review 3.83.0, C12.</summary>
    [Fact]
    public async Task Every_open_session_is_pinged()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        foreach (var reads in new[] { active.Reads, active.AgentReads, active.WatchReads, active.CheckReads })
        {
            await reads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        }

        await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);

        Assert.Equal(5, _opened.Count);
        Assert.All(_opened, o => o.Connection.Received(1).PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()));
    }

    /// <summary>
    /// Backlog (review WP-109): a read on a side session that died reported the whole connection as lost. Now only without an
    /// answer of the explorer session – a line that broke is still told at once, one gone silent after the grace.
    /// </summary>
    [Theory]
    [InlineData("answers", false)]
    [InlineData("answers", false, true)]
    [InlineData("busy", false)]
    [InlineData("gone", true)]
    [InlineData("silent", true)]
    [InlineData("connected again", false)]
    public async Task A_read_on_a_lost_side_session_loses_the_connection_only_with_the_explorer_session(string explorer, bool lost, bool check = false)
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        var asked = new TaskCompletionSource();
        _opened.Single(o => o.Action == ActiveConnection.ExplorerAction).Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(_ =>
        {
            asked.TrySetResult();
            return explorer switch
            {
                "answers" => Task.FromResult(true),
                "busy" => Task.FromResult(false),
                "gone" => Task.FromException<bool>(new DatabaseException("gone", "ORA-03113")),
                _ => new TaskCompletionSource<bool>().Task,
            };
        });
        var gone = new DatabaseException("gone", "ORA-02396") { Statement = new("SELECT 1 FROM DUAL", []) };
        var reads = 0;

        var side = check ? active.CheckReads : active.WatchReads;
        var reading = side.ReadAsync<int>((_, _) => { reads++; throw gone; }, Ct);
        if (explorer is "silent" or "connected again")
        {
            await asked.Task.WaitAsync(Limit, Ct);
            if (explorer == "connected again")
            {
                await active.ConnectAsync(_profile, Ct);
            }

            _time.Advance(SessionWaits.CancelGrace);
        }

        var error = await Assert.ThrowsAsync<DatabaseException>(() => reading.WaitAsync(Limit, Ct));
        Assert.Equal((lost, "ORA-02396", gone.Statement), (error.IsConnectionLost, error.ErrorCode, error.Statement));
        Assert.Equal(lost, active.ReportLost(error));
        Assert.Equal(1, reads); // never again by itself
        Assert.False(side.HasSession);
    }

    /// <summary>Review 3.83.0, C12.</summary>
    [Fact]
    public async Task A_late_loss_of_the_session_given_up_leaves_the_new_one()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var entered = new TaskCompletionSource();
        var hanging = new TaskCompletionSource<int>();
        var old = reads.ReadAsync((_, _) => { entered.TrySetResult(); return hanging.Task; }, Ct);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        reads.Reset();
        await reads.ReadAsync((_, _) => Task.FromResult(1), Ct);

        hanging.SetException(new DatabaseException("gone", "ORA-03113"));
        await Assert.ThrowsAsync<DatabaseException>(() => old.WaitAsync(Wait.Limit, Ct));

        Assert.True(reads.HasSession);
        Assert.False(Disposed(_opened[1].Connection));
    }

    /// <summary>
    /// Review of fix-backlog-core: a read waiting behind one that found the side session gone ended as "cancelled", and its block
    /// stayed empty without a word. It has not run yet, so it runs on the next session.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the keep-alive found out
    public async Task A_read_waiting_behind_one_that_lost_the_session_runs_on_the_next(bool byPing)
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        await reads.ReadAsync((_, _) => Task.FromResult(0), Ct);
        var first = _opened[0].Connection;
        var closed = new TaskCompletionSource();
        first.When(c => c.DisposeAsync()).Do(_ => closed.TrySetResult());
        var waits = new TaskCompletionSource();
        var runs = 0;
        var behind = reads.ReadAsync(async (_, _) =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                return 2;
            }

            waits.TrySetResult();
            await closed.Task;
            throw new OperationCanceledException(); // the gate of a closed session lets go of who waits
        }, Ct);
        await waits.Task.WaitAsync(Wait.Limit, Ct);

        var gone = new DatabaseException("gone", "ORA-03113");
        if (byPing)
        {
            first.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(Task.FromException<bool>(gone));
            Assert.Same(gone, await reads.PingIfIdleAsync(default, Ct));
        }
        else
        {
            await Assert.ThrowsAsync<DatabaseException>(() => reads.ReadAsync<int>((_, _) => throw gone, Ct));
        }

        Assert.Equal(2, await behind.WaitAsync(Wait.Limit, Ct));
    }

    /// <summary>
    /// The gate lets the next read in before the lost session is closed: that one meets the dead connection and ends with its error,
    /// not with the gate's cancel (review of the last fixes, 5). Lost again on the next session, it says so.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_that_meets_a_session_another_one_found_lost_runs_on_the_next(bool lostAgain)
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var gone = new DatabaseException("gone", "ORA-03113");
        var (waits, lost) = (new TaskCompletionSource(), new TaskCompletionSource());
        var runs = 0;
        var behind = reads.ReadAsync(async (_, _) =>
        {
            if (Interlocked.Increment(ref runs) == 2)
            {
                return lostAgain ? throw gone : 2;
            }

            waits.TrySetResult();
            await lost.Task;
            throw gone;
        }, Ct);
        await waits.Task.WaitAsync(Wait.Limit, Ct);
        await Assert.ThrowsAsync<DatabaseException>(() => reads.ReadAsync<int>((_, _) => throw gone, Ct));
        lost.SetResult();

        if (lostAgain)
        {
            await Assert.ThrowsAsync<DatabaseException>(() => behind.WaitAsync(Wait.Limit, Ct));
        }
        else
        {
            Assert.Equal(2, await behind.WaitAsync(Wait.Limit, Ct));
        }

        Assert.Equal(2, runs);
    }

    /// <summary>Review 3.83.0, C5: not on a read session the test built itself.</summary>
    [Fact]
    public async Task The_agents_session_of_a_connection_is_read_only_on_a_writable_profile()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        await active.AgentReads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        await _opened.Single(o => o.Action == ReadSession.AgentAction).Connection.Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>Review 3.83.0, C7.</summary>
    [Fact]
    public async Task Disconnecting_while_connecting_returns_at_once()
    {
        var active = Active();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<IDatabaseConnection>().Task);
        var connecting = active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => _connector.ReceivedCalls().Any(), "the opening");

        await active.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await connecting.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(ConnectionStatus.Disconnected, active.Status);
    }

    /// <summary>Review 3.83.0, C8.</summary>
    [Fact]
    public async Task Two_calls_waiting_for_a_new_explorer_session_share_one()
    {
        var opened = 0;
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        var explorer = new ExplorerSession(FakeDatabase.Connection(), _ => { Interlocked.Increment(ref opened); return opening.Task; }, _time);
        using var cancel = new CancellationTokenSource();
        var hanging = explorer.RunAsync((_, _) => new TaskCompletionSource<int>().Task, null, cancel.Token);
        await cancel.CancelAsync();
        await Wait.UntilAsync(() => { _time.Advance(SessionWaits.CancelGrace); return explorer.Current is null; }, "given up");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging);
        var first = explorer.RunAsync((_, _) => Task.FromResult(1), null, Ct);
        var second = explorer.RunAsync((_, _) => Task.FromResult(2), null, Ct);
        opening.SetResult(FakeDatabase.Connection());
        var both = await Task.WhenAll(first, second).WaitAsync(Wait.Limit, Ct);
        Assert.Equal(new[] { 1, 2 }, both);
        Assert.Equal(1, opened);
        await explorer.DisposeAsync();
    }

    /// <summary>Review 3.83.0, C7.</summary>
    [Fact]
    public async Task A_session_opening_ahead_ends_with_the_connection()
    {
        var opening = new TaskCompletionSource<IDatabaseConnection>();
        _connector.OpenAsync(Arg.Any<ConnectionProfile>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(opening.Task);
        var store = new InMemoryWorkspaceStore();
        var stored = new Workspace(Guid.NewGuid(), _profile.Id, "A") { IsOpen = true, Tabs = [new TabState(new TableRef("APP", "KUNDEN"), TabMode.Data, [], [], [])] };
        store.Saved[stored.Id] = stored;
        var manager = new WorkspaceManager(store, _connections, _connector, _time);
        await manager.OpenAheadAsync(_profile, Ct);
        await Wait.UntilAsync(() => _connector.ReceivedCalls().Any(), "opening ahead");
        await manager.AttachAsync(_profile, Ct);

        await manager.DetachAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    /// <summary>
    /// Review 3.83.0, A1, and deep review 3.86.0 connection-sessions, A9 (decisions of the user, 2026-12-22 and 2026-12-29): one refusal counts for
    /// every session of every connection to the account, until the password is entered once more, works, or the user connects – or it is another
    /// login altogether. Too many sessions passes.
    /// </summary>
    [Theory]
    [InlineData("entered")]
    [InlineData("saved")]
    [InlineData("worked")]
    [InlineData("connected")]
    public async Task A_refused_login_blocks_the_account_until_the_password_is_entered_or_works_or_the_user_connects(string freed)
    {
        await _connections.SaveAsync(_profile, null, Ct);
        var other = _profile with { Id = Guid.NewGuid(), Name = "Same account", DefaultSchema = "LAGER", User = " APP_USER", Address = new HostPortAddress("DB01.example.com", 1521, "orclpdb", null) };
        bool Blocked(ConnectionProfile profile, string password = "pw") =>
            Record.Exception(() => _connections.RequireLoginAllowed(profile, password)) is LoginRefusedBeforeException { ErrorCode: "ORA-01017" };

        _connections.LoginRefused(_profile, "pw", new DatabaseException("too many sessions", "ORA-02391"));
        Assert.False(Blocked(_profile));

        _connections.LoginRefused(_profile, "pw", new DatabaseException("invalid credential", "ORA-01017"));
        Assert.Equal((true, true), (Blocked(_profile), Blocked(other)));
        Assert.False(Blocked(other, "PW"));
        Assert.False(Blocked(_profile with { User = "other" }));
        Assert.False(Blocked(_profile with { User = "\"app_user\"" }));
        Assert.False(Blocked(_profile with { Address = new HostPortAddress("db02.example.com", 1521, "ORCLPDB", null) }));

        _connections.SetPassword(_profile.Id, "another", remember: false);
        Assert.True(Blocked(other)); // still wrong for who has it saved
        switch (freed)
        {
            case "entered": _connections.SetPassword(_profile.Id, "pw", remember: false); break;
            case "saved": await _connections.SaveAsync(_profile, "pw", Ct); break;
            case "worked": _connections.PasswordWorked(other, "pw"); break;
            default: _connections.AllowLogin(other, "pw"); break;
        }

        Assert.Equal((false, false), (Blocked(_profile), Blocked(other)));
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A9: after a loss every connection to an account connects again in the same moment. With the password
    /// changed meanwhile one login is refused, not one each; if it worked, the others go side by side. If nothing answered they fail alike – let go all
    /// at once, each tried the old password as the VPN came up (code review, 1) –, and the next round is refused once again. The user's own connect
    /// waits for none.
    /// </summary>
    [Theory]
    [InlineData("ORA-01017", 1)]
    [InlineData("ORA-12541", 1)]
    [InlineData(null, 3)]
    public async Task Connecting_by_itself_one_connection_of_an_account_goes_ahead(string? error, int logins)
    {
        var (asked, gone) = (0, new TaskCompletionSource());
        var answer = new TaskCompletionSource();
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(async call =>
        {
            if (call.ArgAt<string>(2) != ActiveConnection.ExplorerAction)
            {
                return FakeDatabase.Connection(_reader);
            }

            Interlocked.Increment(ref asked);
            gone.TrySetResult();
            await answer.Task;
            return error is null ? FakeDatabase.Connection(_reader) : throw new DatabaseException("no", error);
        });
        var profiles = Enumerable.Range(1, 3).Select(i => _profile with { Id = Guid.NewGuid(), Name = $"C{i}" }).ToList();
        profiles.ForEach(p => _secrets.SetPassword(p.Id, "pw"));
        ActiveConnection Of() => new(_connections, connector, new RecentConnections(_folder.Combine($"recent-{Guid.NewGuid():N}.json")),
            new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, connector), _time);
        var active = profiles.Select(_ => Of()).ToList();

        var connecting = profiles.Select((p, i) => active[i].ConnectAsync(p, Ct, byUser: false)).ToList();
        await gone.Task.WaitAsync(Limit, Ct);
        Assert.Equal(1, Volatile.Read(ref asked));

        var user = Of();
        var byUser = user.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref asked) == 2, "the user's own connect");
        answer.SetResult();
        await Task.WhenAll([.. connecting, byUser]).WaitAsync(Limit, Ct);

        Assert.Equal(logins + 1, asked);
        Assert.All(active, a => Assert.Equal((error is null, error), (a.IsConnected, a.Error?.ErrorCode)));
        if (error == "ORA-12541")
        {
            error = "ORA-01017";
            await Task.WhenAll(profiles.Select((p, i) => active[i].ConnectAsync(p, Ct, byUser: false))).WaitAsync(Limit, Ct);
            Assert.Equal(logins + 2, asked);
            Assert.All(active, a => Assert.Equal(error, a.Error?.ErrorCode));
        }
    }

    /// <summary>
    /// Code review, 2: the keep-alive replaces the silent explorer sessions of all connections in the same moment, also with reconnecting by itself
    /// switched off – each with a login of its own, past the turn.
    /// </summary>
    [Fact]
    public async Task Explorer_sessions_replaced_at_once_log_in_one_after_the_other()
    {
        var (asked, arrived, silent) = (0, 0, false);
        var answer = new TaskCompletionSource();
        var secrets = Substitute.For<ISecretStore>();
        secrets.GetPassword(Arg.Any<Guid>()).Returns(_ =>
        {
            Interlocked.Add(ref arrived, silent ? 1 : 0); // read on the way to each login
            return "pw";
        });
        var connections = new ConnectionManager(Substitute.For<IConnectionStore>(), secrets);
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(async call =>
        {
            if (silent && call.ArgAt<string>(2) == ActiveConnection.ExplorerAction)
            {
                Interlocked.Increment(ref asked);
                await answer.Task;
                throw new DatabaseException("no", "ORA-01017");
            }

            var session = FakeDatabase.Connection(_reader);
            session.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(new TaskCompletionSource<bool>().Task);
            return session;
        });
        var active = new List<ActiveConnection>();
        for (var i = 0; i < 3; i++)
        {
            var profile = _profile with { Id = Guid.NewGuid(), Name = $"C{i}" };
            active.Add(new(connections, connector, new RecentConnections(_folder.Combine($"recent-{i}.json")),
                new WorkspaceManager(new InMemoryWorkspaceStore(), connections, connector), _time));
            await active[i].ConnectAsync(profile, Ct);
            Assert.True(active[i].IsConnected);
        }

        silent = true;
        var explorers = active.Select(a => a.Explorer!).ToList();
        using var limit = new CancellationTokenSource();
        var pings = explorers.Select(e => e.PingIfIdleAsync(TimeSpan.Zero, limit.Token)).ToList();
        var timers = _time.Timers;
        await limit.CancelAsync();

        // Once, with the grace of all three running: once more, and the limit of the first login's attempt passes, which starts another.
        await Wait.UntilAsync(() => _time.Timers >= timers + 3, "the grace of each ping");
        _time.Advance(SessionWaits.CancelGrace);
        await Wait.UntilAsync(() => Volatile.Read(ref arrived) >= 3 && Volatile.Read(ref asked) > 0, "all on the way to their login");
        Assert.All(explorers, e => Assert.Null(e.Current));
        answer.SetResult();

        foreach (var ping in pings)
        {
            Assert.Equal("ORA-01017", (await Assert.ThrowsAnyAsync<DatabaseException>(() => ping.WaitAsync(Limit, Ct))).ErrorCode);
        }

        Assert.Equal(1, asked);
    }

    /// <summary>One that waits for its turn, and the login that goes ahead: <see cref="ConnectionManager.LogInInTurnAsync"/>.</summary>
    private sealed class Turn
    {
        public TaskCompletionSource<IDatabaseConnection> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Waits { get; private set; }

        public Task<(IDatabaseConnection Session, ConnectionProfile Profile, string Password)> Task { get; }

        public Turn(ConnectionManager connections, ConnectionProfile profile, CancellationToken cancellationToken) =>
            Task = connections.LogInInTurnAsync(() => (profile, connections.GetPassword(profile.Id) ?? throw new MissingPasswordException(profile)), (_, password) =>
            {
                Opened.TrySetResult(password);
                return Answer.Task.WaitAsync(cancellationToken);
            }, () => Waits++, cancellationToken);
    }

    /// <summary>
    /// Code review, 1 and 5: waiting ends at once when it is cancelled, one cancelled ahead lets one other go – not all –, and who waited logs in with the
    /// password as it is then.
    /// </summary>
    [Fact]
    public async Task Cancelled_ahead_the_next_one_goes_with_the_password_of_now()
    {
        using var ahead = new CancellationTokenSource();
        using var impatient = new CancellationTokenSource();
        var first = new Turn(_connections, _profile, ahead.Token);
        Assert.Equal("pw", await first.Opened.Task.WaitAsync(Limit, Ct));
        var cancelled = new Turn(_connections, _profile, impatient.Token);
        Turn[] waiting = [new(_connections, _profile, Ct), new(_connections, _profile, Ct)];
        Assert.Equal((0, 1, 1, 1), (first.Waits, cancelled.Waits, waiting[0].Waits, waiting[1].Waits));

        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.Task.WaitAsync(Limit, Ct));
        Assert.DoesNotContain(waiting, w => w.Opened.Task.IsCompleted);

        _secrets.SetPassword(_profile.Id, "new");
        await ahead.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.Task.WaitAsync(Limit, Ct));
        await Wait.UntilAsync(() => waiting.Any(w => w.Opened.Task.IsCompleted), "the next one");
        var (next, last) = waiting[0].Opened.Task.IsCompleted ? (waiting[0], waiting[1]) : (waiting[1], waiting[0]);
        Assert.Equal("new", await next.Opened.Task);
        Assert.False(last.Opened.Task.IsCompleted);

        next.Answer.SetResult(FakeDatabase.Connection());
        Assert.Equal("new", (await next.Task.WaitAsync(Limit, Ct)).Password);
        await last.Opened.Task.WaitAsync(Limit, Ct);
        last.Answer.SetResult(FakeDatabase.Connection());
        await last.Task.WaitAsync(Limit, Ct);
        Assert.Equal(1, last.Waits); // for two others, told once (second pass, 13)
    }

    /// <summary>Code review, 3: the same alias from two <c>tnsnames.ora</c> can mean two databases.</summary>
    [Fact]
    public void An_alias_of_another_tnsnames_is_another_account()
    {
        var test = _profile with { Address = new TnsAliasAddress("ERP", @"C:\tns\test") };
        _connections.LoginRefused(test, "pw", new DatabaseException("invalid credential", "ORA-01017"));

        Assert.Throws<LoginRefusedBeforeException>(() => _connections.RequireLoginAllowed(test with { Address = new TnsAliasAddress("erp", @"c:\TNS\test ") }, "pw"));
        _connections.RequireLoginAllowed(test with { Address = new TnsAliasAddress("ERP", @"C:\tns\prod") }, "pw");
    }

    /// <summary>
    /// Code review, 4: typed for two connections, the wrong password stayed with the one that was only told of the refusal; the user's next "Connect" sent
    /// it again instead of asking. Another one typed stays, and so does one the database refused for another reason.
    /// </summary>
    [Theory]
    [InlineData("ORA-01017", "typed", null)]
    [InlineData("ORA-01017", "another", "another")]
    [InlineData("ORA-28000", "typed", "typed")]
    public void A_wrong_password_typed_for_another_connection_is_asked_for_again(string code, string typed, string? kept)
    {
        var other = _profile with { Id = Guid.NewGuid() };
        _connections.SetPassword(other.Id, typed, remember: true);
        _connections.LoginRefused(_profile, "typed", new DatabaseException("refused", code));

        Assert.Throws<LoginRefusedBeforeException>(() => _connections.RequireLoginAllowed(other, "typed"));

        Assert.Equal(kept, _connections.GetPassword(other.Id));
    }

    /// <summary>Code review, 11: a login with the old password that ends late must not save the one typed meanwhile, which nobody tried.</summary>
    [Fact]
    public void Only_the_password_that_worked_is_saved()
    {
        var profile = _profile with { Id = Guid.NewGuid() };
        _connections.SetPassword(profile.Id, "new", remember: true);

        Assert.True(_connections.PasswordWorked(profile, "old"));
        Assert.Null(_secrets.GetPassword(profile.Id));

        Assert.True(_connections.PasswordWorked(profile, "new"));
        Assert.Equal("new", _secrets.GetPassword(profile.Id));
    }

    /// <summary>Review 3.83.0, A1: reconnecting by itself asks the memory, "Connect" of the user tries once more.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Connecting_after_a_refused_login_logs_in_only_for_the_user(bool byUser, int logins)
    {
        _connections.LoginRefused(_profile, _connections.GetPassword(_profile.Id)!, new DatabaseException("invalid credential", "ORA-01017"));
        var active = Active();

        await active.ConnectAsync(_profile, Ct, byUser);

        Assert.Equal(logins, Opens(_connector));
        Assert.Equal(byUser, active.IsConnected);
        Assert.Equal(byUser ? null : "ORA-01017", active.Error?.ErrorCode);
    }

    /// <summary>
    /// Review 3.83.0, C6: a connect that ends after the login – cancelled while the schema is read, or by a failure nobody
    /// expected – closes the session it opened.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connect_that_ends_after_the_login_closes_its_session(bool cancelled)
    {
        var active = Active();
        var entered = new TaskCompletionSource();
        _reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<Task<IReadOnlyList<TableSummary>>>(async call =>
        {
            entered.TrySetResult();
            await (cancelled ? Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>()) : Task.FromException(new InvalidDataException("bug")));
            return [];
        });

        var connecting = active.ConnectAsync(_profile, Ct);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        if (cancelled)
        {
            active.CancelPendingConnect();
        }

        await connecting.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(cancelled ? ConnectionStatus.Disconnected : ConnectionStatus.Failed, active.Status);
        Assert.True(Disposed(Assert.Single(_opened).Connection));
    }

    /// <summary>
    /// Review 3.83.0, A5: a read cancelled while it waits behind another one gives up nothing – the export it waited for goes on.
    /// </summary>
    [Fact]
    public async Task A_cancelled_read_that_only_waited_leaves_the_session_alone()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var gate = new SessionGate(_ => null);
        var release = new TaskCompletionSource<int>();
        var export = reads.ReadAsync((_, ct) => gate.RunAsync(() => release.Task, ct), Ct);
        await Wait.UntilAsync(() => gate.IsBusy, "the export");
        using var cancel = new CancellationTokenSource();
        Task<int>? waiting = null;
        var behind = reads.ReadAsync((_, ct) => waiting = gate.RunAsync(() => Task.FromResult(2), ct), cancel.Token);
        await Wait.UntilAsync(() => Volatile.Read(ref waiting) is not null, "the read behind it");

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => behind.WaitAsync(Wait.Limit, Ct));
        await Wait.UntilAsync(() => waiting!.IsCompleted, "the end of the wait at the gate"); // a few ms, on a busy machine more
        await Task.Delay(50, Ct); // had it left the gate wait behind, its grace would start here
        _time.Advance(SessionWaits.CancelGrace);
        release.SetResult(1);

        Assert.Equal(1, await export.WaitAsync(Wait.Limit, Ct));
        Assert.True(reads.HasSession);
    }

    /// <summary>
    /// Review 3.83.0, A8: the regular timer is overdue after sleep and fires before the network is back. The check a few seconds
    /// after waking follows that round instead of being skipped.
    /// </summary>
    [Fact]
    public async Task The_check_after_waking_follows_a_round_already_running()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        var explorer = _opened[0].Connection;
        var pings = 0;
        var first = new TaskCompletionSource<bool>();
        explorer.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(_ => Interlocked.Increment(ref pings) == 1 ? first.Task : Task.FromResult(true));
        var open = Substitute.For<IOpenConnections>();
        open.All.Returns([active]);
        using var keepAlive = new ConnectionKeepAlive(open, new AppSettingsService(new SettingsStore(_folder.Combine("s.json")), AppSettings.Default), _time);
        var round = keepAlive.TickAsync();
        await Wait.UntilAsync(() => Volatile.Read(ref pings) == 1, "the first ping");

        keepAlive.CheckSoon();
        _time.Advance(ConnectionKeepAlive.ResumeDelay);
        first.SetResult(true);
        await round.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(2, pings);
    }

    /// <summary>
    /// Code review R13, 5: the read session is shared by every time travel tab and diff. Given up for a read of one, the read of
    /// another waiting behind it ended without its doing, and its tab stayed empty and silent. It runs on the new session.
    /// </summary>
    [Fact]
    public async Task A_read_waiting_behind_the_one_that_hung_runs_on_the_new_session()
    {
        var gates = new List<SessionGate>();
        var connector = FakeDatabase.Connector(_ =>
        {
            var gate = new SessionGate(_ => null);
            var connection = FakeDatabase.Connection();
            connection.DisposeAsync().Returns(_ => new ValueTask(gate.BeginCloseAsync()));
            lock (gates)
            {
                gates.Add(gate);
            }

            return connection;
        });
        var reads = new ReadSession(_connections, connector, _time);
        reads.Attach(_profile);
        using var cancel = new CancellationTokenSource();
        var hanging = reads.ReadAsync((_, ct) => gates[^1].RunAsync(() => new TaskCompletionSource<int>().Task, ct), cancel.Token);
        await Wait.UntilAsync(() => gates.Count == 1 && gates[0].IsBusy, "the read that hangs");
        var entered = 0;
        var behind = reads.ReadAsync((_, ct) =>
        {
            Interlocked.Increment(ref entered);
            return gates[^1].RunAsync(() => Task.FromResult(2), ct);
        }, Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref entered) == 1, "the read behind it");

        var timers = _time.Timers;
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging.WaitAsync(Wait.Limit, Ct));
        await Wait.UntilAsync(() => _time.Timers > timers, "the grace of the cancel");
        _time.Advance(SessionWaits.CancelGrace);

        Assert.Equal(2, await behind.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(3, await reads.ReadAsync((_, ct) => gates[^1].RunAsync(() => Task.FromResult(3), ct), Ct).WaitAsync(Wait.Limit, Ct)); // and every later one (A5)
        Assert.Equal((2, 2), (gates.Count, entered));
    }

    /// <summary>
    /// Code review R13, 5 (second pass): an export that already handed rows on does not start over on the new session – its file
    /// would hold them twice.
    /// </summary>
    [Fact]
    public async Task An_export_that_handed_rows_on_does_not_start_over()
    {
        var details = new TableDetails(new TableSummary("APP_USER", "KUNDEN", TableKind.Table), [], [], [], false);
        var closed = new TaskCompletionSource();
        var data = Substitute.For<IDataAccess>();
        data.ReadAllAsync(details, RowFilter.None, [], null!, Ct).ReturnsForAnyArgs(async call =>
        {
            await call.Arg<RowBlockHandler>()([], null!, call.Arg<CancellationToken>());
            await closed.Task;
            throw new OperationCanceledException("The session was closed.");
        });
        var connector = FakeDatabase.Connector(_ =>
        {
            var connection = FakeDatabase.Connection();
            connection.Data.Returns(data);
            connection.DisposeAsync().Returns(_ =>
            {
                closed.TrySetResult();
                return ValueTask.CompletedTask;
            });
            return connection;
        });
        var reads = new ReadSession(_connections, connector, _time);
        reads.Attach(_profile);
        using var cancel = new CancellationTokenSource();
        var entered = new TaskCompletionSource();
        var hanging = reads.ReadAsync((_, _) =>
        {
            entered.SetResult();
            return new TaskCompletionSource<int>().Task;
        }, cancel.Token);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        var blocks = 0;
        var export = reads.Current.ReadAllAsync(details, RowFilter.None, [], (_, _, _) => Task.FromResult(Interlocked.Increment(ref blocks) > 0), Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref blocks) == 1, "the first block");

        var timers = _time.Timers;
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging.WaitAsync(Wait.Limit, Ct));
        await Wait.UntilAsync(() => _time.Timers > timers, "the grace of the cancel");
        _time.Advance(SessionWaits.CancelGrace);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(1, blocks);
    }

    /// <summary>
    /// Another read found the loss between two of its blocks: the export says why it ended, and does not take the session it would
    /// have run again on for lost (second pass of the review, B).
    /// </summary>
    [Fact]
    public async Task An_export_whose_session_another_read_found_lost_names_the_reason()
    {
        var details = new TableDetails(new TableSummary("APP_USER", "KUNDEN", TableKind.Table), [], [], [], false);
        var gone = new DatabaseException("gone", "ORA-03113");
        var lost = new TaskCompletionSource();
        var data = Substitute.For<IDataAccess>();
        data.ReadAllAsync(details, RowFilter.None, [], null!, Ct).ReturnsForAnyArgs(async call =>
        {
            await call.Arg<RowBlockHandler>()([], null!, call.Arg<CancellationToken>());
            await lost.Task;
            throw gone;
        });
        var opened = 0;
        var connector = FakeDatabase.Connector(_ =>
        {
            opened++;
            var connection = FakeDatabase.Connection();
            connection.Data.Returns(data);
            return connection;
        });
        var reads = new ReadSession(_connections, connector, _time);
        reads.Attach(_profile);
        var blocks = 0;
        var export = reads.Current.ReadAllAsync(details, RowFilter.None, [], (_, _, _) => Task.FromResult(Interlocked.Increment(ref blocks) > 0), Ct);
        await Wait.UntilAsync(() => Volatile.Read(ref blocks) == 1, "the first block");
        await Assert.ThrowsAsync<DatabaseException>(() => reads.ReadAsync<int>((_, _) => throw gone, Ct));
        lost.SetResult();

        var error = await Assert.ThrowsAsync<DatabaseException>(() => export.WaitAsync(Wait.Limit, Ct));

        Assert.Equal(("gone", false, 1), (error.Message, error.IsConnectionLost, blocks));
        Assert.True(reads.HasSession);
        Assert.Equal(2, opened);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C10.</summary>
    [Fact]
    public async Task A_session_silent_after_its_login_ends_at_the_limit_and_closes()
    {
        var session = Substitute.For<IDatabaseConnection>();
        session.UseReadOnlySnapshotsAsync(Ct).ReturnsForAnyArgs(new TaskCompletionSource().Task);
        var opening = OwnSession.OpenAsync(FakeDatabase.Connector(session), _connections, _profile, "X", _time, readOnlySnapshots: true, Ct);
        await Wait.UntilAsync(() => session.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.UseReadOnlySnapshotsAsync)), "locking");
        await Wait.UntilAsync(() => { _time.Advance(SessionWaits.LockLimit); return opening.IsCompleted; }, "the open to give up");
        await Assert.ThrowsAsync<SessionOpenTimeoutException>(() => opening);
        await Wait.UntilAsync(() => Disposed(session), "the session to close");
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C14.</summary>
    [Fact]
    public async Task A_read_behind_a_lost_session_ends_cancelled_once_the_connection_closed()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var gone = new DatabaseException("gone", "ORA-03113");
        var (waits, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        var behind = reads.ReadAsync<int>(async (_, _) => { waits.TrySetResult(); await go.Task; throw new OperationCanceledException(); }, Ct);
        await waits.Task.WaitAsync(Wait.Limit, Ct);
        await Assert.ThrowsAsync<DatabaseException>(() => reads.ReadAsync<int>((_, _) => throw gone, Ct));
        await reads.DetachAsync();
        go.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => behind.WaitAsync(Wait.Limit, Ct));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C14.</summary>
    [Fact]
    public async Task Lost_twice_under_a_waiting_read_it_says_so()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        var gone = new DatabaseException("gone", "ORA-03113");
        TaskCompletionSource[] waits = [new(), new()], go = [new(), new()];
        var runs = 0;
        var behind = reads.ReadAsync<int>(async (_, _) => { var run = runs++; waits[run].TrySetResult(); await go[run].Task; throw gone; }, Ct);
        for (var i = 0; i < 2; i++)
        {
            await waits[i].Task.WaitAsync(Wait.Limit, Ct);
            await Assert.ThrowsAsync<DatabaseException>(() => reads.ReadAsync<int>((_, _) => throw gone, Ct));
            go[i].SetResult();
        }

        await Assert.ThrowsAsync<DatabaseException>(() => behind.WaitAsync(Wait.Limit, Ct));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C14.</summary>
    [Fact]
    public async Task Past_its_limit_a_cancelled_attempt_ends_nothing()
    {
        var race = new SessionOpening.Race();
        var attempt = new TaskCompletionSource<IDatabaseConnection>();
        race.Start(1, attempt.Task);
        race.PastLimit();
        attempt.SetCanceled(Ct.IsCancellationRequested ? Ct : new CancellationToken(true));
        await Task.Yield();
        Assert.False(race.Winner.IsCompleted);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C13.</summary>
    [Fact]
    public async Task A_late_loss_of_the_connect_before_is_not_reported()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        var open = Substitute.For<IOpenConnections>();
        open.All.Returns([active]);
        var lost = 0;
        using var keepAlive = new ConnectionKeepAlive(open, new AppSettingsService(new SettingsStore(_folder.Combine("s.json")), AppSettings.Default), _time);
        keepAlive.ConnectionLost += (_, _) => lost++;
        var ping = new TaskCompletionSource<bool>();
        _opened.Single(o => o.Action == ActiveConnection.ExplorerAction).Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(ping.Task);
        var round = keepAlive.TickAsync();
        await Wait.UntilAsync(() => _opened[0].Connection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.PingIfIdleAsync)), "the ping");
        await active.ConnectAsync(_profile, Ct);
        ping.SetException(new DatabaseException("gone", "ORA-12570"));
        await round.WaitAsync(Limit, Ct);
        Assert.Equal(0, lost);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A7 and C11: only four codes counted, with any other each grid block logged in again. What passes by
    /// itself or is the network does not count.
    /// </summary>
    [Theory]
    [InlineData("ORA-01017", true)]
    [InlineData("ORA-28000", true)]
    [InlineData("ORA-28001", true)]
    [InlineData("ORA-01045", true)]
    [InlineData("ORA-01005", true)]
    [InlineData("ORA-28040", true)]
    [InlineData("ORA-20001", true)] // a code nobody listed
    [InlineData("ORA-00604", false)] // around an error of a logon trigger (code review R37, 2)
    [InlineData("ORA-01035", false)] // maintenance
    [InlineData("ORA-02391", false)]
    [InlineData("ORA-00020", false)]
    [InlineData("ORA-12541", false)]
    [InlineData("ORA-01033", false)]
    [InlineData(null, false)]
    public void What_the_database_refuses_a_login_with_blocks_the_next(string? code, bool blocks)
    {
        _connections.LoginRefused(_profile, "pw", new DatabaseException("refused", code));

        Assert.Equal(blocks, Record.Exception(() => _connections.RequireLoginAllowed(_profile, "pw")) is LoginRefusedBeforeException);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A8: ODP.NET goes on with a login nobody waits for any more; its refusal was forgotten, and the next
    /// view logged in again. Said of a password replaced meanwhile, it means nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refusal_that_comes_after_the_cancel_counts_unless_the_password_changed(bool changed)
    {
        var login = new TaskCompletionSource<IDatabaseConnection>();
        var asked = new TaskCompletionSource();
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(_ =>
        {
            asked.TrySetResult();
            return login.Task;
        });
        _connections.SetPassword(_profile.Id, "typed", remember: false);
        _secrets.DeletePassword(_profile.Id);
        using var cancel = new CancellationTokenSource();
        var opening = OwnSession.OpenAsync(connector, _connections, _profile, "X", _time, readOnlySnapshots: false, cancel.Token);
        await asked.Task.WaitAsync(Limit, Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(Limit, Ct));
        if (changed)
        {
            _connections.SetPassword(_profile.Id, "right", remember: false);
        }

        login.SetException(new DatabaseException("invalid credential", "ORA-01017"));

        if (changed)
        {
            await Task.Yield();
            _connections.RequireLoginAllowed(_profile, "right");
            Assert.Equal("right", _connections.GetPassword(_profile.Id));
            return;
        }

        await Wait.UntilAsync(() => Record.Exception(() => _connections.RequireLoginAllowed(_profile, "typed")) is not null, "the refusal to count");
        await Wait.UntilAsync(() => _connections.GetPassword(_profile.Id) is null, "the typed password to be forgotten");
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A1: a side session that does not open because of the network is a loss if the explorer session does
    /// not answer either; if it does, the error stays what it was. Either way one open per read, also for those that waited for it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_side_session_the_network_does_not_open_is_a_loss_only_with_the_explorer_session(bool gone)
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        var explorer = _opened.Single(o => o.Action == ActiveConnection.ExplorerAction).Connection;
        explorer.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(_ => gone ? Task.FromException<bool>(new DatabaseException("gone", "ORA-03113")) : Task.FromResult(true));
        var login = new TaskCompletionSource<IDatabaseConnection>();
        _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(login.Task);
        var before = Opens(_connector);

        Task<int>[] reads = [active.CheckReads.ReadAsync((_, _) => Task.FromResult(1), Ct), active.CheckReads.ReadAsync((_, _) => Task.FromResult(1), Ct)];
        login.SetException(new DatabaseException("no listener", "ORA-12541"));

        foreach (var read in reads)
        {
            var error = await Assert.ThrowsAsync<DatabaseException>(() => read.WaitAsync(Limit, Ct));
            Assert.Equal((gone, "ORA-12541"), (error.IsConnectionLost, error.ErrorCode));
        }

        Assert.True(active.CheckReads.OpenFailed);
        Assert.Equal(1, Opens(_connector) - before);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A2: a ping the line swallowed kept the session, and every read behind it waited until TCP gave up.
    /// </summary>
    [Fact]
    public async Task A_read_session_whose_ping_does_not_answer_is_given_up()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        await reads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        _opened[0].Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(new TaskCompletionSource<bool>().Task);
        using var limit = new CancellationTokenSource();
        var ping = reads.PingIfIdleAsync(TimeSpan.Zero, limit.Token);
        await limit.CancelAsync();
        await Wait.UntilAsync(() => _time.DueTimes.Contains(SessionWaits.CancelGrace), "the grace");
        _time.Advance(SessionWaits.CancelGrace); // once: its idle time closes it as well

        Assert.Null(await ping.WaitAsync(Limit, Ct));
        await Wait.UntilAsync(() => Disposed(_opened[0].Connection), "the session given up");
        await reads.ReadAsync((_, _) => Task.FromResult(1), Ct).WaitAsync(Limit, Ct);
        Assert.Equal(2, _opened.Count);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A14: with the explorer session given up and nobody using the explorer, the loss of one side session
    /// counted as that of the whole connection.
    /// </summary>
    [Fact]
    public async Task A_side_session_lost_after_the_explorer_session_was_given_up_leaves_the_connection()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        await GiveExplorerUpAsync(active);

        var error = await Assert.ThrowsAsync<DatabaseException>(
            () => active.CheckReads.ReadAsync<int>((_, _) => throw new DatabaseException("killed", "ORA-00028"), Ct).WaitAsync(Limit, Ct));

        Assert.False(error.IsConnectionLost);
        Assert.NotNull(active.Explorer!.Current);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, A14: the keep-alive replaces an explorer session given up, and tells the loss if none opens.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_round_of_pings_replaces_an_explorer_session_given_up(bool gone)
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        await GiveExplorerUpAsync(active);
        Assert.True(active.ExplorerIsIdle); // the check of the schema looks there again, too
        if (gone)
        {
            _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromException<IDatabaseConnection>(new DatabaseException("no listener", "ORA-12541")));
        }

        var lost = await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct).WaitAsync(Limit, Ct);

        Assert.Equal(gone, lost?.IsConnectionLost == true);
        Assert.Equal(gone, active.Explorer!.Current is null);
    }

    private async Task GiveExplorerUpAsync(ActiveConnection active)
    {
        var hanging = new TaskCompletionSource<IReadOnlyList<TableSummary>>();
        _reader.GetTablesAsync(default!, Ct).ReturnsForAnyArgs(hanging.Task);
        using var cancel = new CancellationTokenSource();
        var call = active.Schema!.LoadAsync(null, cancel.Token);
        await cancel.CancelAsync();
        await Wait.UntilAsync(() =>
        {
            _time.Advance(SessionWaits.CancelGrace);
            return active.Explorer!.Current is null;
        }, "the explorer session given up");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Limit, Ct));
        _reader.GetTablesAsync(default!, Ct).ReturnsForAnyArgs([]);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, A17: after an answer that came too late for it, no later one counted any more.</summary>
    [Fact]
    public async Task After_a_long_gap_the_answers_count_again()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        _opened[0].Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(true);
        var before = active.Life!;
        var connected = before.AnsweredAt;

        _time.Advance(ConnectLife.LongestGap);
        await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);
        _time.Advance(ConnectionKeepAlive.Interval);
        await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);

        Assert.Equal(connected, before.AnsweredAt); // what was read before stays old
        Assert.Equal(_time.GetUtcNow(), active.Life!.AnsweredAt);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, A21: marked as production while it opened, the log still got the whole text.</summary>
    [Fact]
    public async Task An_attempt_that_ends_after_the_connection_became_production_is_told_by_its_code()
    {
        var login = new TaskCompletionSource<IDatabaseConnection>();
        _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(login.Task);
        var active = Active();
        string? told = null;
        active.SessionOpenEnded += ended => told = ended.Error;
        var connecting = active.ConnectAsync(_profile, Ct);
        await Wait.UntilAsync(() => Opens(_connector) > 0, "the login");

        active.UseSaved(_profile.InEnvironment(new ConnectionEnvironment(_profile.Kind, IsProduction: true)));
        login.SetException(new DatabaseException("secret 4711", "ORA-01017"));
        await connecting.WaitAsync(Limit, Ct);

        await Wait.UntilAsync(() => told is not null, "the end told");
        Assert.DoesNotContain("4711", told, StringComparison.Ordinal);
    }

    /// <summary>
    /// Code review R37, 1: with the explorer session given up and the listener down, the keep-alive called the whole connection lost – and
    /// "Connect again" rolled back a transaction that was alive. Without an answer of the workspace it is lost.
    /// </summary>
    [Theory]
    [InlineData("answers", false)]
    [InlineData("busy", false)]
    [InlineData("busy, its cancel unanswered", true)]
    [InlineData("gone", true)]
    [InlineData("silent", true)]
    public async Task When_only_new_sessions_fail_the_connection_lives_as_long_as_a_workspace_answers(string workspace, bool isLost)
    {
        var manager = new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, _connector);
        var active = new ActiveConnection(_connections, _connector, new RecentConnections(_folder.Combine("recent.json")), manager, _time);
        await active.ConnectAsync(_profile, Ct);
        await manager.GetDataAsync(manager.Active!.Id, Ct);
        _opened[^1].Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(_ => workspace switch
        {
            "answers" => Task.FromResult(true),
            "gone" => Task.FromException<bool>(new DatabaseException("gone", "ORA-03113")),
            "silent" => new TaskCompletionSource<bool>().Task,
            _ => Task.FromResult(false),
        });
        if (workspace.EndsWith("unanswered", StringComparison.Ordinal))
        {
            _opened[^1].Connection.CancelUnansweredSince.Returns(_time.GetUtcNow() - SessionWaits.CancelGrace);
        }

        await GiveExplorerUpAsync(active);
        _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromException<IDatabaseConnection>(new DatabaseException("no listener", "ORA-12541")));

        var round = active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);
        await Wait.UntilAsync(() =>
        {
            if (workspace == "silent")
            {
                _time.Advance(SessionWaits.CancelGrace);
            }

            return round.IsCompleted;
        }, "the round to end");

        Assert.Equal(isLost, (await round)?.IsConnectionLost == true);
        if (workspace == "answers")
        {
            Assert.Null(await active.FindLossAsync());
            Assert.False((await Assert.ThrowsAsync<DatabaseException>(() => active.Schema!.GetObjectStampsAsync(Ct))).IsConnectionLost); // the check of the schema, a click
            var error = await Assert.ThrowsAsync<DatabaseException>(
                () => active.CheckReads.ReadAsync<int>((_, _) => throw new DatabaseException("killed", "ORA-00028"), Ct).WaitAsync(Limit, Ct));
            Assert.False(error.IsConnectionLost);
        }
    }

    /// <summary>Code review R37, 5: behind the banner each round logged in again, up to five attempts every two minutes.</summary>
    [Fact]
    public async Task Once_the_loss_is_told_no_round_opens_another_session()
    {
        var active = Active();
        await active.ConnectAsync(_profile, Ct);
        await GiveExplorerUpAsync(active);
        _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromException<IDatabaseConnection>(new DatabaseException("no listener", "ORA-12541")));
        var before = Opens(_connector);

        active.ReportLost((await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct))!);
        await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);

        Assert.Equal(1, Opens(_connector) - before);
    }

    /// <summary>Code review R37, 4: a loss the ping told within its grace was swallowed, and the next read ran into the dead session.</summary>
    [Fact]
    public async Task A_loss_a_read_session_tells_after_the_cancel_of_its_ping_counts()
    {
        var reads = new ReadSession(_connections, _connector, _time);
        reads.Attach(_profile);
        await reads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        var ping = new TaskCompletionSource<bool>();
        _opened[0].Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(ping.Task);
        using var limit = new CancellationTokenSource();
        var pinging = reads.PingIfIdleAsync(TimeSpan.Zero, limit.Token);
        await limit.CancelAsync();

        ping.SetException(new DatabaseException("gone", "ORA-03113"));

        Assert.Equal("ORA-03113", (await pinging.WaitAsync(Limit, Ct))?.ErrorCode);
        Assert.False(reads.HasSession);
    }

    /// <summary>
    /// The explorer session given up, no new session opens, and the workspace's session hangs as the real one does: its first ping holds the
    /// gate, the next sees it in use, the cancel stays unanswered.
    /// </summary>
    private async Task<(ActiveConnection Active, IDatabaseConnection Workspace)> DeadLineAsync()
    {
        var manager = new WorkspaceManager(new InMemoryWorkspaceStore(), _connections, _connector);
        var active = new ActiveConnection(_connections, _connector, new RecentConnections(_folder.Combine("recent.json")), manager, _time);
        await active.ConnectAsync(_profile, Ct);
        await manager.GetDataAsync(manager.Active!.Id, Ct);
        var session = _opened[^1].Connection;
        await active.CheckReads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        var held = 0;
        DateTimeOffset? since = null;
        session.CancelUnansweredSince.Returns(_ => since);
        session.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(call =>
        {
            if (Interlocked.Exchange(ref held, 1) == 1)
            {
                return Task.FromResult(false);
            }

            call.Arg<CancellationToken>().Register(() => since ??= _time.GetUtcNow());
            return new TaskCompletionSource<bool>().Task;
        });
        await GiveExplorerUpAsync(active);
        _connector.Configure().OpenAsync(default!, default!, default!, Ct).ReturnsForAnyArgs(Task.FromException<IDatabaseConnection>(new DatabaseException("host unreachable", "ORA-12543")));
        return (active, session);
    }

    /// <summary>Code review R37, third pass: two questions shortly after each other, the ping of the first made the second call the dead workspace alive.</summary>
    [Fact]
    public async Task A_side_session_lost_on_a_dead_line_is_a_loss_also_while_the_workspaces_are_asked()
    {
        var (active, _) = await DeadLineAsync();

        var read = active.CheckReads.ReadAsync<int>((_, _) => throw new DatabaseException("gone", "ORA-03113"), Ct);
        await Wait.UntilAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            return read.IsCompleted;
        }, "the read to end");

        Assert.True((await Assert.ThrowsAsync<DatabaseException>(() => read)).IsConnectionLost);
    }

    /// <summary>Code review R37, third pass: the click waited on for the workspaces' answer and ended with an error.</summary>
    [Fact]
    public async Task A_click_cancelled_while_the_workspaces_are_asked_ends_at_once()
    {
        var (active, session) = await DeadLineAsync();
        using var cancel = new CancellationTokenSource();
        var click = active.Schema!.GetObjectStampsAsync(cancel.Token);
        await Wait.UntilAsync(() => session.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IDatabaseConnection.PingIfIdleAsync)), "the question");

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => click.WaitAsync(Limit, Ct)); // the clock stands still
    }
}
