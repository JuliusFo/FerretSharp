using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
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

    /// <summary>Code review R13, 4: locking asked whether to drop changes and dropped none.</summary>
    [Fact]
    public async Task Locking_a_lost_workspace_asks_nothing_and_keeps_its_changes()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP", ConnectionKind.Prod));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.UnlockAsync(id, TestContext.Current.CancellationToken);
        _app.AddPendingWork(scope);
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.LockAsync(id);

        Assert.Null(Lifecycle.ConfirmDrop);
        Assert.Null(Lifecycle.PendingLeave);
        Assert.Single(_app.Editing.WithWork());
    }

    /// <summary>Code review R13, 6: a value typed in the form of another window answered to that window only, and went unsaid.</summary>
    [Fact]
    public async Task A_value_typed_in_the_window_of_the_connection_counts_from_every_window()
    {
        var other = _app.OpenWindow();
        var scope = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        tab.Changes!.Clear();
        other.State.TypedValuesOf += t => t == tab;
        scope.Active.ReportLost(TestApp.LostError());

        await Lifecycle.ReconnectInPlaceAsync(scope); // the rollout dialog of the main window

        Assert.Equal(1, Assert.Single(Lifecycle.ConfirmDrop!.Items).Drafts);
    }

    /// <summary>
    /// Code review R13, 9: an import made two open connections safer. The offer for the second lay over the question about the
    /// work of the first, and answering it replaced that question: the first stayed unprotected unsaid.
    /// </summary>
    [Fact]
    public async Task The_next_offer_to_reconnect_waits_for_the_question_of_the_one_before()
    {
        var first = await _app.OpenAsync(TestApp.Profile("A"));
        var second = await _app.OpenAsync(TestApp.Profile("B"));
        _app.AddPendingWork(first);
        _app.Shell.OfferReconnects([first.Profile!, second.Profile!], [first.Profile! with { ReadOnly = true }, second.Profile! with { ReadOnly = true }]);
        Assert.Equal(first.Id, Lifecycle.ReconnectOffer?.Id);

        await Lifecycle.ReconnectChangedAsync(Lifecycle.ReconnectOffer!);

        Assert.NotNull(Lifecycle.PendingLeave);
        Assert.Null(Lifecycle.ReconnectOffer);
        Lifecycle.CancelLeave();
        Assert.Equal(second.Id, Lifecycle.ReconnectOffer?.Id);
    }

    /// <summary>
    /// Asking the window whether a value is typed takes a moment: the second click of a double click on "Connect again" took away the
    /// offer of the next connection, which went on with the settings of before (review of the last fixes, 3).
    /// </summary>
    [Fact]
    public async Task A_double_click_on_connect_again_leaves_the_next_offer()
    {
        var first = await _app.OpenAsync(TestApp.Profile("A"));
        var second = await _app.OpenAsync(TestApp.Profile("B"));
        var typing = new TaskCompletionSource<bool>();
        _app.Window.Typing = () => typing.Task;
        _app.Shell.OfferReconnects([second.Profile!, first.Profile!], [second.Profile! with { ReadOnly = true }, first.Profile! with { ReadOnly = true }]);
        var offer = Lifecycle.ReconnectOffer!;

        using var ui = new UiThread(); // the clicks wait for files, too: without it both would go on side by side
        var clicks = ui.RunAsync(() => Task.WhenAll(Lifecycle.ReconnectChangedAsync(offer), Lifecycle.ReconnectChangedAsync(offer)));
        typing.SetResult(false);
        await clicks.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        Assert.Equal(offer.Id == first.Id ? second.Id : first.Id, Lifecycle.ReconnectOffer?.Id);
    }

    /// <summary>Review 3.83.0 windows, C9.</summary>
    [Fact]
    public async Task Written_changes_of_a_lost_connection_are_named_before_they_go()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(_app.WorkspaceOf(scope)));
        scope.Active.ReportLost(TestApp.LostError());

        await _app.Lifecycle.ReconnectInPlaceAsync(scope);

        Assert.Equal(1, Assert.Single(_app.Lifecycle.ConfirmDrop!.Items).Summary.Flushed);
    }

    /// <summary>Review 3.83.0 windows, C4.</summary>
    [Fact]
    public async Task Showing_a_connection_found_lost_drops_nothing_and_leaves_reconnecting_to_its_banner()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        await _app.OpenAsync(TestApp.Profile("Dev")); // shown
        test.Active.ReportLost(TestApp.LostError());

        await _app.Lifecycle.ConnectAsync(test.Profile!); // a click in the switcher

        Assert.Same(test, _app.Window.Current);
        Assert.NotNull(test.Lost);
        Assert.Single(_app.Editing.WithWork());
    }

    /// <summary>Review 3.83.0 windows, C9.</summary>
    [Fact]
    public async Task Disconnecting_a_lost_connection_forgets_its_writes_and_waiting_questions()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        var operation = Assert.Single(tab.Changes!.PendingOperations());
        Assert.True(await _app.Editing.FlushAsync(_app.WorkspaceOf(scope)));
        lock (_app.Shell.Work.Halts)
        {
            _app.Shell.Work.Halts.Add(new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, new ConcurrencyConflictException(operation, []), null));
        }

        scope.Active.ReportLost(TestApp.LostError());
        await _app.Lifecycle.DisconnectAsync(scope);
        await _app.Lifecycle.DropAndContinueAsync();

        Assert.False(_app.Editing.History.Knows(tab.WorkspaceId));
        Assert.Null(_app.Editing.Halt); // its dialog would stand in every window
    }

    /// <summary>Deep review 3.84.0 write path, C: agreed to with one written row, not with two.</summary>
    [Fact]
    public async Task Agreeing_to_drop_written_rows_does_not_cover_more_of_them()
    {
        var workspace = _app.WorkspaceOf(await _app.OpenAsync(TestApp.Profile("Test")));
        LostWorkItem Written(int rows) => new(workspace, new EditSummary(0, rows, null, []), [], Committing: false);

        Assert.True(Written(2).Covers(Written(1)));
        Assert.False(Written(1).Covers(Written(2)));
    }
}
