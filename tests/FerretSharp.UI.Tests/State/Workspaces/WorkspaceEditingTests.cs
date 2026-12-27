using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class WorkspaceEditingTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>
    /// Writing is busy per workspace (WP-24): before R3a one flag covered all of them, and a slow commit on one
    /// connection made Ctrl+S or Commit on another do nothing without a word.
    /// </summary>
    [Fact]
    public async Task A_running_commit_blocks_only_its_own_workspace()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        await _app.WriteAsync(test);
        await _app.WriteAsync(dev);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () => { reached.SetResult(); return held.Task; };

        var slow = _app.Editing.CommitAsync(_app.WorkspaceOf(test));

        Assert.True(_app.Editing.IsBusy(test.Workspaces.Active!.Id));
        Assert.False(_app.Editing.IsBusy(dev.Workspaces.Active!.Id));

        // The workspace session opens on the thread pool, so the commit reaches the database only later. Without the wait,
        // OnCommit was mostly null by then: both commits ran at once on pool threads, and the busy set (one UI thread in the
        // app) lost an entry.
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _app.OnCommit = null;
        Assert.True(await _app.Editing.CommitAsync(_app.WorkspaceOf(dev)));
        Assert.True(_app.Editing.IsBusy(test.Workspaces.Active!.Id));
        Assert.False(await _app.Editing.RollbackAsync(_app.WorkspaceOf(test))); // review 3.31.0, A27: said so, not silently
        Assert.StartsWith("Änderungen dieses Workspaces werden gerade geschrieben", _app.Shell.Notice?.Text);

        held.SetResult();
        Assert.True(await slow);
        Assert.False(_app.Editing.IsBusy(test.Workspaces.Active!.Id));
    }

    /// <summary>
    /// Review 3.76.0 structure, A6: the gate belongs to the workspace, not to a tracker – a tab the agent or a restore opens
    /// while a commit runs gets a tracker that refuses as well (before, 17 callers checked this each themselves). Another
    /// workspace edits on, and the tab edits once the commit is done.
    /// </summary>
    [Fact]
    public async Task A_tracker_made_while_its_workspace_commits_refuses_edits_until_the_commit_is_done()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        await _app.WriteAsync(test);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () => { reached.SetResult(); return held.Task; };
        var commit = _app.Editing.CommitAsync(_app.WorkspaceOf(test));
        await reached.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        var opened = new TableTab(test.Workspaces.Active!.Id, TestApp.Kunden).TrackerFor(_app.KundenDetails, _app.Editing.GateOf(test.Workspaces.Active!.Id))!;
        var elsewhere = new TableTab(dev.Workspaces.Active!.Id, TestApp.Kunden).TrackerFor(_app.KundenDetails, _app.Editing.GateOf(dev.Workspaces.Active!.Id))!;

        Assert.Equal(DataText.WorkspaceWriting, Assert.Throws<RefusedException>(() => opened.AddRow()).Message);
        elsewhere.AddRow();
        held.SetResult();
        Assert.True(await commit);
        opened.AddRow();
        Assert.Single(opened.NewRows);
    }

    /// <summary>
    /// R4a: a rollback that failed with the connection left the grid writes marked as written; a later commit said
    /// "committed" for data Oracle had rolled back.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // review 3.31.0, A28: a closed tab's writes were lost unnoticed
    public async Task Commit_without_the_transaction_that_held_the_writes_is_refused_and_they_are_pending_again(bool closed)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        if (closed)
        {
            workspace.Remove(tab, remember: false);
        }

        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };
        _app.EndTransactions();

        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.False(committed);
        if (!closed)
        {
            Assert.Equal((1, 0), (tab.Changes!.PendingCount, tab.Changes.FlushedCount));
        }

        Assert.StartsWith("Nicht committet: Die Transaktion endete ohne Commit", _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Review 3.75.0 write path, C6 (M31): a form beside the grid holds a typed value it cannot take (WP-21). Writing and
    /// committing stop before anything is written, and the reason shows; every form is asked, a null answer stops nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_form_that_cannot_take_a_typed_value_stops_writing_and_committing(bool commit)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var written = await _app.WriteAsync(scope);
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(workspace.WorkspaceId, CancellationToken.None);
        var asked = new List<string>();
        _app.Shell.BeforeWrite += _ => { asked.Add("fine"); return null; };
        _app.Shell.BeforeWrite += _ => { asked.Add("invalid"); return "Kein gültiges Datum."; };

        Assert.False(commit ? await _app.Editing.CommitAsync(workspace) : await _app.Editing.FlushAsync(workspace));

        Assert.Equal(["fine", "invalid"], asked);
        Assert.Equal("Kein gültiges Datum.", _app.Shell.Notice?.Text);
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal([written], scope.Workspaces.ActionsOf(workspace.WorkspaceId));
        Assert.Equal(0, editor.Commits);
    }

    /// <summary>
    /// Review 3.75.0 write path, C4 (M28): ↶ names the write it takes back; a statement that finished after the tooltip showed
    /// is not taken back unseen.
    /// </summary>
    [Fact]
    public async Task Undo_is_refused_when_another_write_finished_after_the_button_named_one()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var named = await _app.WriteAsync(scope);
        var meanwhile = await _app.WriteAsync(scope);

        Assert.False(await _app.Editing.UndoLastAsync(workspace, named.Id));

        Assert.Equal(TextFormat.Format(DataText.WrittenMeanwhile, meanwhile.Display), _app.Shell.Notice?.Text);
        Assert.Equal([named, meanwhile], scope.Workspaces.ActionsOf(workspace.WorkspaceId));
    }

    /// <summary>
    /// Review 3.75.0 write path, C1 (M27): with nothing written yet, the commit's own flush opens the transaction – the
    /// commit must ask the session after it, not before, or it says "committed" for writes it left open.
    /// </summary>
    [Fact]
    public async Task A_commit_of_pending_changes_only_commits_the_transaction_its_flush_opened()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = (FakeDataEditor)await scope.Workspaces.GetEditorAsync(workspace.WorkspaceId, CancellationToken.None);
        Assert.Equal(TransactionMode.None, editor.Transaction.Mode);

        Assert.True(await _app.Editing.CommitAsync(workspace));

        Assert.Equal(1, editor.Commits);
        Assert.Equal(TransactionMode.None, editor.Transaction.Mode);
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>Review 3.31.0, A31: a new write ends redo, but the history kept the writes taken back until the transaction ended.</summary>
    [Fact]
    public async Task A_new_write_forgets_the_writes_taken_back_before()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var undone = Assert.Single(_app.Editing.SummaryOf(workspace).Undone);
        tab.Changes.DiscardPending();

        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        Assert.True(await _app.Editing.FlushAsync(workspace));

        Assert.Empty(_app.Editing.SummaryOf(workspace).Undone);
        Assert.Null(_app.Editing.History.Undone(workspace.WorkspaceId, undone.Id));
    }

    [Fact]
    public async Task Undoing_a_write_of_a_closed_tab_says_its_changes_are_discarded()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        workspace.Remove(tab, remember: false);

        Assert.True(await _app.Editing.UndoLastAsync(workspace));

        Assert.StartsWith("Zurückgenommen:", _app.Shell.Notice?.Text);
        Assert.EndsWith("der Tab ist geschlossen, die Änderungen sind verworfen.", _app.Shell.Notice?.Text);
    }

    /// <summary>R4a: on Prod, a statement of another tab finishing after the confirmation opened was committed unseen.</summary>
    [Fact]
    public async Task Commit_after_a_confirmation_refuses_writes_it_did_not_show()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var workspace = _app.WorkspaceOf(scope);
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.UnlockAsync(id, TestContext.Current.CancellationToken); // Prod is locked until unlocked (WP-10)
        await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'a'", []), TestContext.Current.CancellationToken);
        var shown = _app.Editing.SummaryOf(workspace).Actions;
        await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'b'", []), TestContext.Current.CancellationToken);
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };

        Assert.False(await _app.Editing.CommitAsync(workspace, shown));
        Assert.False(committed);

        Assert.True(await _app.Editing.CommitAsync(workspace, _app.Editing.SummaryOf(workspace).Actions));
        Assert.True(committed);
    }

    /// <summary>
    /// R11 A9: a write problem during a confirmed commit – resolved, the commit went on without the list it was confirmed with,
    /// and a write that came in while the problem dialog was open was committed unseen.
    /// </summary>
    [Fact]
    public async Task A_commit_continued_after_a_write_problem_still_refuses_writes_it_did_not_show()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var (workspace, tab) = AddTab(scope);
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.UnlockAsync(id, TestContext.Current.CancellationToken);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => editor.LastFlush!.Overwrite?.Contains(operations[0].Change.Id) == true
            ? null
            : new ConcurrencyConflictException(operations[0], []);
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };

        Assert.False(await _app.Editing.CommitAsync(workspace, _app.Editing.SummaryOf(workspace).Actions));
        Assert.True(_app.Editing.Problem?.DuringCommit);
        await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'b'", []), TestContext.Current.CancellationToken);
        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);

        Assert.False(committed);
        Assert.StartsWith("Nicht committet:", _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Code review R11 #2: the commit's own flush wrote the first tab before the second ran into a conflict. That write is
    /// part of what was confirmed (it was pending in the list); continuing must not count it as written since – only a
    /// write of someone else during the dialog.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_commit_continued_after_a_problem_at_the_second_tab_takes_the_first_tab_it_wrote_itself(bool statementMeanwhile)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var (workspace, first) = AddTab(scope);
        var (_, second) = AddTab(scope);
        var id = scope.Workspaces.Active!.Id;
        await scope.Workspaces.UnlockAsync(id, TestContext.Current.CancellationToken);
        first.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        second.Changes!.SetValue(Row(2, "Schulz"), 1, "Schmidt");
        var secondChanges = second.Changes.PendingOperations().Select(o => o.Change.Id).ToList();
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => !operations.Any(o => secondChanges.Contains(o.Change.Id))
                                         || editor.LastFlush!.Overwrite?.Contains(operations[0].Change.Id) == true
            ? null
            : new ConcurrencyConflictException(operations[0], []);
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };

        Assert.False(await _app.Editing.CommitAsync(workspace, _app.Editing.SummaryOf(workspace).Actions));
        Assert.Same(second, _app.Editing.Problem?.Tab);
        if (statementMeanwhile)
        {
            await scope.Workspaces.ExecuteAsync(id, new QuerySpec("UPDATE kunden SET name = 'b'", []), TestContext.Current.CancellationToken);
        }

        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);

        Assert.Equal(!statementMeanwhile, committed);
        Assert.Equal(statementMeanwhile, _app.Shell.Notice?.Text?.StartsWith("Nicht committet:", StringComparison.Ordinal) == true);
    }

    /// <summary>
    /// Review 3.40.0, A1: an UPDATE of the SQL editor waiting for a lock holds the editor but is not in its log yet. A commit
    /// confirmed meanwhile waited for it and committed it unseen; a rollback took it back unseen.
    /// </summary>
    [Fact]
    public async Task Commit_and_rollback_are_refused_while_a_writing_statement_runs()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnExecute = () => { reached.SetResult(); return held.Task; };
        var committed = false;
        _app.OnCommit = () => { committed = true; return Task.CompletedTask; };

        var write = _app.Lifecycle.Statements.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'a'", []), null, TestContext.Current.CancellationToken);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(_app.Editing.IsStatementRunning(workspace.WorkspaceId));
        Assert.False(await _app.Editing.CommitAsync(workspace, _app.Editing.SummaryOf(workspace).Actions));
        Assert.StartsWith("Ein Statement dieses Workspaces läuft noch", _app.Shell.Notice?.Text);
        Assert.False(await _app.Editing.RollbackAsync(workspace));
        Assert.False(await _app.Lifecycle.Statements.DiscardTransactionAsync(workspace)); // the rollback before DDL
        Assert.False(committed);

        _app.OnExecute = null;
        held.SetResult();
        Assert.NotNull((await write).Written);
        Assert.False(_app.Editing.IsStatementRunning(workspace.WorkspaceId));
        Assert.True(await _app.Editing.CommitAsync(workspace, _app.Editing.SummaryOf(workspace).Actions));
        Assert.True(committed);
    }

    /// <summary>
    /// Review 3.40.0, A1: a statement started while a commit runs would wait for it and land in the commit unseen. A PL/SQL
    /// block as well (review 3.75.0 write path, C5, M19).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_writing_statement_is_refused_while_a_commit_runs(bool plsql)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        var written = await _app.WriteAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () => { reached.SetResult(); return held.Task; };

        var commit = _app.Editing.CommitAsync(workspace);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var outcome = plsql
            ? await _app.Lifecycle.Statements.PlSqlAsync(sql, new QuerySpec("BEGIN NULL; END;", []), null, TestContext.Current.CancellationToken)
            : await _app.Lifecycle.Statements.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'a'", []), null, TestContext.Current.CancellationToken);

        Assert.True(outcome.Refused);
        Assert.StartsWith("Änderungen dieses Workspaces werden gerade geschrieben", outcome.Error?.Message);
        Assert.Equal([written], scope.Workspaces.ActionsOf(workspace.WorkspaceId));
        held.SetResult();
        Assert.True(await commit);
    }

    /// <summary>
    /// Review 3.40.0, A2: a commit hanging on a silent VPN had no way out – the leave dialog disabled even "Cancel". The
    /// running write knows when it started (the status bar offers to give up the session after a few seconds), and giving
    /// it up is asked first. WP-101: the question names what is lost and that the commit's outcome is not known afterwards.
    /// </summary>
    [Fact]
    public async Task A_hanging_commit_can_be_given_up_after_a_confirmation()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        await _app.WriteAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () => { reached.SetResult(); return held.Task; };

        var commit = _app.Editing.CommitAsync(workspace);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.NotNull(_app.Editing.BusySince(workspace.WorkspaceId));
        Assert.False(_app.Editing.IsStuck(workspace.WorkspaceId)); // only after a few seconds
        _app.Time.Advance(SessionWaits.StuckAfter);
        Assert.True(_app.Editing.IsStuck(workspace.WorkspaceId)); // review 3.44.0, C2: the clock is the editing's own
        await _app.Lifecycle.RequestResetSession(workspace.WorkspaceId);
        Assert.Equal(workspace.WorkspaceId, _app.Lifecycle.ConfirmReset);
        Assert.True(_app.Lifecycle.ResetMeetsCommit(workspace.WorkspaceId));
        Assert.Contains("(1 Änderung)", _app.Lifecycle.ResetLoss(workspace.WorkspaceId), StringComparison.Ordinal);
        _app.Lifecycle.CancelConfirmation();
        Assert.Null(_app.Lifecycle.ConfirmReset);

        await _app.Lifecycle.RequestResetSession(workspace.WorkspaceId);
        await _app.Lifecycle.ConfirmResetAsync(workspace.WorkspaceId);
        Assert.Null(_app.Lifecycle.ConfirmReset);
        Assert.StartsWith("Session von", _app.Shell.Notice?.Text);

        held.SetResult();
        await commit;
        Assert.Null(_app.Editing.BusySince(workspace.WorkspaceId));
    }

    /// <summary>
    /// Review 3.44.0, A2: an export of all rows holds the workspace's session. Commit waited without a word, and after five
    /// seconds the status bar called the connection hanging and offered to give up the session – cancelling the export and
    /// rolling back the transaction. Writes say why they cannot run now; other workspaces are not affected.
    /// </summary>
    [Fact]
    public async Task An_export_reading_in_the_workspace_refuses_writes_with_a_reason()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var workspace = _app.WorkspaceOf(test);
        var export = _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null, workspaceId: workspace.WorkspaceId);

        Assert.False(await _app.Editing.CommitAsync(workspace));
        Assert.Equal("Ein Export liest gerade über die Session dieses Workspaces (KUNDEN.xlsx) – abwarten oder ihn in der Statusleiste abbrechen.", _app.Shell.Notice?.Text);
        Assert.False(_app.Editing.HoldsSession(workspace.WorkspaceId)); // nothing waits on the session, nothing looks stuck
        Assert.NotNull(_app.Editing.RefusedByExport(workspace.WorkspaceId));
        Assert.Null(_app.Editing.RefusedByExport(_app.WorkspaceOf(dev).WorkspaceId));

        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        var outcome = await _app.Lifecycle.Statements.WriteAsync(
            sql, new QuerySpec("UPDATE kunden SET name = 'x'", []), null, TestContext.Current.CancellationToken);
        Assert.Equal((true, null), (outcome.Refused, outcome.Written));
        Assert.StartsWith("Ein Export liest gerade", outcome.Error?.Message);

        _app.Shell.BackgroundReads.End(export);
        Assert.True(await _app.Editing.CommitAsync(workspace));
    }

    /// <summary>
    /// Review 3.44.0, A1: a writing statement whose tab was closed hung on the VPN – commit and rollback were refused
    /// ("statement running"), and neither the status bar nor the leave dialog offered to give up the session.
    /// </summary>
    [Fact]
    public async Task A_hanging_statement_holds_the_session_until_it_is_given_up()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);

        var statement = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Statement).Run!;
        Assert.True(_app.Editing.HoldsSession(workspace.WorkspaceId));
        Assert.False(_app.Editing.IsBusy(workspace.WorkspaceId)); // the grid may still edit
        Assert.False(_app.Editing.IsStuck(workspace.WorkspaceId));
        _app.Time.Advance(SessionWaits.StuckAfter);
        Assert.True(_app.Editing.IsStuck(workspace.WorkspaceId));

        await _app.Lifecycle.ResetSessionAsync(workspace.WorkspaceId);
        Assert.False(_app.Editing.HoldsSession(workspace.WorkspaceId));
        Assert.False(_app.Editing.IsStatementRunning(workspace.WorkspaceId));

        // The old statement ends late: it does not touch what runs on the new session.
        var next = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Statement).Run!;
        statement.Dispose();
        Assert.True(_app.Editing.IsStatementRunning(workspace.WorkspaceId));
        next.Dispose();
        Assert.False(_app.Editing.HoldsSession(workspace.WorkspaceId));
    }

    /// <summary>
    /// Review 3.40.0, A8: the error dialog masked by the connection shown, not by the one the statement ran on – a Prod
    /// commit failing while Dev was shown listed the Prod bind values.
    /// </summary>
    [Fact]
    public async Task An_error_masks_values_by_the_connection_it_came_from()
    {
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        await prod.Workspaces.UnlockAsync(prod.Workspaces.Active!.Id, TestContext.Current.CancellationToken);
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        await _app.WriteAsync(prod);
        await _app.WriteAsync(dev);
        _app.Window.Show(dev);
        _app.OnCommit = () => Task.FromException(new DatabaseException("ORA-02291: integrity constraint violated", "ORA-02291"));

        Assert.False(await _app.Editing.CommitAsync(_app.WorkspaceOf(prod)));
        Assert.Equal(("ORA-02291", true), (_app.Shell.ErrorDetails?.ErrorCode, _app.Shell.ErrorMasked));

        Assert.False(await _app.Editing.CommitAsync(_app.WorkspaceOf(dev)));
        Assert.Equal(("ORA-02291", false), (_app.Shell.ErrorDetails?.ErrorCode, _app.Shell.ErrorMasked));
    }

    // ---- R4b: what the tests did not cover yet ----

    private static readonly TableDetails Kunden = new(
        TestApp.Kunden,
        [
            new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new ColumnInfo("NAME", "VARCHAR2", 20, true, null, null, true, false, null, 2),
        ],
        ["ID"], [], false);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name]);

    private (WorkspaceTabs Workspace, TableTab Tab) AddTab(ConnectionScope scope)
    {
        var workspace = _app.WorkspaceOf(scope);
        var tab = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        tab.TrackerFor(Kunden, _app.Editing.GateOf(workspace.WorkspaceId));
        workspace.Add(tab);
        return (workspace, tab);
    }

    private static async Task<FakeDataEditor> EditorAsync(ConnectionScope scope) =>
        (FakeDataEditor)await scope.Workspaces.GetEditorAsync(scope.Workspaces.Active!.Id, CancellationToken.None);

    private static LockConflictException Locked(PendingOperation operation) => new(operation, new DatabaseException("ORA-00054: Ressource belegt", "ORA-00054"));

    [Fact]
    public async Task A_commit_oracle_rolled_back_makes_the_grid_writes_pending_again()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var write = _app.Editing.SummaryOf(workspace).Actions[0];
        _app.OnCommit = () =>
        {
            _app.EndTransactions(); // a deferred constraint failed: Oracle rolled back
            return Task.FromException(new DatabaseException("ORA-02091: Transaktion zurückgesetzt", "ORA-02091"));
        };

        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal("ORA-02091", _app.Shell.ErrorDetails?.ErrorCode);
        Assert.Null(_app.Editing.GridWriteOf(workspace.WorkspaceId, write.Id));
    }

    /// <summary>R11 A15: the writes of a closed tab became pending again on a tracker nobody sees – without a word.</summary>
    [Fact]
    public async Task A_commit_oracle_rolled_back_says_the_writes_of_a_closed_tab_are_discarded()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        workspace.Remove(tab, remember: false);
        _app.OnCommit = () =>
        {
            _app.EndTransactions();
            return Task.FromException(new DatabaseException("ORA-02091: Transaktion zurückgesetzt", "ORA-02091"));
        };

        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.Equal("ORA-02091", _app.Shell.ErrorDetails?.ErrorCode);
        Assert.StartsWith("Nicht in der Datenbank: die geschriebenen Änderungen an KUNDEN", _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Review 3.40.0, A6: a connection lost during the COMMIT was taken for a rollback – the changes came back as pending
    /// with nothing said, though the commit may well have arrived (writing again would insert rows twice).
    /// </summary>
    [Fact]
    public async Task A_connection_lost_while_committing_says_the_outcome_is_unknown()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        _app.OnCommit = () =>
        {
            _app.EndTransactions(); // the session is gone with the connection
            return Task.FromException(TestApp.LostError());
        };

        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount)); // nothing vanishes
        Assert.Equal("ORA-03113", _app.Shell.ErrorDetails?.ErrorCode);
        Assert.True(_app.Shell.ErrorDetails?.IsConnectionLost); // the banner still shows
        Assert.StartsWith("Die Verbindung brach während des Commits ab", _app.Shell.ErrorDetails?.Message);
    }

    [Fact]
    public async Task A_failed_rollback_keeps_the_writes_so_it_can_be_tried_again()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var editor = await EditorAsync(scope);
        editor.FailRollback = new DatabaseException("ORA-00600: interner Fehler", "ORA-00600");

        Assert.False(await _app.Editing.RollbackAsync(workspace));

        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal("ORA-00600", _app.Shell.ErrorDetails?.ErrorCode);
        Assert.False(_app.Editing.SummaryOf(workspace).CanUndo); // the session has given the transaction up

        editor.FailRollback = null;
        Assert.True(await _app.Editing.RollbackAsync(workspace));
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.False(_app.Editing.History.Knows(workspace.WorkspaceId));
    }

    /// <summary>
    /// E2E of WP-114 (2026-12-09): an UPDATE of the SQL editor, then Rollback – the open table tab still showed the rolled
    /// back value. Only tabs with a tracker reloaded, and the grid drops an empty one while the rollback runs. Every table tab
    /// reloads once (a time travel tab not: nothing written changes it), as undo of a statement does.
    /// </summary>
    [Fact]
    public async Task A_rollback_of_a_statement_reloads_every_table_tab_once()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, edited) = AddTab(scope);
        edited.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var untracked = new TableTab(workspace.WorkspaceId, TestApp.Kunden); // the grid dropped its empty tracker
        workspace.Add(untracked);
        var travel = new TableTab(workspace.WorkspaceId, TestApp.Kunden)
        {
            TimeTravel = new TimeTravelState(4000, _app.Time.GetLocalNow(), "FREE/FREEPDB1"),
        };
        workspace.Add(travel);
        await _app.WriteAsync(scope);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (tab, command) =>
        {
            if (command == TabCommand.Reload)
            {
                reloaded.Add(tab);
            }
        };

        Assert.True(await _app.Editing.RollbackAsync(workspace));

        Assert.True(ReadsAgain(untracked, reloaded));
        Assert.Equal(1, reloaded.Count(t => t == edited)); // not a second time for its tracker
        Assert.DoesNotContain(travel, reloaded);
        Assert.False(travel.ReloadDue);
    }

    /// <summary>Discarding pending edits without a transaction reloads only their tabs: nothing in the database changed.</summary>
    [Fact]
    public async Task A_rollback_without_a_transaction_reloads_only_the_tabs_with_edits()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, edited) = AddTab(scope);
        edited.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var untracked = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(untracked);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (tab, command) =>
        {
            if (command == TabCommand.Reload)
            {
                reloaded.Add(tab);
            }
        };

        Assert.True(await _app.Editing.RollbackAsync(workspace));

        Assert.Equal([edited], reloaded);
    }

    /// <summary>
    /// Review 3.75.0 write path, C7: a flush over two tabs stops at the second. The first stays written, with its history
    /// (undo finds its tab), the second stays pending, and retry writes only the second.
    /// </summary>
    [Fact]
    public async Task A_flush_that_stops_at_the_second_tab_keeps_the_first_written_and_retries_only_the_second()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, first) = AddTab(scope);
        var (_, second) = AddTab(scope);
        first.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        second.Changes!.SetValue(Row(2, "Schulz"), 1, "Schmidt");
        var secondChanges = second.Changes.PendingOperations().Select(o => o.Change.Id).ToList();
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => operations.Any(o => secondChanges.Contains(o.Change.Id)) ? Locked(operations[0]) : null;

        Assert.False(await _app.Editing.FlushAsync(workspace));

        Assert.Same(second, _app.Editing.Problem?.Tab);
        Assert.Equal(((0, 1), (1, 0)), ((first.Changes.PendingCount, first.Changes.FlushedCount), (second.Changes.PendingCount, second.Changes.FlushedCount)));
        var written = Assert.Single(_app.Editing.SummaryOf(workspace).Actions);
        Assert.Same(first, _app.Editing.History.Find(workspace.WorkspaceId, written.Id)?.Tab);

        var retried = new List<Guid>();
        editor.FailFlush = operations => { retried.AddRange(operations.Select(o => o.Change.Id)); return null; };
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Null(_app.Editing.Problem);
        Assert.Equal(secondChanges, retried);
        Assert.Equal(((0, 1), (0, 1)), ((first.Changes.PendingCount, first.Changes.FlushedCount), (second.Changes.PendingCount, second.Changes.FlushedCount)));
        Assert.Equal(2, _app.Editing.SummaryOf(workspace).Actions.Count);
    }

    [Fact]
    public async Task A_lock_conflict_names_who_holds_the_row_and_retry_writes_once_the_other_session_is_done()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        var holder = new LockHolder(42, "APP_USER", "jdoe", "PC-1234", "MeineApp.exe", null, null);
        _app.LockHolders = [holder];
        editor.FailFlush = operations => Locked(operations[0]);

        Assert.False(await _app.Editing.FlushAsync(workspace));

        var problem = _app.Editing.Problem;
        Assert.IsType<LockConflictException>(problem?.Error);
        Assert.Equal([holder], problem!.Holders);
        Assert.False(problem.DuringCommit);
        Assert.Same(tab, problem.Tab);

        editor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Null(_app.Editing.Problem);
        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// A confirmed commit that stopped at a write problem went on with everything pending by then – also with what a tab in a window
    /// of its own had added while the problem was open, unseen on production.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_confirmed_commit_goes_on_after_a_write_problem_only_with_what_was_shown(bool changedMeanwhile)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => Locked(operations[0]);
        var commits = 0;
        _app.OnCommit = () => { commits++; return Task.CompletedTask; };
        var shown = _app.Editing.SnapshotOf(workspace);
        Assert.False(await _app.Editing.CommitAsync(workspace, shown.Actions, shownRows: shown.PendingRows));

        editor.FailFlush = null;
        if (changedMeanwhile)
        {
            tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        }

        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Equal(changedMeanwhile ? (0, 2) : (1, 0), (commits, tab.Changes.PendingCount));
        Assert.Equal(changedMeanwhile ? GridText.Editing_PendingSinceConfirm : null, changedMeanwhile ? _app.Shell.Notice?.Text : null);
    }

    /// <summary>
    /// Review 3.40.0, A20: the waiting session holds a lock on the table itself once it wrote there – it was listed as
    /// "your workspace", the one that waits.
    /// </summary>
    [Fact]
    public async Task A_lock_conflict_does_not_name_the_waiting_session_itself()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        var own = scope.Workspaces.SessionTagOf(workspace.WorkspaceId);
        var other = new LockHolder(42, "APP_USER", "jdoe", "PC-1234", "MeineApp.exe", null, null);
        _app.LockHolders = [other, new LockHolder(7, "APP_USER", "me", "PC-1", "FerretSharp.exe", "FerretSharp", "Test", own)];
        editor.FailFlush = operations => Locked(operations[0]);

        Assert.False(await _app.Editing.FlushAsync(workspace));

        Assert.NotNull(own);
        Assert.Equal([other], _app.Editing.Problem!.Holders);
    }

    [Fact]
    public async Task Overwrite_writes_the_changed_row_anyway()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var change = tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller").Change!;
        var editor = await EditorAsync(scope);
        var overwritten = new List<Guid>();
        editor.FailFlush = operations =>
        {
            if (editor.LastFlush!.Overwrite?.Contains(operations[0].Change.Id) == true)
            {
                overwritten.Add(operations[0].Change.Id);
                return null;
            }

            return new ConcurrencyConflictException(operations[0], []);
        };

        Assert.False(await _app.Editing.FlushAsync(workspace));
        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);

        Assert.Equal([change.Id], overwritten);
        Assert.Null(_app.Editing.Problem);
        Assert.Equal(1, tab.Changes.FlushedCount);
    }

    /// <summary>
    /// Code review: a tab whose rows wait for "Load" (setting "Load rows") reloaded empty after writing a new row – the
    /// inserted row left the grid. Writing an insert ends the waiting, an update or a new row removed unwritten does not.
    /// </summary>
    [Fact]
    public async Task Writing_a_new_row_ends_waiting_for_the_rows()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.RowsDeferred = true;
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        tab.Changes.Delete(tab.Changes.AddRow());

        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(tab.RowsDeferred);

        tab.Changes.SetValue(tab.Changes.AddRow(), 1, "Neu");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.False(tab.RowsDeferred);
    }

    /// <summary>
    /// R12 B12 (review 3.83.0, C4: without a test): "discard" while another write of the workspace runs keeps the change and says so –
    /// the refused edit went on as an error, or the write went on without the user's answer.
    /// </summary>
    [Fact]
    public async Task Discard_while_another_write_runs_keeps_the_change()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => Locked(operations[0]);
        Assert.False(await _app.Editing.FlushAsync(workspace));

        using (_app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Write).Run!)
        {
            await _app.Editing.ResolveAsync(ProblemChoice.Discard);
        }

        Assert.Equal(1, tab.Changes.PendingCount);
        Assert.Equal(DataText.WorkspaceWriting, _app.Shell.Notice?.Text);
        Assert.Null(_app.Editing.Problem);
    }

    [Fact]
    public async Task Discard_drops_the_change_of_the_row_and_writes_the_rest()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var locked = tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller").Change!;
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        var added = tab.Changes.AddRow();
        tab.Changes.SetValue(added, 1, "Neu");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => operations.FirstOrDefault(o => o.Change == locked || o.Change == added) is { } operation ? Locked(operation) : null;

        Assert.False(await _app.Editing.FlushAsync(workspace));
        await _app.Editing.ResolveAsync(ProblemChoice.Discard); // the existing row: its pending change goes
        await _app.Editing.ResolveAsync(ProblemChoice.Discard); // the new row: it goes

        Assert.Null(_app.Editing.Problem);
        Assert.Null(tab.Changes.Find(locked.Key));
        Assert.Empty(tab.Changes.NewRows);
        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    [Fact]
    public async Task Cancel_leaves_the_changes_pending_and_a_commit_stopped_by_a_problem_goes_on_after_retry()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => Locked(operations[0]);
        var commits = 0;
        _app.OnCommit = () =>
        {
            commits++;
            return Task.CompletedTask;
        };

        Assert.False(await _app.Editing.CommitAsync(workspace));
        Assert.True(_app.Editing.Problem?.DuringCommit);
        await _app.Editing.ResolveAsync(ProblemChoice.Cancel);
        Assert.Null(_app.Editing.Problem);
        Assert.Equal((1, 0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount, commits));

        Assert.False(await _app.Editing.CommitAsync(workspace));
        editor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Equal(1, commits);
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// R11 A13: one problem for all workspaces – a commit of another workspace that ran into a problem meanwhile replaced the
    /// one waiting, and the first commit never went on. Each workspace keeps its problem; the dialog shows one at a time.
    /// </summary>
    [Fact]
    public async Task A_problem_of_another_workspace_waits_behind_the_one_shown_and_both_commits_go_on()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        var (first, firstTab) = AddTab(test);
        var (second, secondTab) = AddTab(dev);
        firstTab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        secondTab.Changes!.SetValue(Row(2, "Lang"), 1, "Kurz");
        var (firstEditor, secondEditor) = (await EditorAsync(test), await EditorAsync(dev));
        firstEditor.FailFlush = operations => Locked(operations[0]);
        secondEditor.FailFlush = operations => Locked(operations[0]);
        var commits = 0;
        _app.OnCommit = () =>
        {
            Interlocked.Increment(ref commits);
            return Task.CompletedTask;
        };

        Assert.False(await _app.Editing.CommitAsync(first));
        Assert.False(await _app.Editing.CommitAsync(second));

        Assert.Same(firstTab, _app.Editing.Problem?.Tab);
        firstEditor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);
        Assert.Same(secondTab, _app.Editing.Problem?.Tab);
        secondEditor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Null(_app.Editing.Problem);
        Assert.Equal(2, commits);
        Assert.Equal((0, 0, 0, 0), (firstTab.Changes.PendingCount, firstTab.Changes.FlushedCount, secondTab.Changes.PendingCount, secondTab.Changes.FlushedCount));
    }

    /// <summary>
    /// R11 A13: a write that hung while its session was given up ended later on the old session. Done, it marked the
    /// changes as written – a commit on the new session would have said "committed" without them; failed, its problem
    /// asked about a session that is gone. Neither applies to the new session.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_write_that_ends_after_its_session_was_given_up_leaves_the_changes_pending(bool fails)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        editor.HoldFlush = () =>
        {
            reached.SetResult();
            return held.Task;
        };
        editor.FailFlush = fails ? operations => Locked(operations[0]) : null;

        var hanging = _app.Editing.FlushAsync(workspace);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _app.Editing.SessionReset(workspace);
        editor.HoldFlush = null;
        held.SetResult();

        Assert.False(await hanging);
        Assert.Null(_app.Editing.Problem);
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// Review 3.76.0 structure, B10: a redo that hung while its session was given up put its write back into the history – of
    /// the new session, which never wrote it. ↷ offered it again on a transaction that does not hold it.
    /// </summary>
    [Fact]
    public async Task A_redo_that_ends_after_its_session_was_given_up_leaves_nothing_in_the_new_history()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var undone = Assert.Single(_app.Editing.SummaryOf(workspace).Undone);
        var editor = await EditorAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        editor.HoldFlush = () =>
        {
            reached.SetResult();
            return held.Task;
        };

        var hanging = _app.Editing.RedoGridAsync(workspace, undone.Id);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _app.Editing.SessionReset(workspace);
        editor.HoldFlush = null;
        held.SetResult();

        Assert.False(await hanging);
        Assert.Null(_app.Editing.History.Undone(workspace.WorkspaceId, undone.Id));
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// Review 3.76.0 structure, B11: a commit that hung while its session was given up and came back after all cleared every
    /// tab's changes – also those edited on the new session. It says the commit went through and clears nothing; as an error
    /// that stays, not a notice that goes by (R12 review, 3).
    /// </summary>
    [Fact]
    public async Task A_commit_that_comes_back_after_its_session_was_given_up_clears_nothing_edited_since()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () =>
        {
            reached.SetResult();
            return held.Task;
        };

        var hanging = _app.Editing.CommitAsync(workspace);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _app.Editing.SessionReset(workspace); // the written change is pending again
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz"); // edited on the new session
        var diff = _app.Shell.OpenDataDiff(workspace);
        diff.Begin(1);
        diff.Set(DataDiffResult.Pending(new DataDiffEntry(TestApp.Kunden.Ref, [])), 1);
        diff.End();
        held.SetResult();

        Assert.False(await hanging);
        Assert.Null(diff.ResultOf(TestApp.Kunden.Ref)); // compared before the commit was known: rows brought back would come twice (R20)
        Assert.Equal((2, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(FerretSharp.UI.Resources.GridText.Editing_CommitAfterReset, _app.Shell.ErrorDetails?.Message);
    }

    /// <summary>
    /// WP-101: giving up the session of a hanging rollback loses nothing the rollback would not have discarded – no question
    /// before it, and it discards what the rollback would have, written and pending (review WP-101, 5: the written change
    /// stood pending again, and the rollback ended silently as cancelled on the closed session). B11, R12 review 3: a rollback
    /// that comes back after that keeps what is pending now (it belongs to the new session) and says why; one that ends as
    /// cancelled (the real silent path) leaves the notice of the discard.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Giving_up_a_hanging_rollback_discards_everything_and_keeps_what_is_edited_on_the_new_session(bool comesBack)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes.SetValue(Row(3, "Kurz"), 1, "Lang");
        var editor = await EditorAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        editor.HoldRollback = () =>
        {
            reached.SetResult();
            return held.Task;
        };

        var hanging = _app.Editing.RollbackAsync(workspace);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(_app.Lifecycle.ResetMeetsCommit(workspace.WorkspaceId));
        await _app.Lifecycle.RequestResetSession(workspace.WorkspaceId);
        Assert.Null(_app.Lifecycle.ConfirmReset);
        Assert.Equal((0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        var discarded = TextFormat.Format(FerretSharp.UI.Resources.ShellText.Lifecycle_SessionResetRolledBack, _app.Lifecycle.WorkspaceName(workspace.WorkspaceId));
        Assert.Equal(discarded, _app.Shell.Notice?.Text);
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz"); // edited on the new session
        if (comesBack)
        {
            held.SetResult();
        }
        else
        {
            held.SetException(new OperationCanceledException("The session was closed."));
        }

        Assert.False(await hanging);
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(comesBack ? FerretSharp.UI.Resources.GridText.Editing_RollbackAfterReset : discarded, _app.Shell.Notice?.Text);
    }

    /// <summary>R11 A12: a row redone and edited again blocked the redo of another write of the tab ("edited since").</summary>
    [Fact]
    public async Task A_row_redone_and_edited_again_does_not_block_the_redo_of_another_write()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));

        Assert.True(await _app.Editing.RedoGridAsync(workspace, _app.Editing.SummaryOf(workspace).Undone[0].Id)); // row 1
        tab.Changes.SetValue(Row(1, "Meier"), 1, "Schulz");

        Assert.Null(_app.Editing.RedoBlocker(workspace));
        Assert.True(await _app.Editing.RedoGridAsync(workspace, Assert.Single(_app.Editing.SummaryOf(workspace).Undone).Id)); // row 2
    }

    /// <summary>
    /// A redo stopped by a write problem, or failing with another database error (WP-85, code review of `small-pk-edit`: it was
    /// no longer taken back – ↷ said "tab closed" though its changes were pending again), stays redoable.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_redo_that_fails_stays_redoable(bool writeProblem)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var undone = Assert.Single(_app.Editing.SummaryOf(workspace).Undone);
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => writeProblem ? Locked(operations[0]) : new DatabaseException("ORA-00600: interner Fehler", "ORA-00600");

        Assert.False(await _app.Editing.RedoGridAsync(workspace, undone.Id));

        Assert.Equal(writeProblem, _app.Editing.Problem is not null); // else the error was shown
        Assert.Null(_app.Editing.RedoBlocker(workspace));
        Assert.NotNull(_app.Editing.History.Undone(workspace.WorkspaceId, undone.Id));
        Assert.Equal(1, tab.Changes.PendingCount);

        if (writeProblem)
        {
            await _app.Editing.ResolveAsync(ProblemChoice.Cancel);
        }

        editor.FailFlush = null;
        Assert.True(await _app.Editing.RedoGridAsync(workspace, undone.Id));
        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(undone.Id, Assert.Single(editor.Actions).RedoOf);
    }

    /// <summary>Review 3.31.0, A13: "overwrite" stayed after cancel and skipped the check of a later write of the row.</summary>
    [Fact]
    public async Task An_overwrite_chosen_before_a_cancel_does_not_carry_over_to_the_next_write()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => editor.LastFlush!.Overwrite?.Contains(operations[0].Change.Id) == true
            ? Locked(operations[0]) // overwritten, but then the row is locked
            : new ConcurrencyConflictException(operations[0], []);

        Assert.False(await _app.Editing.FlushAsync(workspace));
        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);
        Assert.IsType<LockConflictException>(_app.Editing.Problem?.Error);
        await _app.Editing.ResolveAsync(ProblemChoice.Cancel);

        Assert.False(await _app.Editing.FlushAsync(workspace));
        Assert.True(editor.LastFlush!.Overwrite is null or { Count: 0 });
        Assert.IsType<ConcurrencyConflictException>(_app.Editing.Problem?.Error);
    }

    /// <summary>Review 3.31.0, A14: resolving a redo's problem wrote everything pending of every tab, without the redo.</summary>
    [Fact]
    public async Task Retrying_a_stopped_redo_writes_only_the_redo()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var undone = Assert.Single(_app.Editing.SummaryOf(workspace).Undone);
        var (_, other) = AddTab(scope); // a second tab of the same workspace
        other.Changes!.SetValue(Row(2, "Lang"), 1, "Kurz"); // pending elsewhere, not part of the redo
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => Locked(operations[0]);

        Assert.False(await _app.Editing.RedoGridAsync(workspace, undone.Id));
        Assert.Equal(undone.Id, _app.Editing.Problem?.Attempt.RedoOf);
        editor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Null(_app.Editing.Problem);
        Assert.Equal(undone.Id, Assert.Single(editor.Actions).RedoOf);
        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal((1, 0), (other.Changes.PendingCount, other.Changes.FlushedCount));
    }

    /// <summary>
    /// R4b: closing a workspace from the workspace bar left what the editing kept of it until the connection closed; R12
    /// review, 8: its trackers' gate stayed until the app ended.
    /// </summary>
    [Fact]
    public async Task Closing_a_workspace_forgets_its_write_history()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        tab.Changes.DiscardPending(); // nothing left to lose, but the write taken back is still known
        ((FakeDataEditor)await scope.Workspaces.GetEditorAsync(workspace.WorkspaceId, CancellationToken.None)).End(); // nor a transaction
        Assert.True(_app.Editing.History.Knows(workspace.WorkspaceId));
        var gate = _app.Editing.GateOf(workspace.WorkspaceId);
        await scope.Workspaces.CreateAsync();
        _app.Shell.SyncWorkspaces(scope.Id, scope.Workspaces.Open, scope.Workspaces.Active?.Id, scope.Active.Schema!);

        await _app.Lifecycle.CloseWorkspaceAsync(workspace.WorkspaceId);

        Assert.Null(_app.Lifecycle.PendingLeave);
        Assert.False(scope.Workspaces.Find(workspace.WorkspaceId)!.IsOpen);
        Assert.False(_app.Editing.History.Knows(workspace.WorkspaceId));
        Assert.NotSame(gate, _app.Editing.GateOf(workspace.WorkspaceId)); // a new one: the old was let go
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    // ---------- deep review 3.84.0 write path ----------

    /// <summary>
    /// A10: "overwrite", but the write could not go on – a statement ran or had ended, a form could not take its value, an export read, a
    /// row had come in, the database failed. The choice stayed, and the next write took the row without looking whether someone had changed it
    /// again. Written, it is over as well.
    /// </summary>
    [Theory]
    [InlineData("statement runs")]
    [InlineData("statement ended")]
    [InlineData("form")]
    [InlineData("export")]
    [InlineData("row added")]
    [InlineData("database error")]
    [InlineData("written and undone")]
    [InlineData("redo fails")]
    [InlineData("redo no longer possible")]
    public async Task Overwrite_counts_for_the_attempt_it_was_chosen_in_and_no_other(string what)
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        var redo = what.StartsWith("redo", StringComparison.Ordinal);
        if (redo)
        {
            Assert.True(await _app.Editing.FlushAsync(workspace));
            Assert.True(await _app.Editing.UndoLastAsync(workspace));
        }

        var fails = false;
        editor.FailFlush = operations => editor.LastFlush!.Overwrite?.Contains(operations[0].Change.Id) != true ? new ConcurrencyConflictException(operations[0], [])
            : fails ? TestApp.LostError() : null;
        var shown = _app.Editing.SnapshotOf(workspace);
        Assert.False(await (redo ? _app.Editing.RedoGridAsync(workspace, shown.Undone[0].Id)
            : what == "written and undone" ? _app.Editing.FlushAsync(workspace)
            : _app.Editing.CommitAsync(workspace, shown.Actions, shownRows: shown.PendingRows)));
        var invalid = false;
        _app.Shell.BeforeWrite += _ => invalid ? "Kein gültiges Datum." : null;
        IDisposable? running = null;
        BackgroundRead? export = null;
        switch (what)
        {
            case "statement runs":
                running = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Statement).Run;
                break;
            case "statement ended" or "redo no longer possible":
                await scope.Workspaces.ExecuteAsync(workspace.WorkspaceId, new QuerySpec("UPDATE kunden SET name = 'b'", []), ct);
                break;
            case "form":
                invalid = true;
                break;
            case "export":
                export = _app.Shell.BackgroundReads.Start("K.xlsx", null, workspaceId: workspace.WorkspaceId);
                break;
            case "row added":
                tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
                break;
            default:
                fails = what is "database error" or "redo fails";
                break;
        }

        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);

        Assert.Equal((0, null), (editor.Commits, _app.Editing.Problem));
        if (what == "written and undone")
        {
            Assert.True(await _app.Editing.UndoLastAsync(workspace));
        }

        (invalid, fails) = (false, false);
        running?.Dispose();
        if (export is not null)
        {
            _app.Shell.BackgroundReads.End(export);
        }

        Assert.False(await _app.Editing.FlushAsync(workspace));
        Assert.IsType<ConcurrencyConflictException>(_app.Editing.Problem?.Error); // asked again
    }

    /// <summary>
    /// A9: a commit waiting for its session to open while that session was given up went on in the next one: written there, its rows stayed
    /// pending, and the next write inserted them a second time.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_waited_for_a_session_given_up_does_nothing_in_the_next_one(bool commit)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        await scope.Workspaces.ResetSessionAsync(workspace.WorkspaceId); // the next access opens a new one
        using var open = new ManualResetEventSlim();
        var attempts = _app.OpenAttempts;
        _app.FailOpen = () =>
        {
            open.Wait(Wait.Limit);
            return null;
        };
        var running = commit ? _app.Editing.CommitAsync(workspace) : _app.Editing.FlushAsync(workspace);
        await Wait.UntilAsync(() => _app.OpenAttempts > attempts, "the session is opening");

        var given = scope.Workspaces.ResetSessionAsync(workspace.WorkspaceId); // "Disconnect session", as the lifecycle does it
        _app.Editing.SessionReset(workspace);
        _app.FailOpen = null;
        var next = await EditorAsync(scope);
        open.Set();

        Assert.False(await running);
        await given;
        Assert.Null(next.LastFlush);
        Assert.All(_app.Editors, editor => Assert.Null(editor.LastFlush)); // nor in the one given up
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>
    /// A13, A14: a tab without changes of its own shows what the transaction held – after a commit Oracle rolled back, and after the undo of
    /// a write whose tab was closed and the table opened again.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tabs_that_only_show_written_rows_are_read_again_once_those_are_gone(bool commitFails)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        workspace.Remove(tab, remember: false);
        var shown = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(shown);
        var other = new TableTab(workspace.WorkspaceId, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table));
        workspace.Add(other);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (t, command) => reloaded.AddRange(command == TabCommand.Reload ? [t] : []);
        _app.OnCommit = () =>
        {
            _app.EndTransactions();
            return Task.FromException(new DatabaseException("ORA-02091: Transaktion zurückgesetzt", "ORA-02091"));
        };

        Assert.Equal(!commitFails, await (commitFails ? _app.Editing.CommitAsync(workspace) : _app.Editing.UndoLastAsync(workspace)));

        Assert.True(ReadsAgain(shown, reloaded));
        Assert.Equal(commitFails, ReadsAgain(other, reloaded)); // an undo of a grid write changes only its table
    }

    /// <summary>A14: another tab of the table shows what was written, not only what is gone again.</summary>
    [Fact]
    public async Task A_write_is_read_by_the_other_tabs_of_its_table()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var same = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(same);
        var other = new TableTab(workspace.WorkspaceId, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table));
        workspace.Add(other);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (t, command) => reloaded.AddRange(command == TabCommand.Reload ? [t] : []);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");

        Assert.True(await _app.Editing.FlushAsync(workspace));

        Assert.Equal((true, true, false), (ReadsAgain(tab, reloaded), ReadsAgain(same, reloaded), ReadsAgain(other, reloaded)));
    }

    /// <summary>At once, or – hidden, without changes of its own – once it is shown (deep review 3.84.0 long-run, LB1).</summary>
    private static bool ReadsAgain(TableTab tab, List<WorkspaceTab> reloaded) => tab.ReloadDue != reloaded.Contains(tab);

    /// <summary>
    /// LB1: a statement read all rows held of every tab visited again. Only the tab seen reads at once, and one with changes of its own: they are
    /// laid over its rows.
    /// </summary>
    [Fact]
    public async Task A_statement_reads_hidden_tabs_again_only_once_they_are_shown()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, edited) = AddTab(scope);
        edited.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var hidden = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(hidden);
        var shown = _app.Shell.OpenTableIn(workspace.WorkspaceId, new TableSummary("APP_USER", "AUFTRAG", TableKind.Table))!;
        Assert.True(_app.Shell.Shows(shown));
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (t, command) => reloaded.AddRange(command == TabCommand.Reload ? [t] : []);
        hidden.Loaded.Counted(7);

        _app.Shell.ReloadTableTabs(workspace.WorkspaceId);

        Assert.Equal((true, true, false), (reloaded.Contains(shown), reloaded.Contains(edited), reloaded.Contains(hidden)));
        Assert.Equal((false, false, true), (shown.ReloadDue, edited.ReloadDue, hidden.ReloadDue));
        Assert.Null(hidden.Loaded.Total); // the jump trail shows no count from before the write

        // The tab another one follows reads though hidden: the other shows the rows of its focused row (code review of R35, 3).
        hidden.ReloadDue = false;
        hidden.Loaded.Counted(12);
        shown.LinkTo(new TabLink(hidden, new FkLink(new ForeignKeyInfo("FK", hidden.Table.Ref, ["ID"], shown.Table.Ref, ["ID"], FkSource.Declared), JumpDirection.Outgoing), null, []));
        _app.Shell.ReloadTableTabs(workspace.WorkspaceId);
        Assert.Equal((true, false, 12L), (reloaded.Contains(hidden), hidden.ReloadDue, hidden.Loaded.Total));
    }

    /// <summary>
    /// A20: who holds the lock is asked on the explorer session, which may be busy. The question comes without the names after a moment;
    /// with the session given up meanwhile it does not come at all.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Who_holds_a_lock_keeps_the_question_waiting_only_for_a_moment(bool givenUp)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        (await EditorAsync(scope)).FailFlush = operations => Locked(operations[0]);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource();
        _app.OnLockHolders = _ => { asked.TrySetResult(); return answer.Task; };
        var writing = _app.Editing.FlushAsync(workspace);
        await asked.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        if (givenUp)
        {
            await _app.Lifecycle.ResetSessionAsync(workspace.WorkspaceId);
            answer.SetResult();
        }
        else
        {
            _app.Time.Advance(WorkspaceEditing.LockHolderLimit);
        }

        Assert.False(await writing.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken));
        Assert.Equal((!givenUp, (IReadOnlyList<LockHolder>?)null), (_app.Editing.Problem is not null, _app.Editing.Problem?.Holders));
        answer.TrySetResult();
    }

    /// <summary>A21: a write from a tab's own window took the place of the commit that waited for an answer; "try again" then only wrote.</summary>
    [Fact]
    public async Task A_write_waits_while_another_one_waits_for_its_answer()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => Locked(operations[0]);
        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.False(await _app.Editing.FlushAsync(workspace));
        Assert.Equal(GridText.Editing_AnswerFirst, _app.Shell.Notice?.Text);
        Assert.True(_app.Editing.Problem?.DuringCommit);

        editor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);
        Assert.Equal(1, editor.Commits);
    }

    /// <summary>A23: the connection was closed before the COMMIT was sent; "nobody knows whether it arrived" was said all the same.</summary>
    [Fact]
    public async Task A_commit_that_was_never_sent_leaves_nothing_open()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        _app.OnCommit = () =>
        {
            _app.EndTransactions();
            return Task.FromException(new DatabaseException(OracleText.ConnectionLost) { IsConnectionLost = true, WasSent = false });
        };

        Assert.False(await _app.Editing.CommitAsync(workspace));

        Assert.Equal(OracleText.ConnectionLost, _app.Shell.ErrorDetails?.Message);
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>A17: a value typed while the workspace was being locked was pending where nothing can be written.</summary>
    [Fact]
    public async Task Nothing_is_edited_while_the_workspace_is_locked_or_unlocked()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var (locking, _) = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Lock);

        Assert.Throws<RefusedException>(() => tab.Changes!.AddRow());
        locking!.Dispose();
        tab.Changes!.AddRow();
    }

    /// <summary>A22: a statement that came back from a session given up meanwhile counted as written in the new one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_statement_that_ends_after_its_session_was_given_up_counts_as_cancelled(bool block)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "");
        workspace.Add(sql);
        var editor = await EditorAsync(scope);
        editor.PlSqlEndsTransaction = block;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnExecute = () => { reached.SetResult(); return held.Task; };

        var running = block
            ? _app.Lifecycle.Statements.PlSqlAsync(sql, new QuerySpec("BEGIN NULL; END;", []), null, TestContext.Current.CancellationToken)
            : _app.Lifecycle.Statements.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'b'", []), null, TestContext.Current.CancellationToken);
        await reached.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        _app.Editing.SessionReset(workspace);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        editor.FailFlush = operations => Locked(operations[0]);
        Assert.False(await _app.Editing.FlushAsync(workspace)); // waits for an answer, in the new session
        held.SetResult();

        Assert.True((await running).Cancelled);
        Assert.NotNull(_app.Editing.Problem);
    }

    /// <summary>A22: a copy or a redone statement likewise.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copy_or_redo_that_ends_after_its_session_was_given_up_did_not_happen(bool copy)
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, _) = AddTab(scope);
        var editor = await EditorAsync(scope);
        await _app.WriteAsync(scope);
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        editor.HoldCopy = _ => { reached.SetResult(); return held.Task; };

        var running = copy
            ? _app.Editing.CopyAsync(workspace, new CopyWrite("KUNDEN", []), ct)
            : _app.Editing.RedoStatementAsync(workspace, _app.Editing.SummaryOf(workspace).Undone[0].Id, ct);
        await reached.Task.WaitAsync(Wait.Limit, ct);
        _app.Editing.SessionReset(workspace);
        held.SetResult();

        Assert.Null(await running);
    }

    /// <summary>
    /// A copy of rows from Prod into Test, taken back and written again: what Oracle says about a value of theirs stays out of the notices, as when
    /// it was written the first time (deep review 3.83.0 copy-export-restore, A14; no test noticed it for the redo, random breaks of R34).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copy_from_prod_that_fails_when_redone_names_no_value(bool masks)
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, _) = AddTab(scope);
        var editor = await EditorAsync(scope);
        Assert.NotNull(await _app.Editing.CopyAsync(workspace, new CopyWrite("KUNDEN", []) { MasksValues = masks }, ct));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        editor.HoldCopy = _ => throw new DatabaseException("ORA-00001: unique constraint violated on 'Muster'", "ORA-00001");

        Assert.Null(await _app.Editing.RedoStatementAsync(workspace, _app.Editing.SummaryOf(workspace).Undone[0].Id, ct));

        var noted = _app.Shell.Work.Notices.Entries[0];
        Assert.Contains("ORA-00001", string.Join(" ", noted.Warnings), StringComparison.Ordinal);
        Assert.Equal(masks, !string.Join(" ", noted.Warnings).Contains("Muster", StringComparison.Ordinal));
    }

    /// <summary>A9, A13: a commit that fails after its session was given up takes nothing back that the new session wrote.</summary>
    [Fact]
    public async Task A_commit_that_fails_after_its_session_was_given_up_leaves_the_new_writes_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        await _app.WriteAsync(scope);
        var editor = await EditorAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _app.OnCommit = () => { reached.SetResult(); return held.Task; };
        var hanging = _app.Editing.CommitAsync(workspace);
        await reached.Task.WaitAsync(Wait.Limit, ct);

        var closing = _app.Lifecycle.ResetSessionAsync(workspace.WorkspaceId);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace)); // on the new session
        editor.End();
        held.SetException(new DatabaseException("ORA-03113: Verbindung verloren", "ORA-03113"));

        Assert.False(await hanging);
        await closing;
        Assert.Equal((0, 1), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }

    /// <summary>A29: two rows of a table that references itself, marked for deletion in the order that does not work.</summary>
    [Fact]
    public async Task Rows_that_point_to_each_other_are_written_in_the_order_their_key_needs()
    {
        _app.ForeignKeys = [new ForeignKeyInfo("FK_CHEF", TestApp.Kunden.Ref, ["NAME"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared)];
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.Delete([Row(1, "x"), Row(2, "1")]); // 2 points to 1
        var order = new List<RowKey>();
        (await EditorAsync(scope)).FailFlush = operations => { order.AddRange(operations.Select(o => o.Key)); return null; };

        Assert.True(await _app.Editing.FlushAsync(workspace));

        Assert.Equal([new RowKey.PrimaryKey([2m]), new RowKey.PrimaryKey([1m])], order);
    }

    /// <summary>
    /// C: the rollback before DDL hangs and its session is given up: what was written is pending again and pending edits stay, as the
    /// confirmation said – unlike "Rollback", which discards both. Either way every tab reads anew.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Giving_up_a_hanging_rollback_keeps_the_edits_only_before_ddl(bool beforeDdl)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        var untracked = new TableTab(workspace.WorkspaceId, TestApp.Kunden);
        workspace.Add(untracked);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        (await EditorAsync(scope)).HoldRollback = () => { reached.SetResult(); return held.Task; };
        var hanging = beforeDdl ? _app.Lifecycle.Statements.DiscardTransactionAsync(workspace) : _app.Editing.RollbackAsync(workspace);
        await reached.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (t, command) => reloaded.AddRange(command == TabCommand.Reload ? [t] : []);

        await _app.Lifecycle.RequestResetSession(workspace.WorkspaceId);

        Assert.Equal((beforeDdl ? 2 : 0, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.True(ReadsAgain(untracked, reloaded));
        held.SetResult();
        Assert.False(await hanging);
        Assert.Equal(beforeDdl ? 2 : 0, tab.Changes.PendingCount);
    }

    /// <summary>C: a session that closes slowly holds nobody up: the workspace is free as soon as it was given up.</summary>
    [Fact]
    public async Task A_workspace_is_free_before_the_session_given_up_has_closed()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var closing = new TaskCompletionSource();
        _app.OnClose = () => closing.Task;

        var reset = _app.Lifecycle.ResetSessionAsync(workspace.WorkspaceId);
        try
        {
            Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
            Assert.True(await _app.Editing.FlushAsync(workspace).WaitAsync(Wait.Limit, TestContext.Current.CancellationToken));
        }
        finally
        {
            closing.SetResult();
        }

        await reset;
    }

    /// <summary>C: ↷ names one write; only that one is written again.</summary>
    [Fact]
    public async Task A_redo_of_another_write_than_the_next_is_refused()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));

        Assert.False(await _app.Editing.RedoGridAsync(workspace, Guid.NewGuid()));

        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Equal(DataText.RedoNotPossible, _app.Shell.Notice?.Text);
    }

    /// <summary>C: two writes taken back, the first redone: the second still waits, and an edit of its row blocks its redo.</summary>
    [Fact]
    public async Task An_edit_blocks_the_redo_of_the_write_that_still_waits()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.True(await _app.Editing.RedoGridAsync(workspace, _app.Editing.SummaryOf(workspace).Undone[0].Id));

        tab.Changes.SetValue(Row(2, "Lang"), 1, "Anders");

        Assert.NotNull(_app.Editing.RedoBlocker(workspace));
    }

    /// <summary>C: a statement or a copy ends redo; the grid write taken back before is no longer kept.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_statement_or_copy_forgets_the_writes_taken_back(bool copy)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var write = Assert.Single(_app.Editing.SummaryOf(workspace).Actions);
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.NotNull(_app.Editing.History.Undone(workspace.WorkspaceId, write.Id));

        if (copy)
        {
            Assert.NotNull(await _app.Editing.CopyAsync(workspace, new CopyWrite("KUNDEN", []), TestContext.Current.CancellationToken));
        }
        else
        {
            var sql = new SqlTab(workspace.WorkspaceId, "");
            await _app.Lifecycle.Statements.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'b'", []), null, TestContext.Current.CancellationToken);
        }

        Assert.Null(_app.Editing.History.Undone(workspace.WorkspaceId, write.Id));
    }

    /// <summary>
    /// C: two workspaces wait for an answer. While the first click asks another window whether a value is typed there, the second must not
    /// answer the question that comes next.
    /// </summary>
    [Fact]
    public async Task A_second_click_does_not_answer_the_question_of_the_next_workspace()
    {
        var first = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(first);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        (await EditorAsync(first)).FailFlush = operations => Locked(operations[0]);
        Assert.False(await _app.Editing.FlushAsync(workspace));
        var typing = new TaskCompletionSource<bool>();
        _app.Shell.ShowInOwnWindow(tab)!.Typing = () => typing.Task;
        var second = await _app.OpenAsync(TestApp.Profile("Dev"));
        var (other, otherTab) = AddTab(second);
        otherTab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(second);
        editor.FailFlush = operations => editor.LastFlush!.Overwrite?.Count > 0 ? null : new ConcurrencyConflictException(operations[0], []);
        Assert.False(await _app.Editing.FlushAsync(other));

        var clicks = new[] { _app.Lifecycle.ResolveProblemAsync(ProblemChoice.Discard), _app.Lifecycle.ResolveProblemAsync(ProblemChoice.Overwrite) };
        typing.SetResult(false);
        await Task.WhenAll(clicks);

        Assert.Equal(other.WorkspaceId, _app.Editing.Problem?.WorkspaceId);
        Assert.Equal((1, 0), (otherTab.Changes.PendingCount, otherTab.Changes.FlushedCount));
    }

    /// <summary>C: the user agreed to drop what a form cannot take; a commit that goes on after a write problem must not stop there.</summary>
    [Fact]
    public async Task A_commit_goes_on_past_a_form_value_the_user_dropped()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        var editor = await EditorAsync(scope);
        _app.Shell.BeforeWrite += _ => "Kein gültiges Datum.";
        editor.FailFlush = operations => Locked(operations[0]);
        Assert.False(await _app.Editing.CommitAsync(workspace, formsDropped: true));

        editor.FailFlush = null;
        await _app.Editing.ResolveAsync(ProblemChoice.Retry);

        Assert.Equal(1, editor.Commits);
    }

    /// <summary>Code review R24, 2: a redo of two rows – "overwrite" the first, "discard" the second – ended without ending the first answer.</summary>
    [Fact]
    public async Task Overwrite_is_over_with_a_redo_that_ends_with_discard()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        tab.Changes.SetValue(Row(2, "Lang"), 1, "Kurz");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        var editor = await EditorAsync(scope);
        editor.FailFlush = operations => operations.FirstOrDefault(o => editor.LastFlush!.Overwrite?.Contains(o.Change.Id) != true) is { } first
            ? new ConcurrencyConflictException(first, []) : null;
        Assert.False(await _app.Editing.RedoGridAsync(workspace, _app.Editing.SummaryOf(workspace).Undone[0].Id));
        await _app.Editing.ResolveAsync(ProblemChoice.Overwrite);
        await _app.Editing.ResolveAsync(ProblemChoice.Discard);
        Assert.Equal((null, 1), (_app.Editing.Problem, tab.Changes.PendingCount));

        Assert.False(await _app.Editing.FlushAsync(workspace));
        Assert.NotNull(_app.Editing.Problem); // asked again
    }

    /// <summary>Code review R24, 4: written, marked deleted, then the transaction ended without a commit – the row is nowhere, the tab without changes.</summary>
    [Fact]
    public async Task A_new_row_deleted_in_a_transaction_that_ended_leaves_no_change_behind()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        var added = tab.Changes!.AddRow();
        tab.Changes.SetValue(added, 0, "7");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes.Delete(new RowData(added.Key, [added.ValueOf(0), null]));

        _app.Editing.SessionReset(workspace);

        Assert.False(tab.Changes.HasChanges);
    }

    /// <summary>C: an undo that comes back after its session was given up takes nothing back in the new one.</summary>
    [Fact]
    public async Task An_undo_that_ends_after_its_session_was_given_up_changes_nothing()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var (workspace, tab) = AddTab(scope);
        tab.Changes!.SetValue(Row(1, "Meier"), 1, "Müller");
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var editor = await EditorAsync(scope);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        editor.HoldUndo = () => { reached.SetResult(); return held.Task; };

        var undoing = _app.Editing.UndoLastAsync(workspace);
        await reached.Task.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);
        _app.Editing.SessionReset(workspace);
        var notice = _app.Shell.Notice;
        held.SetResult();

        Assert.False(await undoing);
        Assert.Same(notice, _app.Shell.Notice);
        Assert.Equal((1, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
    }
}
