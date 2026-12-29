using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// What the lifecycle asks before it changes a workspace's transaction (R2, WP-10, WP-24): a commit on Prod only after the
/// confirmation, a rollback after its question, leaving with uncommitted work after commit/discard – and stopping when
/// that fails –, locking again, giving up a session, the pending changes as SQL.
/// </summary>
public sealed class WorkspaceLifecycleTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestApp _app = new();

    private WorkspaceLifecycle Lifecycle => _app.Lifecycle;

    private static async Task<FakeDataEditor> EditorAsync(ConnectionScope scope) =>
        (FakeDataEditor)await scope.Workspaces.GetEditorAsync(scope.Workspaces.Active!.Id, Ct);

    /// <summary>Prod as it opens (locked), then unlocked through the lifecycle like the unlock dialog does.</summary>
    private async Task<ConnectionScope> OpenUnlockedProdAsync()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Prod", ConnectionKind.Prod));
        var id = scope.Workspaces.Active!.Id;
        Assert.False(scope.Workspaces.IsWritable(id));

        await Lifecycle.UnlockAsync(id);

        Assert.True(scope.Workspaces.IsWritable(id));
        Assert.Equal(TextFormat.Format(ShellText.Lifecycle_Unlocked, Lifecycle.WorkspaceName(id)), _app.Shell.Notice?.Text);
        return scope;
    }

    [Fact]
    public async Task A_commit_on_prod_waits_for_the_confirmation()
    {
        var scope = await OpenUnlockedProdAsync();
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(Lifecycle.IsProd);

        await Lifecycle.RequestCommitAsync(workspace);
        Assert.Same(workspace, Lifecycle.ConfirmCommit);
        Assert.Equal(1, tab.Changes!.PendingCount); // nothing written before the answer

        Lifecycle.CancelConfirmation();
        Assert.Null(Lifecycle.ConfirmCommit);
        Assert.Equal(1, tab.Changes.PendingCount);

        await Lifecycle.RequestCommitAsync(workspace);
        await Lifecycle.CommitAsync(workspace, _app.Editing.SnapshotOf(workspace));

        Assert.Null(Lifecycle.ConfirmCommit);
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(GridText.Editing_Committed, _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Code review R14: a cell changed in a tab of its own window while the confirmation was open, or a value typed in a form, was
    /// committed on production without having been shown.
    /// </summary>
    [Theory]
    [InlineData("tab")]
    [InlineData("form")]
    [InlineData("statement")]
    public async Task A_commit_on_prod_asks_again_about_what_came_since(string since)
    {
        var scope = await OpenUnlockedProdAsync();
        var workspace = _app.WorkspaceOf(scope);
        _app.AddPendingWork(scope);
        var commits = 0;
        _app.OnCommit = () => { commits++; return Task.CompletedTask; };
        await Lifecycle.RequestCommitAsync(workspace);
        var shown = _app.Editing.SnapshotOf(workspace);
        switch (since)
        {
            case "tab":
                _app.AddPendingWork(scope);
                break;
            case "statement":
                await _app.WriteAsync(scope);
                break;
            default:
                TypeInForm(scope);
                break;
        }

        await Lifecycle.CommitAsync(workspace, shown);

        Assert.Equal((0, workspace, 2), (commits, Lifecycle.ConfirmCommit, Lifecycle.CommitAsked));

        await Lifecycle.CommitAsync(workspace, _app.Editing.SnapshotOf(workspace));

        Assert.Equal((1, null, false), (commits, Lifecycle.ConfirmCommit, _app.Editing.SummaryOf(workspace).HasWork));
    }

    /// <summary>What is typed in a form when the commit is asked for is part of the first question, not a reason for a second one.</summary>
    [Fact]
    public async Task A_value_typed_in_a_form_before_the_confirmation_is_shown_with_it()
    {
        var scope = await OpenUnlockedProdAsync();
        var workspace = _app.WorkspaceOf(scope);
        TypeInForm(scope);

        await Lifecycle.RequestCommitAsync(workspace);

        Assert.Equal((workspace, 1), (Lifecycle.ConfirmCommit, _app.Editing.SummaryOf(workspace).Pending));
    }

    [Fact]
    public async Task An_invalid_value_in_a_form_is_named_instead_of_asking_for_the_commit()
    {
        var scope = await OpenUnlockedProdAsync();
        _app.AddPendingWork(scope);
        _app.Shell.BeforeWrite += _ => "Kein gültiges Datum.";

        await Lifecycle.RequestCommitAsync(_app.WorkspaceOf(scope));

        Assert.Equal((null, "Kein gültiges Datum."), (Lifecycle.ConfirmCommit, _app.Shell.Notice?.Text));
    }

    /// <summary>A valid value typed in a form: it becomes a pending change once something asks for it.</summary>
    private void TypeInForm(ConnectionScope scope)
    {
        var typed = true;
        _app.Shell.BeforeWrite += _ =>
        {
            if (typed)
            {
                typed = false;
                _app.AddPendingWork(scope);
            }

            return null;
        };
    }

    [Fact]
    public async Task A_commit_elsewhere_runs_at_once()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var tab = _app.AddPendingWork(scope);

        await Lifecycle.RequestCommitAsync(_app.WorkspaceOf(scope));

        Assert.False(Lifecycle.IsProd);
        Assert.Null(Lifecycle.ConfirmCommit);
        Assert.Equal((0, 0), (tab.Changes!.PendingCount, tab.Changes.FlushedCount));
    }

    [Fact]
    public async Task A_rollback_asks_first()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));

        Lifecycle.RequestRollback(workspace);
        Assert.Same(workspace, Lifecycle.ConfirmRollback);
        Assert.Equal(1, tab.Changes!.FlushedCount);

        // Deep review 3.84.0 write path, A12: a statement ended while the question was read – asked again instead of taking it back unseen.
        var shown = Lifecycle.RollbackShown!;
        await _app.WriteAsync(scope);
        await Lifecycle.RollbackAsync(workspace, shown);
        Assert.Equal((workspace, 2, 2), (Lifecycle.ConfirmRollback, Lifecycle.RollbackAsked, Lifecycle.RollbackShown!.Actions.Count));
        Assert.Equal(1, tab.Changes.FlushedCount);

        await Lifecycle.RollbackAsync(workspace, Lifecycle.RollbackShown!);

        Assert.Null(Lifecycle.ConfirmRollback);
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(GridText.Editing_RolledBack, _app.Shell.Notice?.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Leaving_commits_or_discards_the_work_and_then_continues(bool commit)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var tab = _app.AddPendingWork(scope);
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };
        var continued = 0;

        await Lifecycle.GuardAsync("Verbindung trennen", [scope.Workspaces.Active!.Id], () => { continued++; return Task.CompletedTask; });
        Assert.Equal([scope.Workspaces.Active!.Id], Lifecycle.PendingLeave!.WorkspaceIds);
        Assert.Equal(0, continued);

        await Lifecycle.LeaveAsync(commit);

        Assert.Equal((1, commit), (continued, committed));
        Assert.Null(Lifecycle.PendingLeave);
        Assert.Equal((0, 0), (tab.Changes!.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// Review 3.70.0, A2: with the page crashed, the host asks natively and commits every connection's work without the leave
    /// dialog – the shell's question would stand in the dead page, and the window could not be closed.
    /// </summary>
    [Fact]
    public async Task Committing_all_without_the_dialog_commits_every_connection_s_work()
    {
        var test = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("ERP Dev"));
        var tabs = new[] { test, dev }.Select(_app.AddPendingWork).ToList();
        var commits = 0;
        _app.OnCommit = () => { Interlocked.Increment(ref commits); return Task.CompletedTask; };

        Assert.True(await Lifecycle.CommitAllAsync());

        Assert.Equal(2, commits);
        Assert.All(tabs, tab => Assert.Equal((0, 0), (tab.Changes!.PendingCount, tab.Changes.FlushedCount)));
        Assert.Null(Lifecycle.PendingLeave);
        Assert.True(Lifecycle.CanExit);
    }

    /// <summary>
    /// "Disconnect all" of a group (WP-66) asks once about the work of all connections; cancelled, nothing closes, discarded,
    /// all of them close (review 3.54.0, C3).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Disconnecting_a_group_asks_once_about_the_work_of_all_its_connections(bool discard)
    {
        var test = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("ERP Dev"));
        foreach (var scope in new[] { test, dev })
        {
            _app.AddPendingWork(scope);
            Assert.True(await _app.Editing.FlushAsync(_app.WorkspaceOf(scope)));
        }

        await Lifecycle.DisconnectAllAsync([test, dev], "Gruppe trennen");
        Assert.Equal([test.Workspaces.Active!.Id, dev.Workspaces.Active!.Id], Lifecycle.PendingLeave!.WorkspaceIds);
        Assert.Equal(2, _app.Hub.Open.Count);

        if (discard)
        {
            await Lifecycle.LeaveAsync(commit: false);
        }
        else
        {
            Lifecycle.CancelLeave();
        }

        Assert.Null(Lifecycle.PendingLeave);
        Assert.Equal(discard ? 0 : 2, _app.Hub.Open.Count);
    }

    /// <summary>
    /// Review 3.54.0, A1: the connections of a group closed one after the other – over a silent VPN the later ones stayed open
    /// and shown for seconds, and what was written there meanwhile was discarded unasked. All leave before the first closes.
    /// </summary>
    [Fact]
    public async Task Disconnecting_a_group_takes_all_its_connections_away_before_any_closes()
    {
        var test = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("ERP Dev"));
        var stillOpen = new List<int>();
        _app.Hub.Changed += () => stillOpen.Add(_app.Hub.Open.Count);

        await Lifecycle.DisconnectAllAsync([test, dev], "Gruppe trennen");

        Assert.Equal(0, stillOpen[0]);
        Assert.Null(_app.Window.Current);
    }

    /// <summary>Deleting an open connection with written work asks first; cancelled, it stays open (review 3.54.0, C3).</summary>
    [Fact]
    public async Task Deleting_an_open_connection_asks_about_its_work_first()
    {
        var profile = TestApp.Profile("ERP Test");
        var scope = await _app.OpenAsync(profile);
        _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(_app.WorkspaceOf(scope)));

        await Lifecycle.DeleteAsync(profile);
        Assert.Equal([scope.Workspaces.Active!.Id], Lifecycle.PendingLeave!.WorkspaceIds);

        Lifecycle.CancelLeave();
        Assert.Same(scope, _app.Hub.Find(profile.Id));

        List<Guid> deleted = [];
        Lifecycle.ConnectionDeleted = deleted.Add; // what is kept of its schema in memory (deep review 3.86.0 connection-sessions, A11)
        await Lifecycle.DeleteAsync(profile);
        Assert.Empty(deleted);
        await Lifecycle.LeaveAsync(commit: false);
        Assert.Null(_app.Hub.Find(profile.Id));
        Assert.Equal([profile.Id], deleted);
    }

    [Fact]
    public async Task Leaving_stops_when_discarding_fails_and_keeps_the_work()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        (await EditorAsync(scope)).FailRollback = new DatabaseException("ORA-00600: interner Fehler", "ORA-00600");
        var continued = false;
        await Lifecycle.GuardAsync("Verbindung trennen", [workspace], () => { continued = true; return Task.CompletedTask; });

        await Lifecycle.LeaveAsync(commit: false);

        Assert.False(continued); // nothing left behind half done
        Assert.Null(Lifecycle.PendingLeave);
        Assert.Equal(1, tab.Changes!.FlushedCount);
        Assert.Equal("ORA-00600", _app.Shell.ErrorDetails?.ErrorCode);
    }

    [Fact]
    public async Task Locking_again_asks_about_the_changes_first()
    {
        var scope = await OpenUnlockedProdAsync();
        var id = scope.Workspaces.Active!.Id;
        _app.AddPendingWork(scope);

        await Lifecycle.LockAsync(id);
        Assert.NotNull(Lifecycle.PendingLeave);
        Assert.True(scope.Workspaces.IsWritable(id));

        await Lifecycle.LeaveAsync(commit: false);

        Assert.False(scope.Workspaces.IsWritable(id));
        Assert.Equal(TextFormat.Format(ShellText.Lifecycle_Locked, Lifecycle.WorkspaceName(id)), _app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task The_last_open_workspace_is_not_closed()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var id = scope.Workspaces.Active!.Id;
        _app.AddPendingWork(scope);

        await Lifecycle.CloseWorkspaceAsync(id);

        Assert.Null(Lifecycle.PendingLeave);
        Assert.True(scope.Workspaces.Find(id)!.IsOpen);
    }

    /// <summary>
    /// WP-39: a pinned workspace is protected by a question, not a lock – after "Close" it closes as any other (asking about
    /// its changes then); an unpinned one closes at once.
    /// </summary>
    [Fact]
    public async Task Closing_a_pinned_workspace_asks_first_an_unpinned_one_closes_at_once()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var pinned = scope.Workspaces.Active!.Id;
        var other = (await scope.Workspaces.CreateAsync()).Id;
        var third = (await scope.Workspaces.CreateAsync()).Id;
        scope.Workspaces.SetPinned(pinned, true);

        await Lifecycle.RequestCloseWorkspaceAsync(pinned);
        Assert.Equal(pinned, Lifecycle.ConfirmClosePinned);
        Assert.True(scope.Workspaces.Find(pinned)!.IsOpen);

        Lifecycle.CancelConfirmation();
        Assert.Null(Lifecycle.ConfirmClosePinned);
        Assert.True(scope.Workspaces.Find(pinned)!.IsOpen);

        await Lifecycle.RequestCloseWorkspaceAsync(other);
        Assert.Null(Lifecycle.ConfirmClosePinned);
        Assert.False(scope.Workspaces.Find(other)!.IsOpen);

        await Lifecycle.RequestCloseWorkspaceAsync(pinned);
        await Lifecycle.CloseWorkspaceAsync(pinned); // "Close" in the question
        Assert.Null(Lifecycle.ConfirmClosePinned);
        Assert.False(scope.Workspaces.Find(pinned)!.IsOpen);
        Assert.True(scope.Workspaces.Find(pinned)!.IsPinned);

        await Lifecycle.RequestCloseWorkspaceAsync(third); // the last open one: nothing to ask, nothing closed
        Assert.Null(Lifecycle.ConfirmClosePinned);
        Assert.True(scope.Workspaces.Find(third)!.IsOpen);

        // Review WP-39: deleting asks in one place for the bar and the overview – only for a closed workspace.
        Lifecycle.RequestDeleteWorkspace(third);
        Assert.Null(Lifecycle.ConfirmDeleteWorkspace);
        Lifecycle.RequestDeleteWorkspace(other);
        Assert.Equal(other, Lifecycle.ConfirmDeleteWorkspace?.Id);
        Assert.NotNull(scope.Workspaces.Find(other));
        await Lifecycle.DeleteWorkspaceAsync(other);
        Assert.Null(Lifecycle.ConfirmDeleteWorkspace);
        Assert.Null(scope.Workspaces.Find(other));
    }

    /// <summary>The grid writes become pending again; what the history knew of them and of statements goes (review 3.75.0 write path, C12).</summary>
    [Fact]
    public async Task Giving_up_the_session_makes_the_written_changes_pending_again()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        _app.Editing.NoteStatement(new SqlTab(workspace.WorkspaceId, "SQL 1"), await _app.WriteAsync(scope));

        await Lifecycle.ResetSessionAsync(workspace.WorkspaceId);

        Assert.Equal((1, 0), (tab.Changes!.PendingCount, tab.Changes.FlushedCount));
        Assert.False(_app.Editing.History.Knows(workspace.WorkspaceId));
        Assert.Equal(TextFormat.Format(ShellText.Lifecycle_SessionReset, Lifecycle.WorkspaceName(workspace.WorkspaceId)), _app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task The_pending_changes_show_as_sql()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);

        Lifecycle.ShowPendingSql(workspace);
        Assert.Equal(GridText.Editing_NoPending, Lifecycle.PendingSql);

        _app.AddPendingWork(scope);
        Lifecycle.ShowPendingSql(workspace);
        Assert.StartsWith("-- APP_USER.KUNDEN", Lifecycle.PendingSql);
        Assert.Contains("INSERT INTO", Lifecycle.PendingSql);

        Lifecycle.ClosePendingSql();
        Assert.Null(Lifecycle.PendingSql);
    }

    [Fact]
    public async Task Answers_without_a_question_change_nothing()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var tab = _app.AddPendingWork(scope);

        await Lifecycle.LeaveAsync(commit: false);
        await Lifecycle.RedoConfirmedAsync();
        await Lifecycle.ResolveRedoRowsAsync(keep: false);
        Lifecycle.CloseTabsConfirmed(keepLosing: false);

        Assert.Equal(1, tab.Changes!.PendingCount);
        Assert.Contains(tab, _app.WorkspaceOf(scope).Tabs);
    }

    /// <summary>
    /// Review 3.44.0, A19: "Commit" in the leave dialog had no check like the Prod confirmation (R4a) – a statement that
    /// finished after the dialog opened was committed unseen. It is asked about again; shown with it, the commit goes through
    /// (code review R14, 5: on production it was refused for good).
    /// </summary>
    [Fact]
    public async Task Leaving_prod_commits_nothing_written_after_the_question()
    {
        var scope = await OpenUnlockedProdAsync();
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'a'", []), Ct);
        var continued = false;
        await Lifecycle.GuardAsync("Trennen", [id], () => { continued = true; return Task.CompletedTask; });
        await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'b'", []), Ct); // finished meanwhile
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };

        await Lifecycle.LeaveAsync(commit: true);

        Assert.False(committed);
        Assert.False(continued);
        Assert.Equal(2, Lifecycle.PendingLeave!.Shown[id].Actions.Count);
        await Lifecycle.LeaveAsync(commit: true);
        Assert.True(committed);
        Assert.True(continued);
    }

    /// <summary>
    /// Review 3.44.0, A5: closing the window or restarting into an update cancelled a running export without a word. Quitting
    /// asks; "cancel exports and quit" cancels them, lets them remove their files, then asks about uncommitted work as usual.
    /// </summary>
    [Fact]
    public async Task Quitting_while_an_export_runs_asks_and_cancels_it_first()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        _app.AddPendingWork(scope);
        var export = _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null, workspaceId: _app.WorkspaceOf(scope).WorkspaceId);
        export.Token.Register(() => _app.Shell.BackgroundReads.End(export)); // as the export does when its read stops
        var approved = 0;

        Assert.False(Lifecycle.CanExit);
        await Lifecycle.RequestExitAsync(() => approved++);
        Assert.Equal([export], Lifecycle.ConfirmStopExports?.Exports);
        Assert.Null(Lifecycle.PendingLeave);

        Lifecycle.KeepExporting(); // "keep exporting"
        Assert.Equal([export], _app.Shell.BackgroundReads.Running);

        await Lifecycle.RequestExitAsync(() => approved++);
        await Lifecycle.StopExportsAsync();

        Assert.Empty(_app.Shell.BackgroundReads.Running);
        Assert.Null(Lifecycle.ConfirmStopExports);
        Assert.NotNull(Lifecycle.PendingLeave); // the pending change is asked about next
        await Lifecycle.LeaveAsync(commit: false);
        Assert.Equal(1, approved);
    }

    /// <summary>
    /// Review 3.75.0, A3: closing the window or restarting into an update stopped a rollout or DDL run in the middle of a
    /// statement. Quitting waits with a notice; once the run has ended it goes as usual.
    /// </summary>
    [Fact]
    public async Task Quitting_while_a_schema_run_runs_waits_with_a_notice()
    {
        _app.SchemaRunRunning = true;
        var approved = 0;

        Assert.False(Lifecycle.CanExit);
        await Lifecycle.RequestExitAsync(() => approved++);
        Assert.True(Lifecycle.ExitBlockedByRun);
        Lifecycle.DismissExitBlocked();

        _app.SchemaRunRunning = false;
        Assert.True(Lifecycle.CanExit);
        await Lifecycle.RequestExitAsync(() => approved++);
        Assert.False(Lifecycle.ExitBlockedByRun);
        Assert.Equal(1, approved);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>
    /// Deep review 3.84.0 write path, C: what the question on production showed goes along with the commit, also over a write problem – a row
    /// or a statement that came in since is not committed when it goes on. For the confirmed commit and for leaving.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task A_commit_on_prod_goes_on_after_a_problem_only_with_what_its_question_showed(bool leaving, bool row)
    {
        var scope = await OpenUnlockedProdAsync();
        var workspace = _app.WorkspaceOf(scope);
        _app.AddPendingWork(scope);
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(workspace.WorkspaceId, Ct);
        editor.FailFlush = operations => new LockConflictException(operations[0], new DatabaseException("ORA-00054: busy", "ORA-00054"));
        if (leaving)
        {
            await Lifecycle.GuardAsync("Trennen", [workspace.WorkspaceId], () => Task.CompletedTask);
            await Lifecycle.LeaveAsync(commit: true);
        }
        else
        {
            await Lifecycle.RequestCommitAsync(workspace);
            await Lifecycle.CommitAsync(workspace, Lifecycle.CommitShown!);
        }

        Assert.NotNull(_app.Editing.Problem);
        editor.FailFlush = null;
        if (row)
        {
            _app.AddPendingWork(scope);
        }
        else
        {
            await _app.WriteAsync(scope);
        }

        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Equal(0, editor.Commits);
    }

    /// <summary>C: the bar failed, its tabs were to close, and a statement began while the question was open: they stay.</summary>
    [Fact]
    public async Task The_tabs_of_a_failed_bar_stay_while_a_statement_begun_since_runs()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        await Lifecycle.CloseBarAfterErrorAsync(workspace, () => { });
        Assert.NotNull(Lifecycle.ConfirmDrop);

        var (running, _) = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Statement);
        await Lifecycle.DropAndContinueAsync();
        Assert.Contains(tab, workspace.Tabs);
        running!.Dispose();
    }

    /// <summary>C: committed by the host after a crash, what came in while an earlier connection committed was named to nobody: it stays.</summary>
    [Fact]
    public async Task Committing_all_leaves_what_came_in_since_it_was_named()
    {
        var test = await _app.OpenAsync(TestApp.Profile("ERP Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("ERP Dev"));
        _app.AddPendingWork(test);
        var later = _app.AddPendingWork(dev);
        var commits = 0;
        _app.OnCommit = () =>
        {
            if (++commits == 1)
            {
                later.Changes!.AddRow();
            }

            return Task.CompletedTask;
        };

        Assert.False(await Lifecycle.CommitAllAsync());

        Assert.Equal((1, 2), (commits, later.Changes!.PendingCount));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, part C: deleting a connection takes its schema history, the structure read last and what was seen along, and a check still on its way does not
    /// bring them back – until the connection is saved once more from another window and connects.
    /// </summary>
    [Fact]
    public async Task A_deleted_connection_leaves_no_schema_history_and_gets_one_again_when_it_is_back()
    {
        using var folder = new FerretSharp.Testing.TestFolder();
        var history = new FerretSharp.Core.Compare.SchemaHistoryStore(folder.Combine("history"));
        var states = new FerretSharp.Core.Schema.SchemaStateStore(folder.Combine("schema"));
        var controller = new ShellController(_app.Shell, _app.Hub, _app.Window, _app.Connections, _app.Settings, _app.History,
            new FerretSharp.Core.Workspaces.ConditionHistoryStore(folder.Combine("conditions")), new FerretSharp.Core.Workspaces.RecentObjectStore(folder.Combine("recent")),
            new QueuedShellHost(), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, _app.Time, schemaStates: states, schemaHistory: history);
        var profile = TestApp.Profile("ERP Test");
        await _app.Connections.SaveAsync(profile, "pw", Ct);
        var none = new FerretSharp.Core.Compare.SchemaSnapshot("APP_USER", DateTimeOffset.UnixEpoch, []);
        async Task<(bool History, bool Read)> KeepAsync()
        {
            await history.TryAddAsync(profile.Id, new("APP_USER", "APP_USER@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, [], []), Ct);
            await states.SaveLastAsync(profile.Id, new("APP_USER", DateTimeOffset.UnixEpoch, none, [], null), "APP_USER@db", Ct);
            return Files();
        }

        (bool, bool) Files() => ((File.Exists(Path.Combine(history.Directory, profile.Id.ToString("D") + ".json"))), File.Exists(states.ReadPath(profile.Id)));
        Assert.Equal((true, true), await KeepAsync());

        await controller.Lifecycle.DeleteAsync(profile);
        Assert.Equal((false, false), Files());
        Assert.Equal((false, false), await KeepAsync());

        await _app.Connections.SaveAsync(profile, "pw", Ct);
        await controller.Lifecycle.ConnectInBackgroundAsync(profile);
        Assert.Equal((true, true), await KeepAsync());

        // A file another program holds stays, and is named (A12); Linux removes it all the same.
        if (OperatingSystem.IsWindows())
        {
            await using var held = File.Open(states.ReadPath(profile.Id), FileMode.Open, FileAccess.Read, FileShare.None);
            await controller.Lifecycle.DeleteAsync(profile);
            Assert.Contains(_app.Shell.Work.Notices.Entries, n => n.Warnings.Contains(states.ReadPath(profile.Id)));
        }
    }
}
