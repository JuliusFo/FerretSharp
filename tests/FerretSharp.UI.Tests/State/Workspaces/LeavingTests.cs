using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Leaving workspaces with open work – disconnecting, closing, quitting (review 3.83.0 windows): the question names all of it, its
/// answer counts for what is open then, and "Cancel" cancels.
/// </summary>
public sealed class LeavingTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private (Task Started, TaskCompletionSource Hang) HoldCommit()
    {
        var started = new TaskCompletionSource();
        var hang = new TaskCompletionSource();
        _app.OnCommit = () =>
        {
            started.TrySetResult();
            return hang.Task;
        };
        return (started.Task, hang);
    }

    /// <summary>A1: the commit hung over a VPN, the user cancelled and worked on – and was disconnected once it came back.</summary>
    [Fact]
    public async Task Cancel_while_committing_does_not_disconnect_later()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        var (started, hang) = HoldCommit();
        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.NotNull(_app.Lifecycle.PendingLeave);
        var leaving = _app.Lifecycle.LeaveAsync(commit: true);
        await started.WaitAsync(Wait.Limit, Ct);

        _app.Lifecycle.CancelLeave();
        hang.SetResult();
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.NotNull(_app.Hub.Find(scope.Id));
    }

    /// <summary>A1: nor is the next workspace committed, nor does the app quit.</summary>
    [Fact]
    public async Task Cancel_while_committing_leaves_the_next_workspace_alone_and_does_not_quit()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        await _app.WriteAsync(a);
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        await _app.WriteAsync(b);
        var (started, hang) = HoldCommit();
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);
        var leaving = _app.Lifecycle.LeaveAsync(commit: true);
        await started.WaitAsync(Wait.Limit, Ct);

        _app.Lifecycle.CancelLeave();
        hang.SetResult();
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.Equal((0, 1), (approved, _app.Editing.WithWork().Count));
    }

    /// <summary>A1: a question asked meanwhile stays.</summary>
    [Fact]
    public async Task The_end_of_one_leave_does_not_take_another_question_away()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        await _app.WriteAsync(a);
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        await _app.WriteAsync(b);
        var (started, hang) = HoldCommit();
        await _app.Lifecycle.DisconnectAsync(a);
        var leaving = _app.Lifecycle.LeaveAsync(commit: true);
        await started.WaitAsync(Wait.Limit, Ct);
        await _app.Lifecycle.RequestExitAsync(() => { });
        var exit = _app.Lifecycle.PendingLeave;

        hang.SetResult();
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.Same(exit, _app.Lifecycle.PendingLeave);
    }

    /// <summary>A2: the question locks only its own window.</summary>
    [Fact]
    public async Task Work_that_came_up_during_the_question_is_not_dropped_by_quitting()
    {
        var other = _app.OpenWindow();
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        _app.AddPendingWork(a);
        var b = await _app.OpenInAsync(other.Window, TestApp.Profile("B"));
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);

        _app.AddPendingWork(b);
        await _app.Lifecycle.LeaveAsync(commit: false);

        Assert.Equal((0, 1), (approved, _app.Editing.WithWork().Count));
    }

    /// <summary>A2: also where nothing but this question looks again – "Disconnect all" of a group.</summary>
    [Fact]
    public async Task Work_that_came_up_during_the_question_is_not_dropped_by_disconnecting_a_group()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        _app.AddPendingWork(a);
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        await _app.Lifecycle.DisconnectAllAsync([a, b], "Gruppe trennen");

        _app.AddPendingWork(b);
        await _app.Lifecycle.LeaveAsync(commit: false);

        Assert.NotNull(_app.Hub.Find(b.Id));
        Assert.Equal([b.Workspaces.Active!.Id], _app.Lifecycle.PendingLeave?.WorkspaceIds);
    }

    /// <summary>A2: what the user agreed to drop is not asked about again, what came up since is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Work_agreed_to_be_dropped_is_asked_about_once(bool more)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(scope);
        scope.Active.ReportLost(TestApp.LostError());
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);
        Assert.Equal(1, Assert.Single(_app.Lifecycle.ConfirmDrop!.Items).Summary.Pending);
        if (more)
        {
            _app.AddPendingWork(scope);
        }

        await _app.Lifecycle.DropAndContinueAsync();

        Assert.Equal((more ? 0 : 1, more ? 2 : null), (approved, _app.Lifecycle.ConfirmDrop?.Items[0].Summary.Pending));
    }

    /// <summary>
    /// Code review R14, 1: the answer counts for what was shown. More in the same workspace – a cell changed in another window – was
    /// committed, also on production, or discarded unseen.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task More_in_a_workspace_than_was_shown_is_asked_about_again(bool commit)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(scope);
        var (commits, approved) = (0, 0);
        _app.OnCommit = () => { commits++; return Task.CompletedTask; };
        await _app.Lifecycle.RequestExitAsync(() => approved++);
        Assert.False(_app.Lifecycle.PendingLeave!.Again);

        _app.AddPendingWork(scope);
        await _app.Lifecycle.LeaveAsync(commit);

        Assert.Equal((0, 0, 2), (commits, approved, _app.Editing.SummaryOf(_app.WorkspaceOf(scope)).Pending));
        Assert.True(_app.Lifecycle.PendingLeave!.Again); // the dialog says why it is there again
        await _app.Lifecycle.LeaveAsync(commit);
        Assert.Equal((commit ? 1 : 0, 1), (commits, approved));
    }

    /// <summary>Code review R14, N1: one change taken back, another one made – the count is the same, the change is not the one shown.</summary>
    [Fact]
    public async Task Another_change_than_the_one_shown_is_asked_about_again()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.AddPendingWork(scope);
        var native = _app.Lifecycle.WatchOpenWork();
        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.False(native());

        tab.Changes!.UndoEdit();
        Assert.Equal(0, tab.Changes.PendingCount);
        _app.AddPendingWork(scope);
        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.True(_app.Lifecycle.PendingLeave?.Again);
        Assert.True(native()); // the question without a page asks the same
    }

    /// <summary>Code review R14, N3: locking takes no value typed in a form, so discarding must not take it along either.</summary>
    [Fact]
    public async Task Locking_with_discard_leaves_what_is_typed_in_a_form()
    {
        var prod = await _app.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        var id = prod.Workspaces.Active!.Id;
        await _app.Lifecycle.UnlockAsync(id);
        await _app.WriteAsync(prod);
        var taken = 0;
        _app.Shell.BeforeWrite += _ => { taken++; return null; };

        await _app.Lifecycle.LockAsync(id);
        await _app.Lifecycle.LeaveAsync(commit: false);

        Assert.Equal((0, false), (taken, prod.Workspaces.IsWritable(id)));
    }

    /// <summary>
    /// Review 3.83.0, A8: disconnecting and closing a workspace ended an export of half an hour without a word. One of another
    /// workspace, or a way out that leaves the session open, asks nothing.
    /// </summary>
    [Theory]
    [InlineData("disconnect")]
    [InlineData("workspace")]
    public async Task Leaving_a_session_an_export_reads_in_asks_first(string way)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.CreateAsync("Zweiter");
        var reads = _app.Shell.BackgroundReads;
        var export = reads.Start("KUNDEN.xlsx", null, workspaceId: id);
        export.Token.Register(() => reads.End(export));
        var elsewhere = reads.Start("ANDERE.xlsx", null, workspaceId: Guid.NewGuid());
        Task LeaveAsync() => way == "disconnect" ? _app.Lifecycle.DisconnectAsync(scope) : _app.Lifecycle.CloseWorkspaceAsync(id);
        bool Left() => way == "disconnect" ? _app.Hub.Find(scope.Id) is null : scope.Workspaces.Open.All(w => w.Id != id);
        var went = false;
        await _app.Lifecycle.GuardAsync("Tabs schließen", [id], () => { went = true; return Task.CompletedTask; });
        Assert.True(went); // the export goes on without the tabs

        await LeaveAsync();
        Assert.Equal([export], _app.Lifecycle.ConfirmStopExports?.Exports);
        _app.Lifecycle.KeepExporting();
        Assert.False(Left());
        Assert.Null(export.CancelledAt);

        await LeaveAsync();
        await _app.Lifecycle.StopExportsAsync().WaitAsync(Wait.Limit, Ct);

        Assert.True(Left());
        Assert.Equal([elsewhere], reads.Running);
    }

    /// <summary>Code review R14, N2: only the exports the question named are stopped; another one is asked about.</summary>
    [Fact]
    public async Task An_export_started_during_the_question_is_not_cancelled_with_the_others()
    {
        var reads = _app.Shell.BackgroundReads;
        var named = reads.Start("A.xlsx", null);
        named.Token.Register(() => reads.End(named));
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);
        var later = reads.Start("B.xlsx", null);

        await _app.Lifecycle.StopExportsAsync().WaitAsync(Wait.Limit, Ct);

        Assert.Null(later.CancelledAt);
        Assert.Equal([later], _app.Lifecycle.ConfirmStopExports?.Exports);
        Assert.Equal(0, approved);
    }

    /// <summary>Code review R14, 1: a value typed in a form of another window since is not yet a pending change, but the commit would take it along.</summary>
    [Fact]
    public async Task A_value_typed_in_a_form_since_is_asked_about_too()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        await _app.WriteAsync(test);
        await _app.Lifecycle.RequestExitAsync(() => { });
        var typed = true;
        other.State.BeforeWrite += _ =>
        {
            if (typed)
            {
                typed = false;
                _app.AddPendingWork(test); // as the form does with a valid value
            }

            return null;
        };

        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.True(_app.Lifecycle.PendingLeave!.Again);
        Assert.Equal(1, _app.Editing.SummaryOf(_app.WorkspaceOf(test)).Pending);
    }

    /// <summary>Code review R14, 2: a commit takes a minute over a VPN, and the other windows go on.</summary>
    [Theory]
    [InlineData("export")]
    [InlineData("rollout")]
    [InlineData("typing")]
    public async Task What_starts_during_the_question_holds_up_quitting_as_before_it(string what)
    {
        var other = _app.OpenWindow();
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);

        switch (what)
        {
            case "export": _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null); break;
            case "rollout": _app.SchemaRunRunning = true; break;
            default: other.Window.Typing = () => Task.FromResult(true); break;
        }

        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Equal((0, what == "export", what == "rollout"), (approved, _app.Lifecycle.ConfirmStopExports is not null, _app.Lifecycle.ExitBlockedByRun));
    }

    /// <summary>Code review R14, 8: a page that fails to answer kept the app from ever closing.</summary>
    [Fact]
    public async Task A_page_that_cannot_be_asked_does_not_hold_up_quitting()
    {
        _app.OpenWindow().Window.Typing = () => throw new InvalidOperationException("shortcuts.js");
        var approved = 0;

        await _app.Lifecycle.RequestExitAsync(() => approved++);

        Assert.Equal(1, approved);
    }

    /// <summary>Code review R14, 2: a table draft agreed to be dropped, or an export that hangs, does not ask for ever.</summary>
    [Fact]
    public async Task Quitting_comes_to_an_end_with_a_draft_and_an_export_that_hangs()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        _app.Shell.OpenNewTable("APP_USER")!.Designer.AddColumn().Name = "PLZ";
        _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null); // never ends
        var approved = 0;
        await _app.Lifecycle.RequestExitAsync(() => approved++);

        await _app.Lifecycle.StopExportsAsync().WaitAsync(Wait.Limit, Ct);
        await _app.Lifecycle.DropAndContinueAsync();
        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Equal(1, approved);
    }

    /// <summary>A5, A2: a draft is dropped with the user's word, the changes beside it are committed – in one go.</summary>
    [Fact]
    public async Task A_draft_and_changes_are_asked_about_one_after_the_other()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        _app.Shell.OpenNewTable("APP_USER")!.Designer.AddColumn().Name = "PLZ";

        await _app.Lifecycle.DisconnectAsync(scope);
        var item = Assert.Single(_app.Lifecycle.ConfirmDrop!.Items);
        Assert.Equal((1, 0, false), (item.Drafts, item.Summary.Flushed, item.IsLost));
        await _app.Lifecycle.DropAndContinueAsync();
        Assert.NotNull(_app.Lifecycle.PendingLeave);
        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Null(_app.Hub.Find(scope.Id));
        Assert.Null(_app.Lifecycle.ConfirmDrop);
    }

    /// <summary>A5: closing the tab asked about the draft, every other way out dropped it.</summary>
    [Theory]
    [InlineData("exit")]
    [InlineData("disconnect")]
    [InlineData("workspace")]
    public async Task A_table_draft_is_asked_about(string way)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var first = scope.Workspaces.Active!.Id;
        await scope.Workspaces.CreateAsync("Zwei");
        scope.Workspaces.Activate(first);
        _app.Pump();
        _app.Shell.OpenNewTable("APP_USER")!.Designer.AddColumn().Name = "PLZ";

        switch (way)
        {
            case "exit":
                Assert.False(_app.Lifecycle.CanExit);
                break;
            case "disconnect":
                await _app.Lifecycle.DisconnectAsync(scope);
                Assert.NotNull(_app.Hub.Find(scope.Id));
                break;
            default:
                await _app.Lifecycle.CloseWorkspaceAsync(first);
                Assert.True(scope.Workspaces.Find(first)!.IsOpen);
                break;
        }
    }

    /// <summary>A5: nor did a value typed in a form count.</summary>
    [Fact]
    public async Task A_value_typed_in_the_form_is_asked_about_before_quitting()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        _app.Shell.TypedValuesOf += t => t == tab;

        Assert.False(_app.Lifecycle.CanExit);
    }

    /// <summary>A5: an invalid value the user agreed to drop no longer stops the commit; without that it does.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_invalid_value_stops_the_commit_unless_it_was_dropped(bool named)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        _app.Shell.BeforeWrite += _ => "Kein gültiges Datum.";
        _app.Shell.TypedValuesOf += t => named && t == tab;

        await _app.Lifecycle.DisconnectAsync(scope);
        if (named)
        {
            await _app.Lifecycle.DropAndContinueAsync();
        }

        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Equal(named, _app.Hub.Find(scope.Id) is null);
    }

    /// <summary>A6: DDL runs outside a transaction, so nothing seemed open.</summary>
    [Theory]
    [InlineData("exit")]
    [InlineData("disconnect")]
    public async Task Running_ddl_holds_up_leaving(string way)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        using var run = _app.Editing.TryBegin(scope.Workspaces.Active!.Id, WorkKind.Ddl).Run;
        Assert.NotNull(run);

        if (way == "exit")
        {
            Assert.False(_app.Lifecycle.CanExit);
            return;
        }

        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.NotNull(_app.Hub.Find(scope.Id));
        run.Dispose(); // it ended: nothing left to decide
        await _app.Lifecycle.LeaveAsync(commit: true);
        Assert.Null(_app.Hub.Find(scope.Id));
    }

    /// <summary>A8: the form of another window was not asked, and its value was missing in what was committed.</summary>
    [Fact]
    public async Task A_typed_value_in_another_window_is_taken_before_quitting_commits()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        await _app.WriteAsync(test);
        other.State.BeforeWrite += _ => "Kein gültiges Datum.";
        var approved = 0;

        await _app.Lifecycle.RequestExitAsync(() => approved++);
        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Equal(0, approved);
    }

    /// <summary>A8: the tabs in the other window went on showing what was rolled back.</summary>
    [Fact]
    public async Task A_rollback_from_another_window_reloads_the_tabs()
    {
        var other = _app.OpenWindow();
        await _app.OpenAsync(TestApp.Profile("Dev"));
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        await _app.WriteAsync(test);
        var reloads = 0;
        other.State.TabCommandRequested += (_, command) => reloads += command == TabCommand.Reload ? 1 : 0;

        Assert.True(await _app.Editing.RollbackAsync(_app.WorkspaceOf(test)));

        Assert.NotEqual(0, reloads);
    }

    /// <summary>A20: disconnected from another window and opened again while the question waited.</summary>
    [Fact]
    public async Task The_answer_does_not_reach_the_connection_opened_anew()
    {
        var other = _app.OpenWindow();
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        await _app.WriteAsync(scope);
        await _app.Lifecycle.DisconnectAsync(scope);
        await _app.Hub.CloseAsync(scope);
        _app.Pump();
        var again = await _app.OpenInAsync(other.Window, profile);
        await _app.WriteAsync(again);

        await _app.Lifecycle.LeaveAsync(commit: false);

        Assert.NotEmpty(again.Workspaces.ActionsOf(again.Workspaces.Active!.Id));
        Assert.NotEmpty(_app.Shell.AllWorkspaces);
    }

    /// <summary>A20: nor is what was pending in the tabs of then written and committed on the new session.</summary>
    [Fact]
    public async Task Pending_changes_of_then_are_not_committed_on_the_connection_opened_anew()
    {
        var other = _app.OpenWindow();
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        _app.AddPendingWork(scope);
        var commits = 0;
        _app.OnCommit = () => { commits++; return Task.CompletedTask; };
        await _app.Lifecycle.DisconnectAsync(scope);
        await _app.Hub.CloseAsync(scope);
        _app.Pump();
        await _app.OpenInAsync(other.Window, profile);

        await _app.Lifecycle.LeaveAsync(commit: true);

        Assert.Equal(0, commits);
    }

    /// <summary>
    /// Code review of R28, 9: deleted here, saved again with its id from a dialog open in another window – no history until the restart.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_deleted_connection_saved_again_keeps_a_history(bool inBackground)
    {
        var profile = TestApp.Profile("Test");
        _app.Secrets.SetPassword(profile.Id, "pw");
        await _app.Connections.SaveAsync(profile, "pw", Ct);
        await _app.Lifecycle.DeleteAsync(profile);
        await _app.Connections.SaveAsync(profile, "pw", Ct);

        await (inBackground ? _app.Lifecycle.ConnectInBackgroundAsync(profile) : _app.Lifecycle.ConnectAsync(profile));
        await _app.History.AddAsync(profile.Id, new SqlHistoryEntry("SELECT 1 FROM dual", DateTimeOffset.Now, TimeSpan.Zero, 1, false, false, null, []), Ct);

        Assert.Single(await _app.History.LoadAsync(profile.Id, Ct));
    }

    /// <summary>A20: closing took seconds over a silent VPN.</summary>
    [Fact]
    public async Task Deleting_does_not_take_a_connection_opened_again_meanwhile()
    {
        var profile = TestApp.Profile("Test");
        await _app.OpenAsync(profile);
        var closing = new TaskCompletionSource();
        _app.OnClose = () => closing.Task;
        var deleting = _app.Lifecycle.DeleteAsync(profile);
        var again = await _app.OpenAsync(profile);

        _app.OnClose = null;
        closing.SetResult();
        await deleting.WaitAsync(Wait.Limit, Ct);

        Assert.Same(again, _app.Hub.Find(profile.Id));
        Assert.Contains(_app.WorkspaceStore.Saved.Values, w => w.ConnectionId == profile.Id);
    }

    /// <summary>A22: "Discard" hung, "Disconnect session" discarded what it should – and leaving ended there.</summary>
    [Fact]
    public async Task A_rollback_cut_off_goes_on_with_leaving()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(scope.Workspaces.Active!.Id, Ct);
        var rollingBack = new TaskCompletionSource();
        var hang = new TaskCompletionSource();
        editor.HoldRollback = () =>
        {
            rollingBack.SetResult();
            return hang.Task;
        };
        await _app.Lifecycle.DisconnectAsync(scope);
        var leaving = _app.Lifecycle.LeaveAsync(commit: false);
        await rollingBack.Task.WaitAsync(Wait.Limit, Ct);

        await _app.Lifecycle.RequestResetSession(scope.Workspaces.Active!.Id);
        hang.SetResult();
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.Null(_app.Hub.Find(scope.Id));
    }

    /// <summary>
    /// R26, 5: a question locks only its own window. What was typed meanwhile into a cell of a tab in a window of its own went without a
    /// word once the question was answered; quitting asked again already.
    /// </summary>
    [Theory]
    [InlineData("disconnect")]
    [InlineData("delete")]
    [InlineData("reconnect changed")]
    [InlineData("close pinned")]
    public async Task A_value_typed_while_the_question_was_open_keeps_the_connection(string way)
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var id = scope.Workspaces.Active!.Id;
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        var satellite = _app.Shell.ShowInOwnWindow(tab)!;
        var typing = false;
        satellite.Typing = () => Task.FromResult(typing);
        if (way == "close pinned")
        {
            await scope.Workspaces.CreateAsync();
            _app.Pump();
            scope.Workspaces.SetPinned(id, true);
        }
        else
        {
            _app.Shell.OpenNewTable("APP_USER")!.Designer.AddColumn().Name = "PLZ";
        }

        async Task LeaveAsync()
        {
            await (way switch
            {
                "disconnect" => _app.Lifecycle.DisconnectAsync(scope),
                "delete" => _app.Lifecycle.DeleteAsync(profile),
                "reconnect changed" => _app.Lifecycle.ReconnectChangedAsync(profile),
                _ => _app.Lifecycle.RequestCloseWorkspaceAsync(id),
            });
        }

        Task AnswerAsync() => way == "close pinned" ? _app.Lifecycle.CloseWorkspaceAsync(id) : _app.Lifecycle.DropAndContinueAsync();
        bool Stays() => _app.Hub.Open.Contains(scope) && scope.Workspaces.Find(id) is { IsOpen: true };

        await LeaveAsync();
        typing = true;
        await AnswerAsync();
        Assert.True(Stays());
        Assert.NotNull(_app.Shell.Notice);

        typing = false;
        await LeaveAsync();
        await AnswerAsync();
        Assert.False(Stays());
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS7: the copy of a broken history holds SQL like the history and stayed without a word when its
    /// connection was deleted. It is not deleted either way – the user is told.
    /// </summary>
    [Fact]
    public async Task Deleting_a_connection_names_the_files_that_stay()
    {
        var profile = TestApp.Profile("Test");
        await _app.OpenAsync(profile);
        Directory.CreateDirectory(_app.History.Directory);
        var copy = Path.Combine(_app.History.Directory, profile.Id + ".json.bad-20261226-120000");
        await File.WriteAllTextAsync(copy, "{ kaputt", Ct);
        await File.WriteAllTextAsync(Path.Combine(_app.History.Directory, Guid.NewGuid() + ".json.bad-20261226-120000"), "{ kaputt", Ct);

        await _app.Lifecycle.DeleteAsync(profile);

        Assert.Equal([copy], _app.Shell.Notice?.Warnings);
        Assert.True(File.Exists(copy));
    }

    /// <summary>A SQL tab whose text cannot be saved: the disk is full from now on.</summary>
    private SqlTab UnsavedSql(ConnectionScope scope)
    {
        _app.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        var tab = _app.Shell.OpenSql("SELECT 1 FROM dual")!;
        _app.Shell.MarkDirty();
        return tab;
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS2: what could not be saved went without a word when disconnecting or quitting. It is asked about;
    /// "try again" saves it, "discard" goes on without.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task What_could_not_be_saved_is_asked_about_before_leaving(bool quit, bool tryAgain)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        UnsavedSql(scope);
        await _app.OpenAsync(TestApp.Profile("Dev")); // shown: the other one is in the background
        var approved = false;

        Task LeaveAsync() => quit ? _app.Lifecycle.RequestExitAsync(() => approved = true) : _app.Lifecycle.DisconnectAsync(scope);
        await LeaveAsync();

        Assert.False(_app.Lifecycle.CanExit);
        var question = Assert.IsType<DropWorkQuestion>(_app.Lifecycle.ConfirmDrop);
        var unsaved = question.Unsaved.Single(u => u.State.Id == id);
        Assert.Contains("Datenträger voll", unsaved.Error);
        Assert.Contains("Test", unsaved.Name);
        Assert.Contains(_app.Lifecycle.DescribeOpenWork(), line => line.StartsWith(unsaved.Name, StringComparison.Ordinal));
        Assert.NotNull(_app.Hub.Find(scope.Id));

        if (tryAgain)
        {
            await _app.Lifecycle.RetryDropAsync(); // still full: asked again
            Assert.NotNull(_app.Lifecycle.ConfirmDrop);
            _app.WorkspaceStore.FailSaves = null;
            await _app.Lifecycle.RetryDropAsync();
        }
        else
        {
            await _app.Lifecycle.DropAndContinueAsync();
        }

        Assert.Null(_app.Lifecycle.ConfirmDrop);
        Assert.Equal(quit, approved);
        Assert.Equal(quit, _app.Hub.Find(scope.Id) is not null);
        Assert.Equal(tryAgain, _app.WorkspaceStore.Saved[id].Tabs.Count == 1);
    }

    /// <summary>
    /// Code review of R28, 2: leaving waits for the files first; a value typed in a cell meanwhile was dropped without a word. In the
    /// window of the connection, which no question locks yet.
    /// </summary>
    [Theory]
    [InlineData("disconnect")]
    [InlineData("reconnect changed")]
    [InlineData("close last workspace")]
    public async Task A_value_typed_while_leaving_waits_for_the_files_keeps_the_connection(string way)
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var typing = false;
        _app.Window.Typing = () => Task.FromResult(typing);
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _app.WorkspaceStore.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        _app.Shell.OpenTable(TestApp.Kunden);

        var leaving = way switch
        {
            "disconnect" => _app.Lifecycle.DisconnectAsync(scope),
            "reconnect changed" => _app.Lifecycle.ReconnectChangedAsync(profile),
            _ => _app.Lifecycle.RequestCloseWorkspaceAsync(scope.Workspaces.Active!.Id, lastDisconnects: true),
        };
        await saving.Task.WaitAsync(Wait.Limit, Ct);
        typing = true;
        answer.SetResult();
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.Contains(scope, _app.Hub.Open);
        Assert.NotNull(_app.Shell.Notice);
    }

    /// <summary>
    /// Cross-check of 2026-12-26, 3: moved to another window, or its window closed, while leaving waited for the files, the question
    /// came up in the window of before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_connection_about_to_close_stays_in_its_window(bool askedElsewhere)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var other = _app.OpenWindow();
        var asking = askedElsewhere ? other.Lifecycle : _app.Lifecycle;
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _app.WorkspaceStore.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        _app.Shell.OpenTable(TestApp.Kunden);
        var leaving = asking.DisconnectAsync(scope);
        await saving.Task.WaitAsync(Wait.Limit, Ct);

        if (!askedElsewhere)
        {
            _app.Lifecycle.MoveToWindow(scope, other.Window);
        }

        var there = _app.Hub.WindowOf(scope);
        var refused = await asking.CloseRefusedAsync();
        var said = (askedElsewhere ? other.State : _app.Shell).Notice?.Text;
        answer.SetResult(); // before the asserts: the app waits for the save when it is disposed
        await leaving.WaitAsync(Wait.Limit, Ct);

        Assert.Same(_app.Window, there);
        Assert.True(refused);
        Assert.Equal(TextFormat.Format(ShellText.Window_RefusedLeaving, "Test"), said);
        Assert.DoesNotContain(scope, _app.Hub.Open);
    }

    /// <summary>Code review of R28, 1: quitting named the workspace of the hanging save and not the one changed since.</summary>
    [Fact]
    public async Task Quitting_names_every_workspace_behind_a_save_that_does_not_answer()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var first = scope.Workspaces.Active!.Id;
        await scope.Workspaces.CreateAsync("Zweiter");
        _app.Pump();
        var (saving, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _app.WorkspaceStore.OnSave = _ =>
        {
            saving.TrySetResult();
            return answer.Task;
        };
        scope.Workspaces.SetNotes(first, "eins");
        var hanging = scope.Workspaces.FlushAsync();
        await saving.Task.WaitAsync(Wait.Limit, Ct);
        _app.Shell.OpenSql("SELECT 1 FROM dual"); // in the second one
        _app.Shell.MarkDirty();

        var approved = false;
        var exit = _app.Lifecycle.RequestExitAsync(() => approved = true);
        _app.Time.Advance(WorkspaceManager.SaveWait);
        await exit.WaitAsync(Wait.Limit, Ct);
        var named = _app.Lifecycle.ConfirmDrop?.Unsaved.Select(u => u.State.Name).ToList();
        answer.SetResult(); // before the asserts: the app waits for the save when it is disposed
        await hanging;

        Assert.False(approved);
        Assert.NotNull(named);
        Assert.Contains("Zweiter", named);
    }

    /// <summary>GS2: the answer counts for the state it was asked about, not for what was written since in a tab's own window.</summary>
    [Fact]
    public async Task An_unsaved_workspace_changed_since_the_question_is_asked_about_again()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = UnsavedSql(scope);
        await _app.Lifecycle.DisconnectAsync(scope);

        tab.Text = "SELECT 2 FROM dual";
        _app.Shell.MarkDirty();
        await _app.Lifecycle.DropAndContinueAsync();

        Assert.NotNull(_app.Lifecycle.ConfirmDrop);
        Assert.NotNull(_app.Hub.Find(scope.Id));
        await _app.Lifecycle.DropAndContinueAsync();
        Assert.Null(_app.Hub.Find(scope.Id));
    }

    /// <summary>GS2: connecting a lost connection again keeps what could not be saved, so there is nothing to ask.</summary>
    [Fact]
    public async Task Reconnecting_keeps_what_could_not_be_saved()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        UnsavedSql(scope);
        Assert.True(scope.Active.ReportLost(TestApp.LostError()));

        await _app.Lifecycle.ReconnectInPlaceAsync(scope);
        _app.Pump();

        Assert.Null(_app.Lifecycle.ConfirmDrop);
        Assert.True(scope.Active.IsConnected);
        Assert.Equal("SELECT 1 FROM dual", Assert.IsType<SqlTab>(Assert.Single(_app.WorkspaceOf(scope).Tabs)).Text);
        Assert.NotNull(scope.Workspaces.SaveError);
    }

    /// <summary>A23: the sessions close for seconds over a silent VPN.</summary>
    [Fact]
    public async Task Disconnecting_does_not_leave_the_page_seconds_later()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var closing = new TaskCompletionSource();
        var began = new TaskCompletionSource();
        _app.OnClose = () =>
        {
            began.TrySetResult();
            return closing.Task;
        };
        var disconnecting = _app.Lifecycle.DisconnectAsync(scope);
        await began.Task.WaitAsync(Wait.Limit, Ct); // before that it still saves the tabs, on another thread
        _app.Shell.ShowSettings();

        closing.SetResult();
        await disconnecting.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(ShellPage.Settings, _app.Shell.Page);
    }

    /// <summary>Review 3.83.0 windows, C2.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Quitting_asks_about_work_of_a_connection_that_is_not_shown(bool otherWindow)
    {
        var test = otherWindow
            ? await _app.OpenInAsync(_app.OpenWindow().Window, TestApp.Profile("Test"))
            : await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        await _app.OpenAsync(TestApp.Profile("Dev")); // shown
        var approved = false;

        Assert.False(_app.Lifecycle.CanExit);
        await _app.Lifecycle.RequestExitAsync(() => approved = true);

        Assert.False(approved);
        Assert.Equal([test.Workspaces.Active!.Id], _app.Lifecycle.PendingLeave?.WorkspaceIds);
    }

    /// <summary>Review 3.83.0 windows, C3.</summary>
    [Fact]
    public async Task Closing_a_workspace_asks_about_its_work_first()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var first = scope.Workspaces.Active!.Id;
        _app.AddPendingWork(scope);
        await scope.Workspaces.CreateAsync();
        _app.Pump();

        await _app.Lifecycle.RequestCloseWorkspaceAsync(first);

        Assert.Equal([first], _app.Lifecycle.PendingLeave?.WorkspaceIds);
        Assert.True(scope.Workspaces.Find(first)!.IsOpen);
    }

    /// <summary>Review 3.83.0 windows, C9.</summary>
    [Fact]
    public async Task Discarding_several_tabs_waits_for_a_write_that_started_after_the_question()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenSql();
        var tab = _app.AddPendingWork(scope);
        _app.Lifecycle.CloseTabs(tab, TabCloseScope.All);
        Assert.NotNull(_app.Lifecycle.ConfirmCloseTabs);
        using var writing = _app.Editing.TryBegin(tab.WorkspaceId, WorkKind.Write).Run!;

        _app.Lifecycle.CloseTabsConfirmed(keepLosing: false);

        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>Review 3.83.0 windows, C9.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tabs_are_saved_before_a_session_that_hangs_closes(bool atTheEnd)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.GetDataAsync(id, Ct);
        var hang = new TaskCompletionSource();
        _app.OnClose = () => hang.Task;
        _app.Shell.OpenSql("SELECT 1 FROM dual"); // not saved yet: the timer runs a second
        Assert.DoesNotContain(_app.WorkspaceStore.Saved[id].Tabs, t => t.Sql is not null);

        var ending = atTheEnd ? _app.Hub.DisposeAsync().AsTask() : _app.Lifecycle.DisconnectAsync(scope);

        try
        {
            await Wait.UntilAsync(() => _app.WorkspaceStore.Saved[id].Tabs.Any(t => t.Sql is not null), "the tabs saved while the session closes");
        }
        finally
        {
            hang.SetResult();
            await ending;
        }
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public async Task A_question_answered_after_the_connection_was_closed_connects_nothing()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(scope);
        scope.Active.ReportLost(TestApp.LostError());
        await _app.Lifecycle.ReconnectInPlaceAsync(scope);
        await _app.Hub.CloseAsync(scope);
        var attempts = _app.OpenAttempts;

        await _app.Lifecycle.DropAndContinueAsync();

        Assert.Equal(attempts, _app.OpenAttempts);
    }
}
