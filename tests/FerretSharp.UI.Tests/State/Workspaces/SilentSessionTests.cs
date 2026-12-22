using FerretSharp.Core.Connections;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.83.0, A5: a cancelled call the database does not answer holds the workspace's session, whatever it was – a count,
/// a LOB, unlocking. Everything behind it waited, and "Disconnect session" appeared only for the call that hung itself.
/// </summary>
public sealed class SilentSessionTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    [Fact]
    public async Task A_cancel_unanswered_past_its_grace_counts_as_stuck()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.GetDataAsync(id, TestContext.Current.CancellationToken);
        Assert.Null(_app.Editing.StuckIn(id));

        _app.SilentSince = _app.Time.GetUtcNow();
        Assert.Equal(SessionWaits.CancelGrace, _app.Editing.StuckIn(id));
        Assert.False(_app.Editing.IsStuck(id));

        _app.Time.Advance(SessionWaits.CancelGrace);
        Assert.True(_app.Editing.IsStuck(id));

        using var running = _app.Editing.TryBegin(id, WorkKind.Statement).Run; // just started: the older of the two counts
        Assert.True(_app.Editing.IsStuck(id));
    }

    [Fact]
    public async Task Unlocking_that_hangs_can_be_given_up()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP", ConnectionKind.Prod));
        var id = scope.Workspaces.Active!.Id;
        var hang = new TaskCompletionSource();
        _app.HangUnlock = hang.Task;

        var unlocking = _app.Lifecycle.UnlockAsync(id);
        Assert.False(_app.Editing.IsStuck(id));
        _app.Time.Advance(SessionWaits.StuckAfter);

        Assert.True(_app.Editing.IsStuck(id));
        await _app.Lifecycle.RequestResetSession(id);
        Assert.Equal(id, _app.Lifecycle.ConfirmReset);
        hang.SetCanceled(TestContext.Current.CancellationToken); // as the closed session ends it
        await unlocking;
        Assert.False(scope.Workspaces.IsUnlocked(id));
        Assert.False(_app.Editing.IsStuck(id));
    }

    /// <summary>
    /// Review 3.83.0, A15: closing a workspace waits for its session, seconds on a silent path. Opened again meanwhile, what it
    /// writes from then on stays known.
    /// </summary>
    [Fact]
    public async Task A_workspace_opened_again_while_it_still_closes_keeps_its_new_history()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var first = scope.Workspaces.Active!.Id;
        await scope.Workspaces.CreateAsync();
        _app.Pump();
        await scope.Workspaces.GetDataAsync(first, TestContext.Current.CancellationToken);
        var closing = new TaskCompletionSource();
        _app.OnClose = () => closing.Task;

        var close = _app.Lifecycle.CloseWorkspaceAsync(first);
        await scope.Workspaces.ReopenAsync(first);
        _app.Pump();
        _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(_app.Shell.FindWorkspace(first)!));
        closing.SetResult();
        await close;

        Assert.True(_app.Editing.History.Knows(first));
    }

    /// <summary>Review 3.83.0, C12: quitting waits only so long for an export that ignores its cancel.</summary>
    [Fact]
    public async Task Quitting_does_not_wait_longer_for_an_export_that_ignores_the_cancel()
    {
        var reads = new BackgroundReads();
        reads.Start("KUNDEN.xlsx", null, workspaceId: Guid.NewGuid());
        await BackgroundReads.CancelAsync(reads.Running, TimeSpan.FromMilliseconds(50)).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Single(reads.Running);
    }
}
