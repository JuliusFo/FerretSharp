using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.83.0, A2: with a lost connection only its transaction is gone. What the app still holds – pending changes, drafts
/// – went away with "Reconnect" or "Disconnect" without a word; now it is named first.
/// </summary>
public sealed class LostWorkTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private WorkspaceLifecycle Lifecycle => _app.Lifecycle;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task<ConnectionScope> LostAsync(Action<ConnectionScope>? before = null)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        before?.Invoke(scope);
        Assert.True(scope.Active.ReportLost(TestApp.LostError()));
        return scope;
    }

    public enum Way
    {
        Banner,
        Dialog,
        Disconnect,
    }

    private Task GoAsync(Way way, ConnectionScope scope) => way switch
    {
        Way.Banner => Lifecycle.ReconnectAsync(scope.Profile!),
        Way.Dialog => Lifecycle.ReconnectInPlaceAsync(scope), // the rollout, the DDL of a comparison
        _ => Lifecycle.DisconnectAsync(scope),
    };

    [Theory]
    [InlineData(Way.Banner)]
    [InlineData(Way.Dialog)]
    [InlineData(Way.Disconnect)]
    public async Task Pending_changes_are_named_before_they_are_dropped(Way way)
    {
        var scope = await LostAsync(s => _app.AddPendingWork(s));

        await GoAsync(way, scope);

        var item = Assert.Single(Lifecycle.ConfirmDrop!.Items);
        Assert.Equal((1, 0, false), (item.Summary.Pending, item.Drafts, item.Committing));
        Assert.NotNull(scope.Lost);
        Lifecycle.CancelConfirmation();
        Assert.Single(_app.Editing.WithWork()); // kept, to be copied out

        await GoAsync(way, scope);
        await Lifecycle.DropAndContinueAsync();

        Assert.Null(Lifecycle.ConfirmDrop);
        Assert.Empty(_app.Editing.WithWork());
        Assert.Equal(way == Way.Disconnect, _app.Hub.Find(scope.Id) is null);
        await Wait.UntilAsync(() => way == Way.Disconnect || scope.Active is { IsConnected: true, Lost: null }, "connected again");
    }

    [Fact]
    public async Task A_table_draft_counts_and_without_work_nothing_is_asked()
    {
        var scope = await LostAsync(_ =>
        {
            _app.Shell.OpenNewTable("APP_USER")!.Designer.AddColumn().Name = "PLZ";
        });

        await Lifecycle.ReconnectInPlaceAsync(scope);

        Assert.Equal(1, Assert.Single(Lifecycle.ConfirmDrop!.Items).Drafts);
        await Lifecycle.DropAndContinueAsync();
        _app.Pump();
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.ReconnectInPlaceAsync(scope);

        Assert.Null(Lifecycle.ConfirmDrop);
        Assert.Null(scope.Lost);
    }

    /// <summary>The COMMIT hung as the connection was lost: whether it arrived is not known, and the question says so.</summary>
    [Fact]
    public async Task A_commit_on_its_way_is_named()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        var committing = new TaskCompletionSource();
        var hang = new TaskCompletionSource();
        _app.OnCommit = () =>
        {
            committing.SetResult();
            return hang.Task;
        };
        var commit = _app.Editing.CommitAsync(_app.WorkspaceOf(scope));
        await committing.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.ReconnectAsync(scope.Profile!);

        Assert.True(Assert.Single(Lifecycle.ConfirmDrop!.Items).Committing);
        hang.SetResult();
        await commit;
    }

    /// <summary>Answered late: the connection is back meanwhile, its new work stays.</summary>
    [Fact]
    public async Task An_answer_after_the_connection_came_back_drops_nothing()
    {
        var scope = await LostAsync(s => _app.AddPendingWork(s));
        await Lifecycle.ReconnectInPlaceAsync(scope);
        await Lifecycle.ReconnectByItselfAsync(scope);
        _app.Pump();
        _app.AddPendingWork(scope);
        var attempts = _app.OpenAttempts;

        await Lifecycle.DropAndContinueAsync();

        Assert.Single(_app.Editing.WithWork());
        Assert.Equal(attempts, _app.OpenAttempts);
    }

    /// <summary>Review 3.83.0, C1: disconnecting one connection asks about its uncommitted work, as a group does.</summary>
    [Fact]
    public async Task Disconnecting_one_connection_asks_about_its_work()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(scope);

        await Lifecycle.DisconnectAsync(scope);

        Assert.NotNull(Lifecycle.PendingLeave);
        Assert.Same(scope, _app.Hub.Find(scope.Id));
    }

    /// <summary>Review 3.83.0, C12: after reconnecting, the history knows nothing of the lost transaction.</summary>
    [Fact]
    public async Task Reconnecting_forgets_the_writes_of_the_lost_transaction()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(_app.Editing.History.Knows(workspace.WorkspaceId));
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.ReconnectInPlaceAsync(scope);
        await Lifecycle.DropAndContinueAsync();

        Assert.False(_app.Editing.History.Knows(workspace.WorkspaceId));
    }

    /// <summary>
    /// Review 3.83.0, C4: reconnecting by itself takes the profile as saved since – made read-only while the offer to reconnect
    /// was declined, the new session is locked.
    /// </summary>
    [Fact]
    public async Task Reconnecting_by_itself_takes_the_profile_as_saved_since()
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = TestApp.Profile("Test");
        await _app.Connections.SaveAsync(profile, "pw", ct);
        var scope = await _app.OpenAsync(profile);
        await _app.Connections.SaveAsync(profile with { ReadOnly = true }, null, ct);
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.ReconnectByItselfAsync(scope);

        Assert.True(scope.Active.IsConnected);
        Assert.False(scope.Workspaces.IsWritable(scope.Workspaces.Active!.Id));
    }
}
