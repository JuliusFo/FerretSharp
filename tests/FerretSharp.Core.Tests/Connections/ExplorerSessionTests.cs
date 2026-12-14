using FerretSharp.Core.Connections;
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

    /// <summary>No new session opens either: the network is gone – a lost connection (banner, reconnecting), not a failed read.</summary>
    [Fact]
    public async Task When_no_new_session_opens_the_connection_counts_as_lost()
    {
        var hanging = StandIn.Hanging();
        await using var explorer = new ExplorerSession(hanging.Connection, _ =>
        {
            Interlocked.Increment(ref _opened);
            throw new DatabaseException("TNS:Zeitüberschreitung bei Verbindung", "ORA-12170");
        }, _time);

        var reading = explorer.Schema.GetTablesAsync("APP_USER", Ct);
        await Wait.UntilAsync(() => hanging.Calls == 1, "the call");
        await PastLimitAndGraceAsync(timersBefore: 1);

        var error = await Assert.ThrowsAsync<DatabaseException>(() => reading.WaitAsync(Wait.Limit, Ct));
        Assert.True(error.IsConnectionLost);
        Assert.Equal("ORA-12170", error.ErrorCode);
    }

    private ExplorerSession Explorer(StandIn first, StandIn next) => new(first.Connection, _ =>
    {
        Interlocked.Increment(ref _opened);
        return Task.FromResult(next.Connection);
    }, _time);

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

        private StandIn(Func<StandIn, CancellationToken, Task<IReadOnlyList<TableSummary>>> read)
        {
            var reader = Substitute.For<ISchemaReader>();
            reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                Interlocked.Increment(ref _calls);
                return read(this, call.ArgAt<CancellationToken>(1));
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
        public static StandIn Hanging() => new(async (self, _) =>
        {
            await self._closed.Task;
            throw new OperationCanceledException("The session was closed.");
        });

        public static StandIn Answering() => new((_, _) => Task.FromResult<IReadOnlyList<TableSummary>>([Kunden]));

        /// <summary>Runs until cancelled, then ends like a command the server cancelled.</summary>
        public static StandIn AnsweringTheCancel() => new(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return [];
        });
    }
}
