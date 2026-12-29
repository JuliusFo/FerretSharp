using FerretSharp.Core.Oracle;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.Oracle;

/// <summary>
/// The session gate without a database (R3b): until then the trickiest part of the session – one caller at a time,
/// closing that lets everyone go, work that ignores its cancel – could only be reproduced by hand with a TCP proxy.
/// </summary>
public sealed class SessionGateTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SessionGate Gate(Func<Exception, Exception?>? translate = null, Action? released = null) =>
        new(translate ?? (_ => null), released);

    [Fact]
    public async Task One_caller_at_a_time()
    {
        var gate = Gate();
        var first = new TaskCompletionSource<int>();
        var running = gate.RunAsync(() => first.Task, Ct);
        var secondStarted = false;

        var second = gate.RunAsync(() =>
        {
            secondStarted = true;
            return Task.FromResult(2);
        }, Ct);

        // Waiting for the taken gate returns unfinished at once: the work runs only after the first call released it – no
        // fixed wait, which passed under load also when the work started too early (review 3.40.0, C8).
        Assert.False(second.IsCompleted);
        Assert.False(secondStarted);
        Assert.True(gate.IsBusy);

        first.SetResult(1);
        Assert.Equal(1, await running);
        Assert.Equal(2, await second);
        Assert.False(gate.IsBusy);
    }

    [Fact]
    public async Task Errors_of_the_work_are_translated()
    {
        var gate = Gate(ex => ex is TimeoutException ? new InvalidDataException("translated", ex) : null);

        var translated = await Assert.ThrowsAsync<InvalidDataException>(() => gate.RunAsync<int>(() => throw new TimeoutException(), Ct));
        await Assert.ThrowsAsync<FormatException>(() => gate.RunAsync<int>(() => throw new FormatException(), Ct));

        Assert.IsType<TimeoutException>(translated.InnerException);
        Assert.False(gate.IsBusy);
    }

    [Fact]
    public async Task Closing_lets_waiting_callers_go_at_once()
    {
        var gate = Gate();
        var hold = new TaskCompletionSource<int>();
        var running = gate.RunAsync(() => hold.Task, Ct);
        var waiting = gate.RunAsync(() => Task.FromResult(2), Ct);

        await gate.BeginCloseAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Wait.Limit, Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Wait.Limit, Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.RunAsync(() => Task.FromResult(3), Ct).WaitAsync(Wait.Limit, Ct));
        hold.SetResult(1);
    }

    /// <summary>
    /// Work that ignores the cancel (a command on a VPN that went silent): its caller is let go, but the work keeps the gate
    /// until it really ends – closing cannot take it meanwhile – and releases it then.
    /// </summary>
    [Fact]
    public async Task Work_that_ignores_the_cancel_keeps_the_gate_until_it_ends()
    {
        var releases = 0;
        var gate = Gate(released: () => Interlocked.Increment(ref releases));
        var hangs = new TaskCompletionSource<int>();
        var started = new TaskCompletionSource();
        var caller = gate.RunAsync(() =>
        {
            started.SetResult();
            return hangs.Task;
        }, CancellationToken.None);
        await started.Task.WaitAsync(Wait.Limit, Ct);

        await gate.BeginCloseAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.WaitAsync(TimeSpan.FromSeconds(2), Ct));
        using (var limit = new CancellationTokenSource(Short))
        {
            Assert.False(await gate.EnterAfterCloseAsync(limit.Token));
        }

        Assert.True(gate.IsBusy);

        hangs.SetException(new IOException("the connection finally gave up")); // observed, not thrown anywhere
        using var again = new CancellationTokenSource(Wait.Limit);
        Assert.True(await gate.EnterAfterCloseAsync(again.Token));
        Assert.Equal(1, releases);
        gate.Release();
    }

    /// <summary>
    /// Backlog 2026-12-22: over a line gone silent, closing waited its limit for the running command and once more for rollback
    /// and close. Both share one limit; what is not done by then goes on, in the same order and holding the gate.
    /// </summary>
    [Fact]
    public async Task Closing_takes_one_limit_for_the_running_work_and_the_close_together()
    {
        var time = new FakeTimeProvider();
        var gate = Gate();
        var work = new TaskCompletionSource<int>();
        var started = new TaskCompletionSource();
        var caller = gate.RunAsync(() =>
        {
            started.SetResult();
            return work.Task;
        }, CancellationToken.None);
        await started.Task.WaitAsync(Wait.Limit, Ct);
        var closeStarted = new TaskCompletionSource();
        var close = new TaskCompletionSource();
        var cancelled = false;

        var closing = gate.CloseAsync(TimeSpan.FromSeconds(10), time, () => cancelled = true, () =>
        {
            closeStarted.SetResult();
            return close.Task;
        }, () => throw new InvalidOperationException("the work ended in time"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.WaitAsync(Wait.Limit, Ct));
        await Wait.UntilAsync(() => cancelled, "the cancel of the work");
        time.Advance(TimeSpan.FromSeconds(9));
        Assert.False(closeStarted.Task.IsCompleted); // never beside the work
        work.SetResult(1);
        await closeStarted.Task.WaitAsync(Wait.Limit, Ct);
        Assert.False(closing.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));

        await closing.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(gate.IsBusy); // the close goes on in the background
        close.SetResult();
        await Wait.UntilAsync(() => !gate.IsBusy, "the gate released after the close");
    }

    /// <summary>
    /// Review 3.44.0, C7. The work ends with an error as the close begins, not after it: later the caller is gone already, and the test said nothing
    /// (deep review 3.86.0 connection-sessions, C9). Both end first now and then, so more than once.
    /// </summary>
    [Fact]
    public async Task An_error_while_closing_is_the_closing_not_a_failure()
    {
        for (var i = 0; i < 100; i++)
        {
            var gate = Gate(ex => ex is OperationCanceledException ? null : new InvalidDataException("would look like a lost connection", ex));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.RunAsync<int>(() =>
            {
                _ = gate.BeginCloseAsync();
                return Task.FromException<int>(new IOException("connection closed under the command"));
            }, Ct));
        }
    }

    [Fact]
    public async Task Cancelling_one_caller_while_waiting_leaves_the_gate_usable()
    {
        var gate = Gate();
        var hold = new TaskCompletionSource<int>();
        var running = gate.RunAsync(() => hold.Task, Ct);
        using var cancel = new CancellationTokenSource();
        var waiting = gate.RunAsync(() => Task.FromResult(2), cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        hold.SetResult(1);
        Assert.Equal(1, await running);
        Assert.Equal(3, await gate.RunAsync(() => Task.FromResult(3), Ct));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C9.</summary>
    [Fact]
    public async Task Work_that_never_ends_is_closed_under()
    {
        var time = new FakeTimeProvider();
        var gate = Gate();
        var started = new TaskCompletionSource();
        var caller = gate.RunAsync(() =>
        {
            started.SetResult();
            return new TaskCompletionSource<int>().Task;
        }, CancellationToken.None);
        await started.Task.WaitAsync(Wait.Limit, Ct);
        var under = new TaskCompletionSource();
        var closing = gate.CloseAsync(TimeSpan.FromSeconds(10), time, () => { }, () => throw new InvalidOperationException(), () => { under.TrySetResult(); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.WaitAsync(Wait.Limit, Ct));
        time.Advance(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(Wait.Limit, Ct);
        await under.Task.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A4: over a silent line ODP.NET sometimes blocks in the call itself instead of returning a task. Then
    /// closing let nobody go, and a caller's limit never began.
    /// </summary>
    [Fact]
    public async Task Work_that_blocks_in_the_call_itself_holds_neither_the_caller_nor_the_close()
    {
        var gate = Gate();
        using var release = new ManualResetEventSlim();
        try
        {
            var calling = Task.Run(() => gate.RunAsync(() =>
            {
                release.Wait(Wait.Limit);
                return Task.FromResult(1);
            }, Ct), Ct);
            await Wait.UntilAsync(() => gate.IsBusy, "the work");

            await gate.BeginCloseAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calling.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>Code review R37, 3: the caller heard "closed", and what it had asked for – also DDL – ran after that.</summary>
    [Fact]
    public async Task Work_does_not_start_once_the_close_began()
    {
        var late = 0;
        for (var i = 0; i < 500; i++)
        {
            var gate = Gate();
            var caller = gate.RunAsync(() =>
            {
                late += gate.IsClosed ? 1 : 0;
                return Task.FromResult(1);
            }, Ct);
            await gate.CloseAsync(TimeSpan.FromSeconds(10), TimeProvider.System, () => { }, () => Task.CompletedTask, () => Task.CompletedTask);
            await Record.ExceptionAsync(() => caller);
        }

        Assert.InRange(late, 0, 100); // without the look about every second; the close may still begin between the look and the work
    }
}
