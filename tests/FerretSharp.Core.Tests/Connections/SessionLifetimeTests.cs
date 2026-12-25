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
        foreach (var reads in new[] { active.Reads, active.AgentReads, active.WatchReads })
        {
            await reads.ReadAsync((_, _) => Task.FromResult(1), Ct);
        }

        await active.PingIdleSessionsAsync(TimeSpan.Zero, Ct);

        Assert.Equal(4, _opened.Count);
        Assert.All(_opened, o => o.Connection.Received(1).PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()));
    }

    /// <summary>
    /// Backlog (review WP-109): a read on a side session that died reported the whole connection as lost. Now only without an
    /// answer of the explorer session – a line that broke is still told at once, one gone silent after the grace.
    /// </summary>
    [Theory]
    [InlineData("answers", false)]
    [InlineData("busy", false)]
    [InlineData("gone", true)]
    [InlineData("silent", true)]
    [InlineData("connected again", false)]
    public async Task A_read_on_a_lost_side_session_loses_the_connection_only_with_the_explorer_session(string explorer, bool lost)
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

        var reading = active.WatchReads.ReadAsync<int>((_, _) => { reads++; throw gone; }, Ct);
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
        Assert.False(active.WatchReads.HasSession);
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
    /// Review 3.83.0, A1 (decision of the user, 2026-12-22): one refusal counts for every session of the connection, until a
    /// password is entered, the user connects – or it is another login altogether. Too many sessions passes.
    /// </summary>
    [Fact]
    public void A_refused_login_blocks_every_session_until_the_password_changes_or_the_user_connects()
    {
        void Refuse() => _connections.LoginRefused(_profile, new DatabaseException("invalid credential", "ORA-01017"));

        _connections.LoginRefused(_profile, new DatabaseException("too many sessions", "ORA-02391"));
        _connections.RequireLoginAllowed(_profile);

        Refuse();
        var refused = Assert.Throws<LoginRefusedBeforeException>(() => _connections.RequireLoginAllowed(_profile));
        Assert.Equal("ORA-01017", refused.ErrorCode);
        _connections.RequireLoginAllowed(_profile with { User = "other" });

        _connections.SetPassword(_profile.Id, "new", remember: false);
        _connections.RequireLoginAllowed(_profile);

        Refuse();
        _connections.AllowLogin(_profile.Id);
        _connections.RequireLoginAllowed(_profile);
    }

    /// <summary>Review 3.83.0, A1: reconnecting by itself asks the memory, "Connect" of the user tries once more.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Connecting_after_a_refused_login_logs_in_only_for_the_user(bool byUser, int logins)
    {
        _connections.LoginRefused(_profile, new DatabaseException("invalid credential", "ORA-01017"));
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
}
