using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Testing;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>The session for reads of the committed state beside the workspaces (WP-44, ADR 0047).</summary>
public sealed class ReadSessionTests
{
    private readonly InMemorySecretStore _secrets = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConnectionProfile _profile = TestProfiles.HostPort();
    private readonly List<IDatabaseConnection> _opened = [];
    private readonly IDatabaseConnector _connector;
    private readonly ReadSession _reads;
    private readonly ConnectionManager _connections;

    public ReadSessionTests()
    {
        _connector = FakeDatabase.Connector(_ =>
        {
            var connection = FakeDatabase.Connection();
            var data = Substitute.For<IDataAccess>();
            data.CurrentPointAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new DatabasePoint(4711L, "FREE/FREEPDB1"));
            connection.Data.Returns(data);
            lock (_opened)
            {
                _opened.Add(connection);
            }

            return connection;
        });
        _connections = new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets);
        _reads = new ReadSession(_connections, _connector, _time);
        _secrets.SetPassword(_profile.Id, "pw");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<long> ScnAsync() => (await _reads.ReadAsync((data, ct) => data.CurrentPointAsync(exact: false, ct), Ct)).Scn;

    [Fact]
    public async Task Reads_open_one_session_and_it_closes_after_the_idle_time()
    {
        _reads.Attach(_profile);

        Assert.Equal(4711L, await ScnAsync());
        Assert.Equal(4711L, await ScnAsync());

        await _connector.Received(1).OpenAsync(_profile, "pw", ReadSession.Action, Arg.Any<CancellationToken>());
        _time.Advance(ReadSession.IdleTimeout - TimeSpan.FromSeconds(1));
        Assert.True(_reads.HasSession);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => _opened[0].ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the idle session to close");
        Assert.False(_reads.HasSession);

        await ScnAsync();
        Assert.Equal(2, _opened.Count); // the next read opens a new one
    }

    /// <summary>
    /// Review 3.70.0, A1: a read on a silent line ignores the cancel. It ends with the cancel all the same, and "Disconnect
    /// session" of a time travel or diff tab gives up the read session – the next read opens a new one.
    /// </summary>
    [Fact]
    public async Task A_read_that_ignores_the_cancel_ends_with_it_and_reset_gives_up_the_session()
    {
        _reads.Attach(_profile);
        await ScnAsync();
        var entered = new TaskCompletionSource();
        var never = new TaskCompletionSource<DatabasePoint>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var read = _reads.ReadAsync((_, _) =>
        {
            entered.SetResult();
            return never.Task; // the driver does not react
        }, cancel.Token);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Wait.Limit, Ct));
        _reads.Reset();
        await Wait.UntilAsync(() => _opened[0].ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the given up session to close");
        Assert.Equal(4711L, await ScnAsync());
        Assert.Equal(2, _opened.Count);
    }

    [Fact]
    public async Task A_lost_session_is_dropped_and_the_next_read_opens_a_new_one()
    {
        _reads.Attach(_profile);
        await ScnAsync();
        _opened[0].Data.CurrentPointAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("gone", "ORA-03113"));

        await Assert.ThrowsAsync<DatabaseException>(ScnAsync);

        Assert.False(_reads.HasSession);
        await Wait.UntilAsync(() => _opened[0].ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the lost session closed"); // review 3.83.0, C12
        Assert.Equal(4711L, await ScnAsync());
        Assert.Equal(2, _opened.Count);
    }

    /// <summary>Review of WP-44: a comparison of twelve tables tried twelve logins after a refused one – the account locks.</summary>
    [Fact]
    public async Task A_refused_login_is_not_tried_again_until_the_connection_opens_again()
    {
        var attempts = 0;
        _connector.Opens(_ =>
        {
            Interlocked.Increment(ref attempts);
            throw new DatabaseException("invalid username/password", ConnectionManager.WrongPasswordCode);
        });
        _reads.Attach(_profile);

        await Assert.ThrowsAsync<DatabaseException>(ScnAsync);
        await Assert.ThrowsAsync<LoginRefusedBeforeException>(ScnAsync);
        await Assert.ThrowsAsync<LoginRefusedBeforeException>(ScnAsync);
        Assert.Equal(1, attempts);

        _connector.Opens(_ => FakeDatabase.Connection());
        _connections.AllowLogin(_profile, _connections.GetPassword(_profile.Id)!); // the user connected again
        await _reads.ReadAsync((_, _) => Task.FromResult(0), Ct);
        Assert.Equal(1, attempts); // the new connector counts no more
    }

    /// <summary>
    /// WP-78 (decision of the user): the current SCN exactly from V$DATABASE where the right is there; without it the time is
    /// mapped – and the failing statement is not sent again for every start point, only after connecting anew.
    /// </summary>
    [Fact]
    public async Task The_current_scn_is_read_exactly_where_allowed_and_the_missing_right_is_learned_once_per_connection()
    {
        _reads.Attach(_profile);
        await _reads.ReadAsync((_, _) => Task.FromResult(0), Ct);
        var data = _opened[0].Data;
        data.CurrentPointAsync(true, Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("table or view does not exist", "ORA-00942"));
        data.CurrentPointAsync(false, Arg.Any<CancellationToken>()).Returns(new DatabasePoint(4700L, "FREE/FREEPDB1"));

        Assert.Equal(4700L, (await _reads.CurrentPointAsync(Ct)).Scn);
        Assert.Equal(4700L, (await _reads.CurrentPointAsync(Ct)).Scn);
        await data.Received(1).CurrentPointAsync(true, Arg.Any<CancellationToken>());

        _reads.Attach(_profile); // connected again: the right may have been granted meanwhile
        data.CurrentPointAsync(true, Arg.Any<CancellationToken>()).Returns(new DatabasePoint(4711L, "FREE/FREEPDB1"));
        Assert.Equal(4711L, (await _reads.CurrentPointAsync(Ct)).Scn);
    }

    /// <summary>
    /// Review WP-43, 2: on a read-only profile the dictionary came from the snapshot of the scan before – a sequence as of minutes ago against
    /// keys as of now.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_dictionary_is_read_as_it_is_now(bool readOnly)
    {
        _reads.Attach(_profile with { ReadOnly = readOnly });
        await ScnAsync();
        _opened[0].ClearReceivedCalls();

        await _reads.ReadSchemaAsync((_, _) => Task.FromResult(0), Ct);

        await _opened[0].Received(readOnly ? 1 : 0).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>A time travel tab reads through the read session, each call a read of its own, its table as of the tab's SCN (WP-78).</summary>
    [Fact]
    public async Task The_read_path_as_of_an_scn_reads_on_the_read_session()
    {
        _reads.Attach(_profile);
        var then = Substitute.For<IDataAccess>();
        then.CountAsync(Arg.Any<FerretSharp.Core.Schema.TableDetails>(), Arg.Any<FerretSharp.Core.Query.RowFilter>(), Arg.Any<CancellationToken>()).Returns(3L);
        _connector.Opens(_ =>
        {
            var connection = FakeDatabase.Connection();
            var data = Substitute.For<IDataAccess>();
            data.AsOf(4711L).Returns(then);
            connection.Data.Returns(data);
            return connection;
        });

        var count = await _reads.AsOf(4711).CountAsync(null!, [], Ct);

        Assert.Equal(3L, count);
        Assert.True(_reads.HasSession);
    }

    [Fact]
    public async Task On_a_read_only_profile_the_session_runs_in_read_only_snapshots_and_closes_with_the_connection()
    {
        _reads.Attach(_profile with { ReadOnly = true });
        await ScnAsync();

        await _opened[0].Received(1).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());

        await _reads.DetachAsync();
        await Wait.UntilAsync(() => _opened[0].ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync)), "the session to close");
        Assert.False(_reads.HasSession);
        await Assert.ThrowsAsync<RefusedException>(ScnAsync); // not connected: no session of its own
    }

    /// <summary>
    /// WP-99 M2: the agents' session is read-only on every profile and named in V$SESSION; a read given up on (the call's time
    /// limit) leaves the session at once – a hanging read would hold every later call of the agents behind its gate. The same
    /// for the server's load (M4), which needs no new snapshot: V$ views are not the database's rows.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_agents_session_runs_in_read_only_snapshots_and_a_read_given_up_on_leaves_it(bool serverLoad)
    {
        var reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets), _connector, _time, ReadSession.AgentAction, readOnlySnapshots: true);
        reads.Attach(_profile); // not read-only itself
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var entered = new TaskCompletionSource();
        _connector.Opens(_ =>
        {
            var connection = FakeDatabase.Connection();
            var data = Substitute.For<IDataAccess>();
            data.CountAsync(Arg.Any<FerretSharp.Core.Schema.TableDetails>(), Arg.Any<FerretSharp.Core.Query.RowFilter>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                entered.TrySetResult();
                return new TaskCompletionSource<long>().Task; // a silent VPN
            });
            connection.Data.Returns(data);
            var load = Substitute.For<FerretSharp.Core.ServerLoad.IServerLoadReader>();
            load.ReadActiveSessionsAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            {
                entered.TrySetResult();
                return new TaskCompletionSource<IReadOnlyList<FerretSharp.Core.ServerLoad.ActiveSession>>().Task;
            });
            connection.ServerLoad.Returns(load);
            lock (_opened)
            {
                _opened.Add(connection);
            }

            return connection;
        });

        var read = serverLoad ? new AgentDiagnostics(reads).ReadActiveSessionsAsync(cancel.Token) : (Task)new AgentRows(reads).CountAsync(null!, [], cancel.Token);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Wait.Limit, Ct));
        await _connector.Received(1).OpenAsync(_profile, "pw", ReadSession.AgentAction, Arg.Any<CancellationToken>());
        // Locked when opened, and a new snapshot for the count (review WP-99 M2: it saw the database as of an earlier call).
        await _opened[0].Received(serverLoad ? 1 : 2).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>());
        Assert.False(reads.HasSession);
    }

    /// <summary>
    /// Review 3.75.0, A10: the agents of a connection share its session. A call given up on while another agent's read runs
    /// leaves that read alone; only the read that holds the session resets it.
    /// </summary>
    [Fact]
    public async Task An_agent_read_given_up_on_while_it_waits_leaves_the_running_read_of_another_alone()
    {
        var reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets), _connector, _time, ReadSession.AgentAction, readOnlySnapshots: true);
        reads.Attach(_profile);
        var entered = new TaskCompletionSource();
        var running = new TaskCompletionSource<long>();
        _connector.Opens(_ =>
        {
            var connection = FakeDatabase.Connection();
            var data = Substitute.For<IDataAccess>();
            data.CountAsync(Arg.Any<FerretSharp.Core.Schema.TableDetails>(), Arg.Any<FerretSharp.Core.Query.RowFilter>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                entered.TrySetResult();
                return running.Task;
            });
            connection.Data.Returns(data);
            return connection;
        });
        var rows = new AgentRows(reads);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var second = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var holding = rows.CountAsync(null!, [], first.Token);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        var waiting = rows.CountAsync(null!, [], second.Token);
        await second.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Wait.Limit, Ct));

        Assert.True(reads.HasSession);
        Assert.False(holding.IsCompleted);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => holding.WaitAsync(Wait.Limit, Ct));
        Assert.False(reads.HasSession);
    }

    /// <summary>
    /// Review WP-99 M2: every agent call reads the database as it is now – a count and a later page start a new snapshot; a
    /// first page and a free query start one themselves (OracleDataAccess), not twice.
    /// </summary>
    [Theory]
    [InlineData("count", 1)]
    [InlineData("page 2", 1)]
    [InlineData("page 1", 0)]
    [InlineData("query", 0)]
    public async Task An_agent_read_starts_a_new_snapshot_unless_the_read_starts_one_itself(string read, int newSnapshots)
    {
        var reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), _secrets), _connector, _time, ReadSession.AgentAction, readOnlySnapshots: true);
        reads.Attach(_profile);
        var rows = new AgentRows(reads);

        await (read switch
        {
            "count" => rows.CountAsync(null!, [], Ct),
            "page 2" => rows.ReadPageAsync(null!, [], [], new FerretSharp.Core.Query.PageSpec(50, 50), Ct),
            "page 1" => rows.ReadPageAsync(null!, [], [], new FerretSharp.Core.Query.PageSpec(0, 50), Ct),
            _ => (Task)rows.ReadSqlAsync(new FerretSharp.Core.Query.QuerySpec("SELECT 1 FROM DUAL", []), 10, Ct),
        });

        await _opened[0].Received(1 + newSnapshots).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()); // 1: locked when opened
    }

    /// <summary>
    /// WP-109: a watched tab on a read-only profile (Prod) reads in a new snapshot each round – in the snapshot of the first
    /// round it would never see a change. On a writable profile there is no snapshot to restart.
    /// </summary>
    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public async Task A_read_in_a_new_snapshot_restarts_it_on_a_read_only_profile(bool readOnly, int snapshots)
    {
        _reads.Attach(_profile with { ReadOnly = readOnly });

        await _reads.ReadInNewSnapshotAsync((data, ct) => data.CurrentPointAsync(exact: false, ct), Ct);

        await _opened[0].Received(snapshots).UseReadOnlySnapshotsAsync(Arg.Any<CancellationToken>()); // read-only: once when opened
    }

    /// <summary>WP-109: the session of the watched tabs closes when the last of them stops, not only after the idle time.</summary>
    [Fact]
    public async Task The_session_closes_when_the_last_hold_ends()
    {
        _reads.Attach(_profile);
        var first = _reads.Hold();
        var second = _reads.Hold();
        await ScnAsync();

        first.Dispose();
        first.Dispose(); // twice ends it once
        Assert.True(_reads.HasSession);
        second.Dispose();

        Assert.False(_reads.HasSession);
        await Wait.UntilAsync(() => Closed(0), "the session to close");
    }

    /// <summary>The watch ends while an export of the watched tab still reads: the export finishes, then the session closes (review WP-109, 5).</summary>
    [Fact]
    public async Task A_read_running_when_the_last_hold_ends_finishes_and_the_session_closes_after_it()
    {
        _reads.Attach(_profile);
        var hold = _reads.Hold();
        var entered = new TaskCompletionSource();
        var finish = new TaskCompletionSource<int>();
        var read = _reads.ReadAsync((_, _) =>
        {
            entered.TrySetResult();
            return finish.Task;
        }, Ct);
        await entered.Task.WaitAsync(Ct);
        Assert.True(_reads.IsBusy); // a watch round waits for it (review WP-109, N1)

        hold.Dispose();
        Assert.True(_reads.HasSession);
        Assert.False(Closed(0));
        finish.SetResult(42);

        Assert.Equal(42, await read);
        Assert.False(_reads.IsBusy);
        Assert.False(_reads.HasSession);
        await Wait.UntilAsync(() => Closed(0), "the session to close");
    }

    /// <summary>A watch started again while that read runs keeps the session (review WP-109, N5).</summary>
    [Fact]
    public async Task A_hold_taken_again_while_a_read_runs_keeps_the_session_after_it()
    {
        _reads.Attach(_profile);
        var first = _reads.Hold();
        var entered = new TaskCompletionSource();
        var finish = new TaskCompletionSource<int>();
        var read = _reads.ReadAsync((_, _) =>
        {
            entered.TrySetResult();
            return finish.Task;
        }, Ct);
        await entered.Task.WaitAsync(Ct);
        first.Dispose();

        using var again = _reads.Hold();
        finish.SetResult(1);
        await read;

        Assert.True(_reads.HasSession);
        Assert.False(Closed(0));
    }

    private bool Closed(int index) => _opened[index].ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IAsyncDisposable.DisposeAsync));
}
