using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// What happens to the workspaces and their uncommitted changes (R2, out of <c>Shell.razor</c>): commit and rollback (with
/// the confirmations they need), unlocking and locking, connecting, disconnecting, deleting a connection, closing tabs –
/// and before anything that would drop changes, asking first (<see cref="GuardAsync(string, IReadOnlyList{WorkspaceTabs}, Func{Task})"/>).
/// Owned by the shell and cascaded; the dialogs it asks for are shown by <c>DialogHost</c>. Runs on the UI thread.
/// WP-24: several connections can be open; actions on a workspace go to its connection, the rest to the one its window
/// shows (WP-112: one lifecycle per window).
/// </summary>
public sealed partial class WorkspaceLifecycle(
    ShellState shell,
    ConnectionHub hub,
    ShellWindow window,
    ConnectionManager connections,
    SqlHistoryStore history,
    ConditionHistoryStore conditions,
    RecentObjectStore recentObjects,
    WorkspaceEditing editing,
    ILogger<WorkspaceLifecycle> logger,
    TimeProvider? time = null,
    FerretSharp.Core.Schema.SchemaStateStore? schemaStates = null,
    Func<bool>? schemaRunRunning = null,
    FerretSharp.Core.Quality.QualityStore? quality = null,
    FerretSharp.Core.Compare.SchemaHistoryStore? schemaHistory = null)
{
    /// <summary>DDL ran on the connection (the statement): the schema history tells it as the user's own (WP-120).</summary>
    internal Action<ConnectionProfile, string>? DdlRan { get; set; }

    /// <summary>The clock of time travel and diff points (review 3.70.0, C11: the tests computed with the real one).</summary>
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The shown connection (an idle one if none is open).</summary>
    private ActiveConnection active => window.Shown.Active;


    private ConnectionScope ScopeOf(Guid workspaceId) => hub.ScopeOfWorkspace(workspaceId);

    /// <summary>The workspace's connection was found lost: its transaction is gone, there is nothing left to ask about.</summary>
    private bool IsLost(Guid workspaceId) => ScopeOf(workspaceId).Lost is not null;

    public WorkspaceEditing Editing => editing;

    /// <summary>Asking before a rollback of this workspace (it cannot be undone).</summary>
    public WorkspaceTabs? ConfirmRollback { get; private set; }

    /// <summary>What <see cref="ConfirmRollback"/> shows: as it was asked, as <see cref="CommitShown"/>.</summary>
    public EditSummary? RollbackShown { get; private set; }

    /// <summary>How often it was asked for this rollback, as <see cref="CommitAsked"/>.</summary>
    public int RollbackAsked { get; private set; }

    /// <summary>Asking before a commit of this workspace on Prod.</summary>
    public WorkspaceTabs? ConfirmCommit { get; private set; }

    /// <summary>
    /// What <see cref="ConfirmCommit"/> shows: as it was asked, not as it is by the next render. A tab in a window of its own renders the
    /// dialog too, and compared with what that render showed nothing was ever new.
    /// </summary>
    public EditSummary? CommitShown { get; private set; }

    /// <summary>
    /// How often <see cref="ConfirmCommit"/> was asked for this commit: again when there was more than it had shown. The dialog says
    /// so and starts anew, with the focus on "Cancel".
    /// </summary>
    public int CommitAsked { get; private set; }

    /// <summary>Asking before closing this pinned workspace (WP-39, <see cref="RequestCloseWorkspaceAsync"/>).</summary>
    public Guid? ConfirmClosePinned { get; private set; }

    /// <summary>A closed workspace to delete for good, asked first – from the workspace bar or the overview (WP-39).</summary>
    public Workspace? ConfirmDeleteWorkspace { get; private set; }

    /// <summary>Asking before closing a tab that would lose something (<see cref="CloseTabQuestion"/>).</summary>
    public CloseTabQuestion? ConfirmCloseTab { get; private set; }

    /// <summary>Asking what happens to uncommitted changes before leaving: commit, discard or cancel.</summary>
    public LeaveRequest? PendingLeave { get; private set; }

    /// <summary>"Show pending changes as SQL": the statements a write would run.</summary>
    public string? PendingSql { get; private set; }

    /// <summary>The active connection is Prod: commits are confirmed, the frame is red.</summary>
    public bool IsProd => active.Profile?.IsProduction == true && active.Status is ConnectionStatus.Connected or ConnectionStatus.Connecting;

    public string WorkspaceName(Guid workspaceId) => ScopeOf(workspaceId).Workspaces.Find(workspaceId)?.Name ?? "Workspace";

    /// <summary>Unlocks the workspace (WP-10) and reloads its tabs: they showed the read-only snapshot.</summary>
    public async Task UnlockAsync(Guid workspaceId)
    {
        using var run = BeginLock(workspaceId); // before the question goes: who waits for the answer sees it given (AskUnlockAsync)
        shell.CloseUnlock();
        if (run is null || !shell.ShowFailure(await shell.RunDbAsync(logger, ScopeOf(workspaceId).Active, () => ScopeOf(workspaceId).Workspaces.UnlockAsync(workspaceId, CancellationToken.None))))
        {
            return;
        }

        shell.ReloadTableTabs(workspaceId);
        shell.Notify(TextFormat.Format(ShellText.Lifecycle_Unlocked, WorkspaceName(workspaceId)), on: shell.SourceOf(workspaceId));
    }

    /// <summary>Locking and unlocking count as work on the session: one that hangs offers the way out (review 3.83.0, A5).</summary>
    private WriteRun? BeginLock(Guid workspaceId)
    {
        var (run, refused) = editing.TryBegin(workspaceId, WorkKind.Lock);
        if (refused is not null)
        {
            shell.Notify(refused, on: shell.SourceOf(workspaceId));
        }

        return run;
    }

    /// <summary>
    /// "Disconnect session" – a statement does not react to cancelling (<c>RunProgress</c> asked first if writes would be lost):
    /// closes the workspace's session, the statement ends as cancelled. What was written in its transaction is gone, grid
    /// writes become pending again; the next database access opens a new session. During a hanging "Rollback" everything is
    /// discarded instead, as the rollback would have (review WP-101, 5).
    /// </summary>
    public async Task ResetSessionAsync(Guid workspaceId)
    {
        var discard = editing.RollingBackAll(workspaceId);
        // The session leaves the workspace at once (and the statement is let go); closing it may take a few seconds more.
        var closing = ScopeOf(workspaceId).Workspaces.ResetSessionAsync(workspaceId);
        if (shell.FindWorkspace(workspaceId) is { } workspace)
        {
            editing.SessionReset(workspace, discard);
        }

        shell.Notify(TextFormat.Format(discard ? ShellText.Lifecycle_SessionResetRolledBack : ShellText.Lifecycle_SessionReset, WorkspaceName(workspaceId)), on: shell.SourceOf(workspaceId));
        shell.NotifyChanged(); // status bar: the transaction is gone
        await closing;
    }

    /// <summary>
    /// "Disconnect session" of a time travel or diff tab (review 3.70.0, A1): they read on the connection's read session, so
    /// that one is given up – the workspace's session and its transaction stay as they are, nothing is lost.
    /// </summary>
    public void ResetReads(Guid workspaceId)
    {
        ScopeOf(workspaceId).Active.Reads.Reset();
        shell.Notify(ShellText.Lifecycle_ReadsReset, on: shell.SourceOf(workspaceId));
    }

    /// <summary>
    /// "Disconnect session" while rows of a time travel are set back and the cancel hangs (WP-101): the rows are read on the
    /// read session (as they were) and on the workspace's (as they are now) – giving up only the read session left a hang on
    /// the workspace's. The read session goes at once (it holds nothing); only if the restore still runs after
    /// <see cref="SessionWaits.CancelGrace"/> the workspace's, after the usual question, which says what its transaction would
    /// lose (review WP-101, 9: the question came at once, and confirming it cost the transaction for a hang on the read session).
    /// </summary>
    public async Task RequestResetRestore(Guid workspaceId)
    {
        var ended = DiffTabOf(workspaceId)?.RestoreEnded ?? Task.CompletedTask;
        ResetReads(workspaceId);
        try
        {
            await ended.WaitAsync(SessionWaits.CancelGrace, _time);
            return; // the read session held it
        }
        catch (TimeoutException)
        {
            // The workspace's session holds it too.
        }

        await RequestResetSession(workspaceId);
    }

    /// <summary>
    /// Closing a workspace from the bar or the workspace overview (×, middle click, menu): a pinned one asks first (WP-39, a
    /// question, no lock), then <see cref="CloseWorkspaceAsync"/> asks about its uncommitted changes. Not while a value is typed
    /// in one of its cells: the grid takes it only after the click, and it was gone without a word (WP-121).
    /// </summary>
    /// <param name="lastDisconnects">
    /// The last open workspace disconnects its connection instead of staying (WP-121, decision of the user 2026-12-22: the ×
    /// with the open connections side by side). Without the question about a pinned one: it stays saved as open and is there
    /// again when connected (decision of the user 2026-12-24).
    /// </param>
    public async Task RequestCloseWorkspaceAsync(Guid workspaceId, bool lastDisconnects = false)
    {
        var scope = ScopeOf(workspaceId);
        bool IsOpen() => scope.Workspaces.Find(workspaceId) is { IsOpen: true };
        bool IsLast() => scope.Workspaces.Open.Count <= 1;

        var last = IsLast();
        if (!IsOpen() || (last && !lastDisconnects) || await RefusedByTypingAsync([scope], last ? null : workspaceId))
        {
            return;
        }

        if (!IsOpen() || IsLast() != last)
        {
            return; // another click closed one meanwhile: this one was about something else
        }

        if (last)
        {
            await DisconnectAsync(scope); // saves, then asks the pages again
        }
        else if (scope.Workspaces.Find(workspaceId) is { IsPinned: true })
        {
            if (window.Current != scope)
            {
                window.ShowWorkspace(scope, workspaceId); // the question names the workspace only: seen, it is clear whose it is
            }

            ConfirmClosePinned = workspaceId;
            shell.NotifyChanged();
        }
        else
        {
            await CloseWorkspaceAsync(workspaceId);
        }
    }

    /// <summary>
    /// Asks before unlocking a workspace for writing (WP-10) – shown first, with its connection: the shell's dialog serves the
    /// shown connection only, and a request for another one stayed and opened later unasked (review WP-83; review 3.76.0
    /// structure, A23: every caller had to remember it).
    /// </summary>
    /// <remarks>
    /// In the window of its connection (review 3.83.0 windows, A15): asked for from the rollout dialog of another one, that
    /// window came forward and the question appeared nowhere.
    /// </remarks>
    public void RequestUnlock(Guid workspaceId)
    {
        if (hub.OwnerOf(workspaceId) is { } scope)
        {
            window.ShowWorkspace(scope, workspaceId);
            if (hub.WindowOf(scope) is var owner && owner != window && owner.Controller is { } there)
            {
                there.State.RequestUnlock(workspaceId);
                return;
            }
        }

        shell.RequestUnlock(workspaceId);
    }

    /// <summary>
    /// Asks as <see cref="RequestUnlock"/> does and waits for the answer and the unlocking itself: true once the workspace is
    /// unlocked. For the rollout dialog, which locks again what it had unlocked – and only that (review 3.83.0 table-design, A20).
    /// </summary>
    internal async Task<bool> AskUnlockAsync(Guid workspaceId)
    {
        RequestUnlock(workspaceId);
        var asked = AskingShell(workspaceId);
        await asked.UntilAsync(() => asked.PendingUnlock != workspaceId && !editing.IsBusy(workspaceId));
        return hub.OwnerOf(workspaceId)?.Workspaces.IsUnlocked(workspaceId) == true;
    }

    /// <summary>
    /// Locks a workspace the rollout dialog had unlocked: a question still open is withdrawn – answered later, nobody would lock
    /// it again –, an unlocking on its way over a slow line is waited for, and so is the answer about uncommitted changes, one
    /// workspace after the other. False if it stays unlocked (the user kept it so, locking failed).
    /// </summary>
    internal async Task<bool> LockAgainAsync(Guid workspaceId)
    {
        var asked = AskingShell(workspaceId);
        if (asked.PendingUnlock == workspaceId)
        {
            asked.CloseUnlock();
        }

        bool Unlocked() => hub.OwnerOf(workspaceId)?.Workspaces.IsUnlocked(workspaceId) == true;
        await shell.UntilAsync(() => !editing.IsBusy(workspaceId) && PendingLeave is null);
        if (Unlocked())
        {
            await LockAsync(workspaceId);
            await shell.UntilAsync(() => !editing.IsBusy(workspaceId) && PendingLeave is null);
        }

        return !Unlocked();
    }

    /// <summary>The state of the window that asks about the workspace: its connection's.</summary>
    private ShellState AskingShell(Guid workspaceId) => hub.OwnerOf(workspaceId) is { } scope ? ShellOf(scope) : shell;

    /// <summary>Asks before deleting a closed workspace for good (<see cref="ConfirmDeleteWorkspace"/>); an open one stays.</summary>
    public void RequestDeleteWorkspace(Guid workspaceId)
    {
        if (ScopeOf(workspaceId).Workspaces.Find(workspaceId) is { IsOpen: false } workspace)
        {
            ConfirmDeleteWorkspace = workspace;
            shell.NotifyChanged();
        }
    }

    /// <summary>Deletes the closed workspace the question was about (<see cref="RequestDeleteWorkspace"/>).</summary>
    public async Task DeleteWorkspaceAsync(Guid workspaceId)
    {
        var name = WorkspaceName(workspaceId);
        ConfirmDeleteWorkspace = null;
        shell.NotifyChanged();
        try
        {
            await ScopeOf(workspaceId).Workspaces.DeleteAsync(workspaceId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            shell.Notify(TextFormat.Format(ShellText.Lifecycle_WorkspaceNotDeleted, name, ex.Message), level: NoticeLevel.Error, on: shell.SourceOf(workspaceId));
        }
    }

    /// <summary>
    /// Closes a workspace – not the last open one – after asking what happens to its uncommitted changes. What the editing
    /// kept of it goes too (R4b: closing from the workspace bar left its write history behind until the connection closed).
    /// </summary>
    public async Task CloseWorkspaceAsync(Guid workspaceId)
    {
        var asked = ConfirmClosePinned == workspaceId;
        ConfirmClosePinned = null;
        var scope = ScopeOf(workspaceId);
        var workspaces = scope.Workspaces;
        Task<bool> RefusedAsync() => RefusedByTypingAsync([scope], workspaceId);
        if ((asked && await RefusedAsync()) || workspaces.Open.Count <= 1)
        {
            return;
        }

        await GuardAsync(new Leaving(TextFormat.Format(ShellText.Workspaces_CloseWhat, WorkspaceName(workspaceId)),
            () => [.. shell.AllWorkspaces.Where(w => w.WorkspaceId == workspaceId)], async () =>
        {
            // Before the session closes, seconds on a silent path: opened again meanwhile, the workspace lost the history of what
            // it had written since (review 3.83.0, A15).
            editing.Forget(workspaceId);
            await workspaces.CloseAsync(workspaceId);
        }) { EndsSessions = true, RefusedByTyping = RefusedAsync });
    }

    /// <summary>
    /// Locks the workspace again – after asking what happens to its uncommitted changes. Not about those of a lost connection:
    /// locking drops nothing there (code review R13, 4). Nor while a value is being typed in another window: its editor goes with the lock.
    /// </summary>
    public async Task LockAsync(Guid workspaceId)
    {
        if (await TypedElsewhereAsync(workspaceId))
        {
            return;
        }

        await GuardAsync(new Leaving(ShellText.Lifecycle_LockWhat, () => [.. shell.AllWorkspaces.Where(w => w.WorkspaceId == workspaceId)], async () =>
        {
            using var run = BeginLock(workspaceId);
            if (run is not null && shell.ShowFailure(await shell.RunDbAsync(logger, ScopeOf(workspaceId).Active, () => ScopeOf(workspaceId).Workspaces.LockAsync(workspaceId, CancellationToken.None))))
            {
                shell.Notify(TextFormat.Format(ShellText.Lifecycle_Locked, WorkspaceName(workspaceId)), on: shell.SourceOf(workspaceId));
            }
        }) { OnlyUncommitted = true });
    }

    /// <summary>Commits right away, on Prod only after a confirmation.</summary>
    public async Task RequestCommitAsync(WorkspaceTabs workspace)
    {
        if (await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            return;
        }

        if (ScopeOf(workspace.WorkspaceId).Profile?.IsProduction != true)
        {
            await editing.CommitAsync(workspace);
            return;
        }

        // Values typed in a form belong to what the confirmation shows; an invalid one is named instead of asking.
        if (!editing.StoppedByForm(workspace))
        {
            AskToCommit(workspace, asked: 1);
        }
    }

    private void AskToCommit(WorkspaceTabs workspace, int asked)
    {
        (ConfirmCommit, CommitAsked, CommitShown) = (workspace, asked, editing.SnapshotOf(workspace));
        shell.NotifyChanged(); // also reached from the shortcut, outside a Blazor event
    }

    /// <param name="shown">
    /// What the confirmation showed (<see cref="WorkspaceEditing.SnapshotOf"/>); nothing else is committed unseen (R4a). With more
    /// than that – a tab in a window of its own goes on while the question is open – it is asked again, as before leaving.
    /// </param>
    public async Task CommitAsync(WorkspaceTabs workspace, EditSummary shown)
    {
        ConfirmCommit = null;
        if (await TypedElsewhereAsync(workspace.WorkspaceId) || editing.StoppedByForm(workspace)) // typed in a form since: counts as a pending change
        {
            return;
        }

        var now = editing.SnapshotOf(workspace);
        if (!now.IsCoveredBy(shown))
        {
            AskToCommit(workspace, CommitAsked + 1);
            return;
        }

        await editing.CommitAsync(workspace, now.Actions, shownRows: now.PendingRows);
    }

    public void RequestRollback(WorkspaceTabs workspace) => AskToRollBack(workspace, asked: 1);

    private void AskToRollBack(WorkspaceTabs workspace, int asked)
    {
        (ConfirmRollback, RollbackAsked, RollbackShown) = (workspace, asked, editing.SnapshotOf(workspace));
        shell.NotifyChanged();
    }

    /// <param name="shown">
    /// What the question showed: with more than that – a tab in a window of its own goes on, a statement ended – it is asked again, as
    /// before a commit (deep review 3.84.0 write path, A12).
    /// </param>
    public async Task RollbackAsync(WorkspaceTabs workspace, EditSummary shown)
    {
        ConfirmRollback = null;
        if (await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            return;
        }

        if (!editing.SnapshotOf(workspace).IsCoveredBy(shown))
        {
            AskToRollBack(workspace, RollbackAsked + 1);
            return;
        }

        await editing.RollbackAsync(workspace);
    }

    /// <summary>"Cancel" in any of the confirmations.</summary>
    public void CancelConfirmation()
    {
        (ConfirmCommit, ConfirmRollback, ConfirmCloseTab, ConfirmCloseTabs, ConfirmRedo, ConfirmReset, ConfirmClosePinned) = (null, null, null, null, null, null, null);
        (ConfirmDeleteWorkspace, ConfirmDrop) = (null, null);
        shell.NotifyChanged();
    }

    /// <summary>Asking before work of a lost connection is dropped (review 3.83.0, A2).</summary>
    public DropWorkQuestion? ConfirmDrop { get; private set; }

    /// <summary>
    /// The offer to reconnect a changed connection, once no question is open: an import may change several, and the next offer
    /// lay over the question about the work of the one before, whose answer it replaced (code review R13, 9).
    /// </summary>
    public ConnectionProfile? ReconnectOffer => PendingLeave is null && ConfirmDrop is null && ConfirmStopExports is null ? shell.ReconnectOffer : null;

    public Task DropAndContinueAsync() => AnswerDrop(question => question.Continue);

    /// <summary>"Try again" of the same question (<see cref="DropWorkQuestion.Retry"/>).</summary>
    public Task RetryDropAsync() => AnswerDrop(question => question.Retry);

    private Task AnswerDrop(Func<DropWorkQuestion, Func<Task>?> answer)
    {
        var question = ConfirmDrop;
        ConfirmDrop = null;
        shell.NotifyChanged();
        return (question is null ? null : answer(question))?.Invoke() ?? Task.CompletedTask;
    }

    /// <summary>How long leaving waits for the workspace files; behind a silent VPN a share answers after its timeout.</summary>
    internal static readonly TimeSpan SaveWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Before connections close: their workspaces are saved now, so that what cannot be written is asked about while it is still
    /// there (review 3.84.0 saved-state, GS2).
    /// </summary>
    private async Task SaveBeforeClosingAsync(IReadOnlyList<ConnectionScope> scopes)
    {
        scopes = [.. scopes]; // the open ones may change meanwhile
        SaveTabs();
        _leaving.AddRange(scopes);
        try
        {
            await Task.WhenAll(scopes.Select(s => s.Workspaces.SaveWithinAsync(SaveWait)));
        }
        finally
        {
            foreach (var scope in scopes)
            {
                _leaving.Remove(scope); // one each: another way out may wait, too
            }
        }
    }

    /// <summary>
    /// Connections whose files are waited for before the question about leaving: moved to another window, or this one closed, the
    /// question came up where nobody saw it (cross-check of 2026-12-26, 3).
    /// </summary>
    private readonly List<ConnectionScope> _leaving = [];

    /// <summary>The workspaces of the connections whose file could not be written.</summary>
    private IEnumerable<UnsavedWorkspace> UnsavedIn(IEnumerable<ConnectionScope> scopes) =>
        scopes.SelectMany(s => s.Workspaces.Unsaved.Select(w => new UnsavedWorkspace(
            ConnectionLabel.WorkspaceName(s.Profile, w.Name, shell.CurrentSettings()), w, s.Workspaces.SaveError)));

    /// <summary>
    /// Asking before giving up the session of a workspace whose write, commit or rollback does not return (review 3.40.0,
    /// A2: status bar, leave dialog) – SQL editor and LINQ console ask in their <c>RunProgress</c>.
    /// </summary>
    public Guid? ConfirmReset { get; private set; }

    /// <summary>
    /// "Disconnect session …" of a workspace whose work does not return: asks first (<see cref="ConfirmReset"/>, what is lost
    /// in <see cref="ResetLoss"/>) – unless only a rollback hangs, which discards the same (WP-101).
    /// </summary>
    public Task RequestResetSession(Guid workspaceId)
    {
        if (editing.OnlyRollingBack(workspaceId))
        {
            return ResetSessionAsync(workspaceId);
        }

        ConfirmReset = workspaceId;
        shell.NotifyChanged();
        return Task.CompletedTask;
    }

    /// <summary>What giving up the workspace's session loses, for the question (WP-101: the same words as in the SQL editor's run).</summary>
    public string ResetLoss(Guid workspaceId) => SessionLoss.Describe(SessionLoss.Of(ScopeOf(workspaceId).Workspaces, workspaceId));

    /// <summary>A commit is on its way: after giving up the session nobody knows whether it arrived (WP-101).</summary>
    public bool ResetMeetsCommit(Guid workspaceId) => editing.IsCommitting(workspaceId);

    /// <summary>"Disconnect session" confirmed: <see cref="ResetSessionAsync"/>.</summary>
    public Task ConfirmResetAsync(Guid workspaceId)
    {
        ConfirmReset = null;
        return ResetSessionAsync(workspaceId);
    }

    /// <summary>Asking before a statement taken back runs again (WP-30): it runs on the data as it is now.</summary>
    public (WorkspaceTabs Workspace, WriteAction Action)? ConfirmRedo { get; private set; }

    /// <summary>A statement run again changed another number of rows than the first time: keep it or undo it.</summary>
    public (WorkspaceTabs Workspace, WriteAction First, WriteAction Again)? RedoRowsDiffer { get; private set; }

    /// <summary>
    /// Redo of the next write taken back (WP-30): a grid write is written again at once (the usual lock and conflict
    /// check protect it); a statement only after the user confirmed. What blocks a redo (a PL/SQL block, WP-94) is said at
    /// once instead of asking (WP-100: the buttons check it only when they are drawn).
    /// </summary>
    public async Task RequestRedo(WorkspaceTabs workspace, WriteAction action)
    {
        if (await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            return;
        }

        if (action.Kind == WriteActionKind.Grid)
        {
            await editing.RedoGridAsync(workspace, action.Id);
            return;
        }

        if (editing.RedoBlocker(workspace) is { } blocker)
        {
            shell.Notify(blocker, on: shell.SourceOf(workspace.WorkspaceId));
            return;
        }

        ConfirmRedo = (workspace, action);
        shell.NotifyChanged();
    }

    /// <summary>The user confirmed: the statement runs again; another row count than the first time is asked about.</summary>
    public async Task RedoConfirmedAsync()
    {
        if (ConfirmRedo is not ({ } workspace, { } action))
        {
            return;
        }

        ConfirmRedo = null;
        shell.NotifyChanged();
        if (await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            return;
        }

        var (token, shown) = shell.BackgroundReads.StartWrite(TextFormat.Format(ShellText.Status_Redoing, action.Display));
        WriteAction? redone;
        using (shown)
        {
            redone = await editing.RedoStatementAsync(workspace, action.Id, token);
        }

        if (redone is not { } again)
        {
            return;
        }

        if (again.Rows != action.Rows)
        {
            RedoRowsDiffer = (workspace, action, again);
            shell.NotifyChanged();
        }
        else
        {
            shell.Notify(TextFormat.Format(GridText.Editing_Redone, again.Display), on: shell.SourceOf(workspace.WorkspaceId));
        }
    }

    /// <summary>The answer about the other row count: keep the statement's result or undo it again (it stays redoable).</summary>
    public async Task ResolveRedoRowsAsync(bool keep)
    {
        if (RedoRowsDiffer is not ({ } workspace, _, { } again)
            || (!keep && await TypedElsewhereAsync(workspace.WorkspaceId)) // the question stays
            || RedoRowsDiffer?.Again != again) // answered meanwhile
        {
            return;
        }

        RedoRowsDiffer = null;
        shell.NotifyChanged();
        if (!keep)
        {
            await editing.UndoToAsync(workspace, again.Id, again.Id);
        }
    }

    public void ShowPendingSql(WorkspaceTabs workspace)
    {
        PendingSql = editing.DescribePending(workspace);
        shell.NotifyChanged();
    }

    public void ClosePendingSql()
    {
        PendingSql = null;
        shell.NotifyChanged();
    }

    /// <summary>Runs <paramref name="then"/> – after asking, if the workspaces have uncommitted changes.</summary>
    public Task GuardAsync(string what, IReadOnlyList<Guid> workspaceIds, Func<Task> then) =>
        GuardAsync(new Leaving(what, () => [.. shell.AllWorkspaces.Where(w => workspaceIds.Contains(w.WorkspaceId))], then));

    /// <summary>
    /// Asks before <paramref name="then"/> if workspaces have uncommitted work; runs it right away otherwise. What cannot be
    /// written any more – of a lost connection (review 3.83.0, A2; each connection on its own, WP-24), drafts and typed values
    /// – is only named first (<see cref="LostWork"/>).
    /// </summary>
    public Task GuardAsync(string what, IReadOnlyList<WorkspaceTabs> scope, Func<Task> then) => GuardAsync(new Leaving(what, () => scope, then));

    /// <summary>
    /// The tab bar itself keeps failing: its tabs close, after asking what would be lost with them. Tabs in windows of their own stay
    /// (<see cref="ShellState.CloseAllTabs"/>), so neither a draft nor a pending change there is named or dropped: only what goes with the
    /// closing tabs is, as when closing them one by one. <paramref name="workspace"/> is the one asked about: another may be active by
    /// the answer (review 3.83.0 windows, A25). While a write or statement runs on the workspace, nothing closes (<see cref="KeptForWrite"/>).
    /// </summary>
    public Task CloseBarAfterErrorAsync(WorkspaceTabs workspace, Action then)
    {
        return Refused() ? Task.CompletedTask : GuardAsync(new Leaving(ShellText.Shell_CloseTabs, () => [workspace], () =>
        {
            if (!Refused())
            {
                shell.CloseAllTabs(workspace, remember: false);
                then();
            }

            return Task.CompletedTask;
        }) { Closes = tab => tab.InBar });

        bool Refused()
        {
            if (!editing.WorksOn(workspace.WorkspaceId))
            {
                return false;
            }

            shell.Notify(editing.IsStatementRunning(workspace.WorkspaceId) ? GridText.Editing_StatementRunning : DataText.WorkspaceWriting, on: shell.SourceOf(workspace.WorkspaceId));
            return true;
        }
    }

    /// <summary>One way out of some workspaces, from the first question to <paramref name="Then"/>.</summary>
    /// <param name="Scope">
    /// The workspaces it leaves, asked for anew after each answer: a question locks only its own window, and what comes up in
    /// another meanwhile was neither committed nor named (review 3.83.0 windows, A2). None once the connection is no longer the one meant.
    /// </param>
    private sealed record Leaving(string What, Func<IReadOnlyList<WorkspaceTabs>> Scope, Func<Task> Then)
    {
        public string DropLabel { get; init; } = CommonText.Discard;

        /// <summary>The tabs that close, if not all of the workspaces: only their drafts and pending changes are lost, what is written stays.</summary>
        public Func<WorkspaceTab, bool>? Closes { get; init; }

        /// <summary>Only what a lost connection drops: connecting it again leaves everything else as it is.</summary>
        public bool OnlyLost { get; init; }

        /// <summary>Only what can be committed: locking drops nothing else (code review R13, 4).</summary>
        public bool OnlyUncommitted { get; init; }

        /// <summary>The sessions of the workspaces close: exports reading in them end. Closing all tabs leaves them running.</summary>
        public bool EndsSessions { get; init; }

        /// <summary>What the user agreed to drop so far; more than that is asked about again.</summary>
        public List<LostWorkItem> Agreed { get; } = [];

        /// <summary>
        /// The connections it closes for good: what of their workspaces could not be saved is only in memory and gone with them.
        /// Connecting again in place keeps it (<see cref="WorkspaceManager.Unsaved"/>).
        /// </summary>
        public Func<IReadOnlyList<ConnectionScope>> Closing { get; init; } = () => [];

        /// <summary>
        /// Whether a value is being typed in what closes, saying so. Asked again after a question: it locks only its own window, and
        /// what was typed meanwhile in a tab's own window went without a word (R26, 5). Null: the caller asks itself, or nothing closes.
        /// </summary>
        public Func<Task<bool>>? RefusedByTyping { get; init; }

        /// <summary>The unsaved states the user agreed to drop.</summary>
        public List<Workspace> AgreedUnsaved { get; } = [];

        /// <summary>Quitting, asked for in whichever window or by the app: the question must not wait behind another window (review 3.83.0 windows, A17).</summary>
        public bool ToFront { get; init; }

        /// <summary>A question was asked since quitting last looked at everything else that holds it up (code review R14, 2).</summary>
        public bool Asked { get; set; }

        /// <summary>The exports the user agreed to stop; one that hangs is not asked about again.</summary>
        public List<BackgroundRead> StoppedExports { get; } = [];
    }

    /// <param name="again">There is more than the last question showed: the next one says so.</param>
    private Task GuardAsync(Leaving leaving, bool again = false)
    {
        var scope = leaving.Scope();
        void Asked()
        {
            leaving.Asked = true;
            shell.NotifyChanged();
            if (leaving.ToFront)
            {
                hub.RequestFocus(window);
            }
        }

        if (!leaving.OnlyLost && !leaving.OnlyUncommitted)
        {
            foreach (var workspace in scope.Where(w => !IsLost(w.WorkspaceId)))
            {
                shell.PrepareWrite(workspace.WorkspaceId); // valid values typed in a form become pending changes; an invalid one is named
            }
        }

        // Exports reading in their sessions would be cut off: quitting asks about all of them itself (ExitAsync), the other ways
        // out ended them without a word (review 3.83.0, A8). Those of a lost connection are over anyway.
        if (leaving.EndsSessions && shell.BackgroundReads.Running.Except(leaving.StoppedExports)
                .Where(e => scope.Any(w => w.WorkspaceId == e.WorkspaceId && !IsLost(w.WorkspaceId))).ToList() is { Count: > 0 } exports)
        {
            ConfirmStopExports = new StopExportsQuestion(leaving.What, exports, async () =>
            {
                leaving.StoppedExports.AddRange(exports);
                await BackgroundReads.CancelAsync(exports, ExportsCancelWait);
                await GuardAsync(leaving);
            });
            Asked();
            return Task.CompletedTask;
        }

        if (!leaving.OnlyUncommitted)
        {
            var items = LostWork.Of(shell, editing, leaving.OnlyLost ? scope.Where(w => IsLost(w.WorkspaceId)) : scope, w => IsLost(w.WorkspaceId), leaving.Closes)
                .Where(item => !leaving.Agreed.Any(agreed => agreed.Covers(item))).ToList();
            var unsaved = UnsavedIn(leaving.Closing()).Where(u => !leaving.AgreedUnsaved.Exists(agreed => ReferenceEquals(agreed, u.State))).ToList();
            if (items.Count > 0 || unsaved.Count > 0)
            {
                ConfirmDrop = new DropWorkQuestion(leaving.What, leaving.DropLabel, items, () =>
                {
                    leaving.Agreed.AddRange(items);
                    leaving.AgreedUnsaved.AddRange(unsaved.Select(u => u.State));
                    return GuardAsync(leaving);
                })
                {
                    Unsaved = unsaved,
                    Retry = unsaved.Count == 0 ? null : async () =>
                    {
                        await SaveBeforeClosingAsync(leaving.Closing());
                        await GuardAsync(leaving);
                    },
                };
                Asked();
                return Task.CompletedTask;
            }
        }

        var open = leaving.OnlyLost || leaving.Closes is not null ? [] : scope.Where(w => !IsLost(w.WorkspaceId)
            && (leaving.OnlyUncommitted ? editing.SummaryOf(w).HasWork : LostWork.IsUnfinished(editing, w))).ToList();
        if (open.Count == 0)
        {
            return leaving is { Asked: true, RefusedByTyping: { } typing } ? UnlessTypingAsync(typing) : leaving.Then();
        }

        PendingLeave = new LeaveRequest(leaving.What, [.. open.Select(w => w.WorkspaceId)], () => GuardAsync(leaving))
        {
            Workspaces = open,
            StillMeant = leaving.Scope,
            Shown = open.ToDictionary(w => w.WorkspaceId, editing.SnapshotOf),
            KeepsForms = leaving.OnlyUncommitted,
            AskAgain = () => GuardAsync(leaving, again: true),
            Again = again,
            FormsDropped = [.. leaving.Agreed.Where(a => a.Drafts > 0).Select(a => a.Workspace.WorkspaceId)],
        };
        Asked();
        return Task.CompletedTask;

        async Task UnlessTypingAsync(Func<Task<bool>> typing)
        {
            leaving.Asked = false;
            if (!await typing())
            {
                await GuardAsync(leaving); // what came up while the pages were asked is asked about
            }
        }
    }

    /// <summary>
    /// Leave dialog: commit or discard every listed workspace, then continue (only if all succeeded). "Cancel" meanwhile – a
    /// commit can hang for minutes over a VPN – ends it after the step that runs: nothing else is committed or discarded, and
    /// nothing goes on (review 3.83.0 windows, A1: the app quit minutes after the cancel).
    /// </summary>
    /// <param name="shown">
    /// What the dialog showed as the button was pressed; as the question was asked, if not given. With more than that in a
    /// workspace, it is neither committed nor discarded but asked about again (code review R14, 1).
    /// </param>
    public async Task LeaveAsync(bool commit, IReadOnlyDictionary<Guid, EditSummary>? shown = null)
    {
        if (PendingLeave is not { } leave)
        {
            return;
        }

        foreach (var workspace in leave.Workspaces)
        {
            // Closed meanwhile, or its connection opened anew: that workspace is another one's work (review 3.83.0 windows, A20).
            // Nothing left to decide: the statement or DDL it waited for has ended.
            if (!leave.StillMeant().Contains(workspace) || !LostWork.IsUnfinished(editing, workspace))
            {
                continue;
            }

            var id = workspace.WorkspaceId;
            if (await TypedElsewhereAsync(id)) // begun while the question was open; it covers only its own window
            {
                if (ReferenceEquals(PendingLeave, leave))
                {
                    CancelLeave();
                }

                return;
            }

            if (!ReferenceEquals(PendingLeave, leave))
            {
                return; // cancelled while the other window was asked
            }

            var seen = (shown ?? leave.Shown).GetValueOrDefault(id);
            if (commit || !leave.KeepsForms)
            {
                shell.PrepareWrite(id); // typed in a form since: counts as a pending change
            }

            if (!editing.SnapshotOf(workspace).IsCoveredBy(seen))
            {
                CancelLeave();
                await leave.AskAgain();
                return;
            }

            var listed = ScopeOf(id).Profile?.IsProduction == true ? seen?.Actions ?? [] : null;
            var done = commit ? await editing.CommitAsync(workspace, listed, leave.FormsDropped.Contains(id), seen?.PendingRows) : await editing.RollbackAsync(workspace);
            if (!ReferenceEquals(PendingLeave, leave))
            {
                return; // cancelled, or another question took its place
            }

            // A rollback that hung and was cut off ("Disconnect session") has discarded what it should: it goes on (A22).
            if (!done && (commit || editing.SummaryOf(workspace).HasWork))
            {
                CancelLeave(); // a write problem dialog (or error) explains why; nothing is left behind half done
                if (editing.HasHalt(id) && ScopeOf(id) is var scope && hub.WindowOf(scope) != window)
                {
                    hub.RequestFocus(hub.WindowOf(scope)); // that dialog is in the window of the connection (A17)
                }

                return;
            }
        }

        CancelLeave();
        await leave.Continue();
    }

    /// <summary>
    /// "Continue" of the leave dialog: the statement or DDL it waited for has ended and left nothing to decide. Commits and
    /// discards nothing – what came up in another window since is asked about (code review R14, 1: it was committed).
    /// </summary>
    public Task ContinueLeaveAsync()
    {
        if (PendingLeave is not { } leave)
        {
            return Task.CompletedTask;
        }

        CancelLeave();
        return leave.AskAgain();
    }

    /// <summary>
    /// Commits every workspace with uncommitted work, without the leave dialog – the host asked natively, the page has crashed
    /// (review 3.70.0, A2). Stops at the first that fails; true if nothing is left – not with the work of a lost connection or
    /// a draft, which nobody can commit. Commits what there is when it starts – the host has just named that
    /// (<see cref="NativeExit"/>); what another window adds while a commit takes its time stays open (code review R14, 3).
    /// </summary>
    public async Task<bool> CommitAllAsync()
    {
        var named = shell.AllWorkspaces.Where(w => !IsLost(w.WorkspaceId) && editing.SummaryOf(w).HasWork)
            .Select(w => (Workspace: w, Shown: editing.SnapshotOf(w))).ToList();
        foreach (var (workspace, shown) in named)
        {
            if (!editing.SnapshotOf(workspace).IsCoveredBy(shown)
                || !await editing.CommitAsync(workspace, ScopeOf(workspace.WorkspaceId).Profile?.IsProduction == true ? shown.Actions : null, shownRows: shown.PendingRows))
            {
                return false;
            }
        }

        await SaveBeforeClosingAsync(hub.Open);
        return CanExit;
    }

    /// <summary>
    /// Remembers the open work; the answer says later whether there is other or more than that (<see cref="ExitGuard.WatchWork"/>).
    /// </summary>
    public Func<bool> WatchOpenWork()
    {
        var then = shell.AllWorkspaces.ToDictionary(w => w.WorkspaceId, editing.SnapshotOf);
        return () => shell.AllWorkspaces.Any(w => !editing.SnapshotOf(w).IsCoveredBy(then.GetValueOrDefault(w.WorkspaceId)));
    }

    /// <summary>What quitting would lose or stop, one line each, with connection and production (<see cref="ExitGuard.OpenWork"/>).</summary>
    public IReadOnlyList<string> DescribeOpenWork()
    {
        var lost = LostWork.Of(shell, editing, shell.AllWorkspaces, w => IsLost(w.WorkspaceId));
        return
        [
            .. shell.AllWorkspaces.Where(w => !IsLost(w.WorkspaceId) && LostWork.IsUnfinished(editing, w))
                .Select(w => $"{FullName(w)}: {LeaveText.Of(editing.SummaryOf(w), editing.WorksOn(w.WorkspaceId))}"),
            .. lost.Select(i => $"{FullName(i.Workspace)}: {LeaveText.Of(i)}{(i.IsLost ? $" ({ConnectionViewText.Connection_Lost})" : "")}"),
            .. UnsavedIn(hub.Open).Select(u => $"{u.Name}: {ShellText.Status_WorkspaceNotSaved}"),
            .. shell.BackgroundReads.Running.Select(r => TextFormat.Format(ShellText.Exit_Export, r.Label)),
            .. SchemaRunRunning ? new[] { ShellText.Exit_SchemaRun } : [],
        ];
    }

    /// <summary>The workspace with its connection, which says that it is production: where neither is in sight.</summary>
    private string FullName(WorkspaceTabs workspace)
    {
        var profile = hub.ScopeOf(workspace).Profile;
        return ConnectionLabel.WorkspaceName(profile, WorkspaceName(workspace.WorkspaceId), shell.CurrentSettings())
            + (profile?.IsProduction == true ? $" [{ConnectionViewText.Environments_ProductionShort}]" : "");
    }

    public void CancelLeave()
    {
        PendingLeave = null;
        shell.NotifyChanged();
    }

    /// <summary>
    /// A tab that would lose something asks first: pending changes, a value typed but not confirmed (in a grid cell being
    /// edited – <paramref name="cellEditing"/>, from the shortcut – or in the form) or keys a SQL or LINQ editor has not
    /// reported yet (its text comes back with "Reopen closed tab", WP-90). Flushed changes stay in the workspace's transaction.
    /// </summary>
    public void CloseTab(WorkspaceTab tab, bool cellEditing = false)
    {
        if (KeptForWrite([tab]).Count == 0)
        {
            return;
        }

        if (CloseTabQuestion.For(tab, cellEditing || shell.HasTypedValues(tab)) is { } question)
        {
            ConfirmCloseTab = question;
            shell.NotifyChanged();
        }
        else
        {
            shell.CloseTab(tab);
        }
    }

    public void CloseTabConfirmed(WorkspaceTab tab)
    {
        ConfirmCloseTab = null;
        if (KeptForWrite([tab]).Count == 0)
        {
            shell.NotifyChanged(); // the question ends anyway
            return;
        }

        shell.CloseTab(tab);
    }

    /// <summary>
    /// The tabs that may close now: not a table tab with pending changes while a write of its workspace runs (R11 A3) – the
    /// write took them already, and marks them written on the tracker of the closed tab; the commit would take what the user
    /// just discarded. Asked before the question and again after the answer (a write may have started meanwhile).
    /// </summary>
    private List<WorkspaceTab> KeptForWrite(IReadOnlyList<WorkspaceTab> tabs)
    {
        var free = tabs.Where(tab => tab is not TableTab { Changes.PendingCount: > 0 } || !editing.GateOf(tab.WorkspaceId).IsHeld).ToList();
        if (free.Count < tabs.Count)
        {
            shell.Notify(DataText.WorkspaceWriting, on: shell.SourceOf(tabs[0].WorkspaceId));
        }

        return free;
    }

    /// <summary>Asking before closing several tabs of which some would lose something (<see cref="CloseTabsQuestion"/>).</summary>
    public CloseTabsQuestion? ConfirmCloseTabs { get; private set; }

    /// <summary>
    /// Closes the tabs <paramref name="scope"/> takes, seen from <paramref name="target"/> (right-click menu of a tab, the
    /// shortcuts). One tab asks like <see cref="CloseTab"/>; several ask once for all that would lose something, and the
    /// user can keep those open and close the rest. <paramref name="cellEditing"/> is about the active tab.
    /// </summary>
    public void CloseTabs(WorkspaceTab target, TabCloseScope scope, bool cellEditing = false)
    {
        if (shell.FindWorkspace(target.WorkspaceId) is not { } workspace)
        {
            return;
        }

        var tabs = KeptForWrite(CloseTabsQuestion.Select(workspace.Tabs, target, scope));
        if (tabs.Count <= 1)
        {
            if (tabs is [var only])
            {
                CloseTab(only, cellEditing && only == workspace.ActiveTab);
            }

            return;
        }

        var losing = tabs
            .Select(tab => CloseTabQuestion.For(tab, (cellEditing && tab == workspace.ActiveTab) || shell.HasTypedValues(tab)))
            .OfType<CloseTabQuestion>()
            .ToList();
        if (losing.Count == 0)
        {
            shell.CloseTabs(target, tabs);
            return;
        }

        ConfirmCloseTabs = new CloseTabsQuestion(target, tabs, losing);
        shell.NotifyChanged();
    }

    /// <summary>The answer to <see cref="ConfirmCloseTabs"/>: discard and close all, or keep the tabs that would lose something.</summary>
    public void CloseTabsConfirmed(bool keepLosing)
    {
        if (ConfirmCloseTabs is not { } question)
        {
            return;
        }

        ConfirmCloseTabs = null;
        shell.CloseTabs(question.Target, KeptForWrite(keepLosing ? question.Others : question.Tabs));
        shell.NotifyChanged(); // closing nothing still ends the question
    }

    /// <summary>Hands the tabs of every open workspace (all connections) to its manager, which saves what changed (debounced).</summary>
    public void SaveTabs()
    {
        foreach (var workspace in shell.AllWorkspaces)
        {
            // The draft of a new table is not saved (WP-23): the saved list and its active index leave it out.
            var saved = workspace.Tabs.Where(t => t.IsSaved).ToList();
            hub.ScopeOf(workspace).Workspaces.UpdateTabs(workspace.WorkspaceId, saved.Select(t => t.Save(saved)).ToList(), workspace.ActiveTab is { } active ? saved.IndexOf(active) : -1);
        }
    }
}
