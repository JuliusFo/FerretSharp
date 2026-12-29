using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>
/// WP-101: a call of the explorer session over a VPN that went silent never returned – neither its cancel nor a timeout
/// reaches the server. A stand-in session here hangs like that: its call ends only when the session is closed.
/// </summary>
public sealed class ExplorerSessionTests
{
    private static readonly TableSummary Kunden = new("APP_USER", "KUNDEN", TableKind.Table);
    private readonly CountingTimeProvider _time = new();
    private int _opened;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// The call runs past its limit and does not answer the cancel: the session is given up and closed (which lets go of the
    /// call), the call runs once more on a new session. Hanging there too, the caller is told the database did not answer.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_past_its_limit_that_ignores_the_cancel_gives_the_session_up_and_runs_once_more_on_a_new_one(bool hangsAgain)
    {
        var hanging = StandIn.Hanging();
        var next = hangsAgain ? StandIn.Hanging() : StandIn.Answering();
        await using var explorer = Explorer(hanging, next);

        var reading = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the call");
        await PastLimitAndGraceAsync(timersBefore: 1);

        if (hangsAgain)
        {
            await Wait.UntilAsync(() => next.Calls == 1, "the call on the new session");
            await PastLimitAndGraceAsync(timersBefore: 3);
            var error = await Assert.ThrowsAsync<DatabaseException>(() => reading.WaitAsync(Wait.Limit, Ct));
            Assert.Contains("60", error.Message);
            Assert.False(error.IsConnectionLost);
            Assert.Equal(2, explorer.Replaced);
        }
        else
        {
            Assert.Equal([Kunden], await reading.WaitAsync(Wait.Limit, Ct));
            Assert.Same(next.Connection, explorer.Current);
            Assert.Equal(1, explorer.Replaced);
        }

        Assert.Equal(1, _opened);
        await Wait.UntilAsync(() => hanging.Closed, "the session given up is closed");
    }

    /// <summary>
    /// Cancelled by its caller, the call ends after the grace even though the database never answers; the session is given up
    /// without opening a new one for nothing (connecting, cancelled, closes everything) – the next call opens it.
    /// </summary>
    [Fact]
    public async Task A_cancel_that_is_not_answered_ends_the_call_and_the_next_call_opens_a_new_session()
    {
        var hanging = StandIn.Hanging();
        var next = StandIn.Answering();
        await using var explorer = Explorer(hanging, next);
        using var cancel = new CancellationTokenSource();

        var reading = explorer.Schema.GetTablesAsync("APP_USER", cancel.Token);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the call");
        await cancel.CancelAsync();
        await Wait.UntilAsync(() => _time.Timers == 2, "the grace after the cancel");
        _time.Advance(SessionWaits.CancelGrace);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Wait.Limit, Ct));
        Assert.Null(explorer.Current);
        Assert.Equal(0, _opened);

        Assert.Equal([Kunden], await explorer.Schema.GetTablesAsync("APP_USER", Ct));
        Assert.Equal(1, _opened);
    }

    /// <summary>
    /// Seen in <c>SilentPathExplorerTests</c>, three runs of four: on a silent line ODP.NET now and then blocks in the call
    /// itself, before it returns a task – then the cancel ended nothing and the session was never given up.
    /// </summary>
    [Fact]
    public async Task A_cancel_ends_also_a_call_that_blocks_its_thread()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource();
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(default!, Ct).ReturnsForAnyArgs(_ =>
        {
            entered.TrySetResult();
            release.Wait(Wait.Limit);
            return Task.FromResult<IReadOnlyList<TableSummary>>([]);
        });
        await using var explorer = new ExplorerSession(FakeDatabase.Connection(reader), _ => throw new InvalidOperationException("not opened again"), _time);
        using var cancel = new CancellationTokenSource();
        var reading = Task.Run(() => explorer.Schema.GetTablesAsync("APP_USER", cancel.Token), Ct);
        await entered.Task.WaitAsync(Wait.Limit, Ct);

        await cancel.CancelAsync();
        try
        {
            await Wait.UntilAsync(() => _time.Timers == 1, "the grace after the cancel");
            _time.Advance(SessionWaits.CancelGrace);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(Wait.Limit, Ct));
            Assert.Null(explorer.Current);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// A call that waited behind the one that hung (on the session's gate) is let go when that session closes: it runs on
    /// the new session instead of failing with "the session was closed". One new session for both.
    /// </summary>
    [Fact]
    public async Task A_call_waiting_behind_the_one_that_hung_runs_on_the_new_session()
    {
        var hanging = StandIn.Hanging();
        var next = StandIn.Answering();
        await using var explorer = Explorer(hanging, next);

        var first = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the first call");
        _time.Advance(SessionWaits.ExplorerCallLimit / 2);
        var behind = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 2, "the call behind it");
        _time.Advance(SessionWaits.ExplorerCallLimit / 2);
        await Wait.UntilAsync(() => _time.Timers == 3, "the grace of the first call");
        _time.Advance(SessionWaits.CancelGrace);

        Assert.Equal([Kunden], await first.WaitAsync(Wait.Limit, Ct));
        Assert.Equal([Kunden], await behind.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(1, _opened);
    }

    /// <summary>
    /// The database answers the cancel after the limit: slow, not lost – the session stays, and the caller hears the call took
    /// too long instead of a "cancelled" it did not ask for.
    /// </summary>
    [Fact]
    public async Task A_call_that_answers_the_cancel_after_its_limit_keeps_the_session_and_says_it_took_too_long()
    {
        var slow = StandIn.AnsweringTheCancel();
        await using var explorer = Explorer(slow, StandIn.Answering());

        var reading = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => slow.Calls == 1, "the call");
        _time.Advance(SessionWaits.ExplorerCallLimit);

        var error = await Assert.ThrowsAsync<DatabaseException>(() => reading.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(Core.Resources.TextFormat.Format(Core.Resources.ConnectionText.ExplorerNoAnswer, "60"), error.Message);
        Assert.Same(slow.Connection, explorer.Current);
        Assert.Equal(0, explorer.Replaced);
    }

    /// <summary>
    /// No new session opens: for a network error the network is gone – a lost connection (banner, reconnecting). For an error
    /// the database answered (too many sessions, a refused login) it is not lost (review WP-101, 7: the banner said the
    /// transaction was lost). The next call opens again; that a refused login is not tried again decides
    /// <see cref="OwnSession"/> for every session of the connection (R13 B1).
    /// </summary>
    [Theory]
    [InlineData("ORA-12170", true)]
    [InlineData("ORA-02391", false)]
    [InlineData("ORA-01017", false)]
    public async Task When_no_new_session_opens_only_a_network_error_loses_the_connection(string code, bool lost)
    {
        var hanging = StandIn.Hanging();
        await using var explorer = new ExplorerSession(hanging.Connection, _ =>
        {
            Interlocked.Increment(ref _opened);
            throw new DatabaseException("abgewiesen", code);
        }, _time) { Limited = true };

        var reading = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the call");
        await PastLimitAndGraceAsync(timersBefore: 1);

        var error = await Assert.ThrowsAsync<DatabaseException>(() => reading.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(lost, error.IsConnectionLost);
        Assert.Equal(code, error.ErrorCode);

        var again = await Assert.ThrowsAsync<DatabaseException>(() => explorer.Schema.GetTablesAsync("APP_USER", Ct).WaitAsync(Wait.Limit, Ct));
        Assert.Equal(code, again.ErrorCode);
        Assert.Equal(lost, again.IsConnectionLost);
        Assert.Equal(2, _opened);
    }

    /// <summary>
    /// Review WP-101, 6: a call started shortly after the one that hangs waits behind it at the session's gate – that wait
    /// ends at once with its own limit, before the first call's grace gave the session up. It waits for that and runs on the
    /// new session instead of failing with "took too long".
    /// </summary>
    [Fact]
    public async Task A_call_started_shortly_after_the_one_that_hangs_runs_on_the_new_session()
    {
        var hanging = StandIn.HangingWithGate();
        var next = StandIn.Answering();
        await using var explorer = Explorer(hanging, next);

        var first = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the first call");
        _time.Advance(TimeSpan.FromSeconds(1));
        var behind = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 2, "the call behind it");
        _time.Advance(SessionWaits.ExplorerCallLimit - TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => _time.Timers == 3, "the grace of the first call");
        _time.Advance(TimeSpan.FromSeconds(1));
        await Wait.UntilAsync(() => _time.Timers >= 4, "the call behind waits for the session to be given up"); // its grace, maybe its wait for the give-up
        _time.Advance(SessionWaits.CancelGrace - TimeSpan.FromSeconds(1));

        Assert.Equal([Kunden], await first.WaitAsync(Wait.Limit, Ct));
        Assert.Equal([Kunden], await behind.WaitAsync(Wait.Limit, Ct));
        Assert.Equal(1, _opened);
    }

    /// <summary>
    /// Review WP-101, 1 and 2: disconnecting waited behind a new session opening over the silent VPN (up to 43 s per call
    /// waiting), and a call running at the time ended with <see cref="ObjectDisposedException"/>, which the UI does not
    /// catch. Now closing returns at once, and every call ends as cancelled.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_returns_at_once_and_ends_every_call_as_cancelled(bool whileOpening)
    {
        var hanging = StandIn.Hanging();
        await using var explorer = new ExplorerSession(hanging.Connection, async token =>
        {
            Interlocked.Increment(ref _opened);
            await Task.Delay(Timeout.InfiniteTimeSpan, token); // over the silent VPN: ends only by the token
            throw new InvalidOperationException("never");
        }, _time) { Limited = true };
        List<Task> calls = [];
        if (whileOpening)
        {
            using var cancel = new CancellationTokenSource();
            var givenUp = explorer.Schema.GetTablesAsync("APP_USER", cancel.Token);
            await Wait.UntilAsync(() => hanging.Calls == 1, "the call");
            await cancel.CancelAsync();
            await Wait.UntilAsync(() => _time.Timers == 2, "the grace after the cancel");
            _time.Advance(SessionWaits.CancelGrace);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givenUp.WaitAsync(Wait.Limit, Ct));
            calls.Add(explorer.Schema.GetTablesAsync("APP_USER", Ct));
            await Wait.UntilAsync(() => _opened == 1, "a new session opening");
        }

        calls.Add(explorer.Schema.GetTablesAsync("APP_USER", Ct));
        await Wait.UntilAsync(() => hanging.Calls == 1 || calls.Count == 2, "the call");

        await explorer.DisposeAsync().AsTask().WaitAsync(Wait.Limit, Ct);

        foreach (var call in calls)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Wait.Limit, Ct));
        }
    }

    private ExplorerSession Explorer(StandIn first, StandIn next) => new(first.Connection, _ =>
    {
        Interlocked.Increment(ref _opened);
        return Task.FromResult(next.Connection);
    }, _time) { Limited = true };

    /// <summary>The limit of the running call passes, then the grace it gets after its cancel.</summary>
    private async Task PastLimitAndGraceAsync(int timersBefore)
    {
        _time.Advance(SessionWaits.ExplorerCallLimit);
        await Wait.UntilAsync(() => _time.Timers == timersBefore + 1, "the grace after the cancel");
        _time.Advance(SessionWaits.CancelGrace);
    }

    /// <summary>An explorer session whose schema reads hang, answer, or answer only the cancel.</summary>
    private sealed class StandIn
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        /// <param name="read">Gets the number of its call: asked for later, <see cref="Calls"/> may count the next one already.</param>
        private StandIn(Func<StandIn, int, CancellationToken, Task<IReadOnlyList<TableSummary>>> read)
        {
            var reader = Substitute.For<ISchemaReader>();
            reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var number = Interlocked.Increment(ref _calls);
                return read(this, number, call.ArgAt<CancellationToken>(1));
            });
            Connection = Substitute.For<IDatabaseConnection>();
            Connection.Schema.Returns(reader);
            Connection.DisposeAsync().Returns(_ =>
            {
                _closed.TrySetResult();
                return ValueTask.CompletedTask;
            });
        }

        public IDatabaseConnection Connection { get; }

        public int Calls => Volatile.Read(ref _calls);

        public bool Closed => _closed.Task.IsCompleted;

        /// <summary>Ignores the cancel (a silent VPN); ends as the session's gate does when the session closes.</summary>
        public static StandIn Hanging() => new(async (self, _, _) =>
        {
            await self._closed.Task;
            throw new OperationCanceledException("The session was closed.");
        });

        /// <summary>
        /// The first call ignores the cancel; later ones wait behind it at the session's gate, and that wait ends with their
        /// own cancel (<c>SessionGate</c>) – or when the session closes.
        /// </summary>
        public static StandIn HangingWithGate() => new(async (self, number, ct) =>
        {
            if (number == 1)
            {
                await self._closed.Task;
            }
            else
            {
                await self._closed.Task.WaitAsync(ct);
            }

            throw new OperationCanceledException("The session was closed.");
        });

        public static StandIn Answering() => new((_, _, _) => Task.FromResult<IReadOnlyList<TableSummary>>([Kunden]));

        /// <summary>Runs until cancelled, then ends like a command the server cancelled.</summary>
        public static StandIn AnsweringTheCancel() => new(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return [];
        });
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C17.</summary>
    [Fact]
    public async Task A_slow_call_beside_a_long_one_ends_after_the_grace()
    {
        var connection = FakeDatabase.Connection();
        await using var explorer = new ExplorerSession(connection, _ => throw new InvalidOperationException("nothing was given up"), _time) { Limited = true };
        var longRun = new TaskCompletionSource<int>();
        var beside = explorer.RunAsync((_, _) => longRun.Task, null, Ct); // a source search the user started: no limit
        var entered = new TaskCompletionSource();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = explorer.RunAsync<int>(async (_, token) => { entered.TrySetResult(); try { await Task.Delay(Timeout.Infinite, token); } finally { ended.TrySetResult(); } return 1; }, SessionWaits.ExplorerCallLimit, Ct);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        _time.Advance(SessionWaits.ExplorerCallLimit);
        await ended.Task.WaitAsync(Wait.Limit, Ct);
        await Wait.UntilAsync(() => { _time.Advance(TimeSpan.FromSeconds(1)); return slow.IsCompleted; }, "the slow call to end");
        await Assert.ThrowsAsync<DatabaseException>(() => slow);
        longRun.SetResult(1);
        await beside.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A2: a ping whose cancel the line swallowed held the session's gate without counting as a call – each
    /// click waited its 60 s behind it, and nobody gave the session up.
    /// </summary>
    [Fact]
    public async Task A_ping_that_does_not_answer_its_cancel_gives_the_session_up_and_opens_the_next()
    {
        var hanging = StandIn.Hanging();
        hanging.Connection.PingIfIdleAsync(default, Ct).ReturnsForAnyArgs(new TaskCompletionSource<bool>().Task);
        var next = StandIn.Answering();
        await using var explorer = Explorer(hanging, next);
        using var limit = new CancellationTokenSource();
        var ping = explorer.PingIfIdleAsync(TimeSpan.Zero, limit.Token);

        await limit.CancelAsync();
        await Wait.UntilAsync(() =>
        {
            _time.Advance(SessionWaits.CancelGrace);
            return ping.IsCompleted;
        }, "the ping to end");

        Assert.True(await ping);
        Assert.Same(next.Connection, explorer.Current);
        Assert.Equal((1, 1), (explorer.Replaced, _opened));
        await Wait.UntilAsync(() => hanging.Closed, "the session given up is closed");
    }
}
