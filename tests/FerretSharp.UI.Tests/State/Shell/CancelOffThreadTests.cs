using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Cancelling on a pool thread (review 3.54.0, A3): the caller does not wait for it, and a freed source is no error.</summary>
public sealed class CancelOffThreadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_caller_does_not_wait_for_the_cancel_and_a_freed_source_is_no_error()
    {
        using var source = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // A break that blocks (ODP.NET over a silent VPN): run on the caller's thread, Run would never return.
        source.Token.Register(() =>
        {
            entered.TrySetResult();
            release.Wait(Wait.Limit, Ct); // never past the limit: a regression fails instead of hanging the run (review 3.70.0, C9)
        });

        CancelOffThread.Run(source);

        await entered.Task.WaitAsync(Wait.Limit, Ct);
        release.Set();

        var freed = new CancellationTokenSource();
        freed.Dispose();
        CancelOffThread.Run(freed);
        CancelOffThread.Run(null);
    }

    /// <summary>Review 3.83.0 windows, A9: freed after the cancel, never instead of it – the read would go on.</summary>
    [Fact]
    public async Task A_view_that_goes_cancels_first_and_then_frees()
    {
        var source = new CancellationTokenSource();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Token.Register(cancelled.SetResult);

        CancelOffThread.End(source);

        await cancelled.Task.WaitAsync(Wait.Limit, Ct);
        await Wait.UntilAsync(() => Record.Exception(() => source.Token) is ObjectDisposedException, "freed");
    }
}
