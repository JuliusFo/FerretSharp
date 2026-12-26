using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

// Several windows (WP-112, decisions of the user 2026-12-07/10): a connection belongs to exactly one window and moves with
// its workspaces, tabs and transactions – nothing connects anew. Its tabs are built anew in the other window (loaded rows
// and scroll position come again, as after a restart); values typed into a form become pending changes first.
public sealed partial class WorkspaceLifecycle
{
    /// <summary>"Open in new window": an open connection moves there, one not open connects there.</summary>
    public void OpenInNewWindow(ConnectionProfile profile)
    {
        if (hub.Find(profile.Id) is { } scope)
        {
            MoveToWindow(scope, null);
            return;
        }

        var opened = hub.OpenWindow();
        if (hub.IsOpen(opened))
        {
            opened.ConnectWhenShown(profile);
        }
        else
        {
            shell.Notify(ShellText.Window_NotOpened, level: NoticeLevel.Error, on: NoticeSource.App);
        }
    }

    /// <summary>
    /// Moves the connection to <paramref name="target"/>, or to a new window; says why not if work runs on it (a write, an
    /// export, a question waiting for an answer) or a value typed into a form is not valid.
    /// </summary>
    /// <param name="cellEditing">A value is being typed in a grid cell (from the shortcut): the views are built anew, it would be gone (review 3.83.0 windows, A7).</param>
    public void MoveToWindow(ConnectionScope scope, ShellWindow? target, bool cellEditing = false)
    {
        if ((cellEditing ? (ShellText.Satellite_RefusedTyping, false) : Refusal(scope, ShellText.Window_MoveRefusedBusy)) is { } refused)
        {
            shell.Notify(refused.Text, on: new(scope.Id), masked: refused.Typed ? ShellText.Notices_ValueRefused : null);
            return;
        }

        var to = target ?? hub.OpenWindow();
        var from = hub.WindowOf(scope);
        if (!hub.Move(scope, to))
        {
            if (!hub.IsOpen(to))
            {
                // Its native window did not open, or a menu left open offered one closed since: the connection stays where it is.
                shell.Notify(ShellText.Window_NotOpened, level: NoticeLevel.Error, on: new(scope.Id));
            }

            return;
        }

        from.Controller?.Reconnect.Stop(scope); // see StopReconnecting

        to.Controller?.State.ShowExplorer(); // shown there, also when that window was on another page (a new one starts there)
        hub.RequestFocus(to);
    }

    /// <summary>
    /// This window is about to close and give its connections back to the main window – a move (review WP-112): true if it
    /// stays open, because work runs on one of them, a value typed into a form is not valid, or one is being typed in a cell;
    /// the reason is shown here. The page is asked for the cell (<see cref="ShellWindow.Typing"/>): Alt+F4 leaves the focus in
    /// it, and the value was gone without a word (review 2026-12-21, M3). So are the windows of its connections' tabs (WP-115):
    /// their views are built anew in the main window's shell, too.
    /// </summary>
    public async Task<bool> CloseRefusedAsync()
    {
        if (await RefusedByTypingAsync([window], shell.Work.Satellites.Open.Where(s => s.ScopeIn(hub) is { } scope && window.Open.Contains(scope))))
        {
            return true;
        }

        if (_leaving.FirstOrDefault() is { } leaving) // maybe one of another window: the question about it comes up here
        {
            shell.Notify(TextFormat.Format(ShellText.Window_RefusedLeaving, leaving.Profile?.Name), on: new(leaving.Id));
            return true;
        }

        if (window.Open.Select(s => (Scope: s, Refusal: Refusal(s, ShellText.Window_CloseRefusedBusy))).FirstOrDefault(r => r.Refusal is not null)
            is not { Refusal: { } refused } held)
        {
            foreach (var scope in window.Open)
            {
                StopReconnecting(scope);
            }

            return false;
        }

        shell.Notify(refused.Text, on: new(held.Scope.Id), masked: refused.Typed ? ShellText.Notices_ValueRefused : null);
        return true;
    }

    /// <summary>
    /// A value is being typed in the page of one of <paramref name="windows"/> or <paramref name="satellites"/>: whoever closes them –
    /// a window, or the app with all of them (review 3.83.0 windows, A7) – waits until it is finished. Says where, and brings another window forward.
    /// </summary>
    private async Task<bool> RefusedByTypingAsync(IEnumerable<ShellWindow> windows, IEnumerable<TabSatellite> satellites)
    {
        var pages = windows.Select(w => (Window: (ShellWindow?)w, Satellite: (TabSatellite?)null, w.Typing))
            .Concat(satellites.Where(s => !s.IsWaiting).Select(s => (Window: (ShellWindow?)null, Satellite: (TabSatellite?)s, s.Typing))).ToList();
        var typing = await Task.WhenAll(pages.Select(p => TypingInAsync(p.Typing)));
        switch (pages.Where((_, i) => typing[i]).FirstOrDefault())
        {
            case { Satellite: { } satellite }:
                shell.Notify(TextFormat.Format(ShellText.Window_CloseRefusedTyping, satellite.Tab.Caption));
                satellite.RequestFocus();
                return true;
            case { Window: { } other } when other != window:
                shell.Notify(TextFormat.Format(ShellText.Window_RefusedTypingIn, WindowTitle.Label(other)));
                other.Controller?.State.Notify(ShellText.Satellite_RefusedTyping);
                hub.RequestFocus(other);
                return true;
            case { Window: not null }:
                shell.Notify(ShellText.Satellite_RefusedTyping);
                hub.RequestFocus(window); // a restart into an update may be asked for in another one
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// As above, for the views of some connections, or of one workspace of theirs: a value typed in another one stays where it is.
    /// </summary>
    private Task<bool> RefusedByTypingAsync(IReadOnlyList<ConnectionScope> scopes, Guid? workspaceId)
    {
        var seen = scopes.Where(s => hub.WindowOf(s).Current == s && (workspaceId is null || s.Workspaces.Active?.Id == workspaceId));
        return RefusedByTypingAsync(
            seen.Select(hub.WindowOf),
            shell.Work.Satellites.Open.Where(s => s.ScopeIn(hub) is { } scope && scopes.Contains(scope) && (workspaceId is null || s.Tab.WorkspaceId == workspaceId)));
    }

    /// <summary>
    /// Whether a value is being typed in another window of the workspace: what writes, commits or takes back ends with every grid of it
    /// read anew, and the value was gone without a word (found in the app, fix-night-review-followup). The window that asks ends its
    /// own editor first. Kept open over the reload, the value would lie on a row nobody has seen. Says where, and brings that window forward.
    /// </summary>
    /// <param name="from">The tab's own window that asks; null for this lifecycle's window.</param>
    public Task<bool> TypedElsewhereAsync(Guid workspaceId, TabSatellite? from = null)
    {
        var satellites = shell.Work.Satellites.Open.Where(s => s != from && s.Tab is TableTab && s.Tab.WorkspaceId == workspaceId).ToList();
        var scope = ScopeOf(workspaceId);
        var home = hub.WindowOf(scope);
        // The window of the connection is another one than the asking one, too, for a rollout, a comparison or a copy into a connection shown elsewhere.
        ShellWindow[] windows = (from is not null || home != window) && home.Current == scope && scope.Workspaces.Active?.Id == workspaceId ? [home] : [];
        return windows.Length + satellites.Count == 0 ? Task.FromResult(false) : RefusedByTypingAsync(windows, satellites);
    }

    /// <summary>As above, for what a tab starts: a script of the SQL editor, a statement of the LINQ console.</summary>
    public Task<bool> TypedElsewhereAsync(WorkspaceTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return TypedElsewhereAsync(tab.WorkspaceId, tab.Satellite);
    }

    /// <summary>Whether a value is being typed in the tab's own window: what reads only this tab anew asks no other one.</summary>
    public Task<bool> TypedInOwnWindowAsync(WorkspaceTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return tab.Satellite is { } satellite ? RefusedByTypingAsync([], [satellite]) : Task.FromResult(false);
    }

    /// <summary>The answer to a write problem, unless a value is being typed in another window: the question stays. "Cancel" writes nothing.</summary>
    public async Task ResolveProblemAsync(ProblemChoice choice)
    {
        if (await MayAnswerAsync(editing.Problem, writes: choice != ProblemChoice.Cancel))
        {
            await editing.ResolveAsync(choice);
        }
    }

    /// <summary>The answer about a changed key, likewise.</summary>
    public async Task AnswerKeyQuestionAsync(bool write)
    {
        if (await MayAnswerAsync(editing.KeyQuestion, write))
        {
            await editing.AnswerKeyQuestionAsync(write);
        }
    }

    /// <summary>False also if <paramref name="asked"/> was answered while the other window was asked: a second click must not answer the next question.</summary>
    private async Task<bool> MayAnswerAsync(WriteHalt? asked, bool writes) =>
        asked is not null && !(writes && await TypedElsewhereAsync(asked.WorkspaceId)) && ReferenceEquals(editing.Halt, asked);

    /// <summary>Writes the pending changes, unless a value is being typed in another window of the workspace.</summary>
    /// <param name="from">As in <see cref="TypedElsewhereAsync"/>.</param>
    public async Task FlushAsync(WorkspaceTabs workspace, TabSatellite? from = null)
    {
        if (!await TypedElsewhereAsync(workspace.WorkspaceId, from))
        {
            await editing.FlushAsync(workspace);
        }
    }

    /// <summary>↶, unless a value is being typed in another window of the workspace.</summary>
    public async Task UndoLastAsync(WorkspaceTabs workspace, Guid? shown)
    {
        if (!await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            await editing.UndoLastAsync(workspace, shown);
        }
    }

    /// <summary>Undo up to a write, unless a value is being typed in another window of the workspace.</summary>
    public async Task UndoToAsync(WorkspaceTabs workspace, Guid action, Guid newest)
    {
        if (!await TypedElsewhereAsync(workspace.WorkspaceId))
        {
            await editing.UndoToAsync(workspace, action, newest);
        }
    }

    /// <summary>
    /// Whether a value of the connection is being typed – in its window, showing it, or in a window of one of its tabs: before
    /// it reconnects by itself, which builds the tabs anew (review 3.83.0 windows, A7).
    /// </summary>
    internal async Task<bool> IsTypingInAsync(ConnectionScope scope)
    {
        var home = hub.WindowOf(scope);
        Func<Task<bool>>?[] pages =
        [
            home.Current == scope ? home.Typing : null,
            .. shell.Work.Satellites.Open.Where(s => !s.IsWaiting && s.ScopeIn(hub) == scope).Select(s => s.Typing),
        ];
        return (await Task.WhenAll(pages.Select(TypingInAsync))).Contains(true);
    }

    /// <summary>
    /// Connecting again by itself runs in the window the connection is in; the other window does not take the run over. It
    /// ends, as with "Stop": the connection shows its banner with "Connect again" in its new window (decision of the user
    /// 2026-12-10, second pass of the review of WP-112 – a lost VPN would otherwise hold the window for up to 10 minutes).
    /// </summary>
    private void StopReconnecting(ConnectionScope scope) => hub.WindowOf(scope).Controller?.Reconnect.Stop(scope);

    /// <summary>
    /// Why the connection cannot move now; null if it can. Work running on a session belongs to the window that started it
    /// (its progress, its dialogs), so it finishes first. Values typed but not confirmed in a form become pending changes
    /// here (the forms of the connection's window take them, as before a write).
    /// </summary>
    /// <param name="busy">The text when work runs on the connection, with its name: for a move or for closing the window.</param>
    /// <returns>The reason; <c>Typed</c>: it names a typed value that is not valid.</returns>
    private (string Text, bool Typed)? Refusal(ConnectionScope scope, string busy)
    {
        var name = scope.Profile?.Name ?? "";
        var workspaces = scope.Workspaces.Open.Select(w => w.Id).ToList();
        if (workspaces.Any(IsAtWork))
        {
            return (TextFormat.Format(busy, name), false);
        }

        var there = hub.WindowOf(scope).Controller?.Lifecycle ?? this;
        if (there._leaving.Contains(scope))
        {
            return (TextFormat.Format(ShellText.Window_RefusedLeaving, name), false);
        }

        if (there.AsksAbout(scope))
        {
            return (TextFormat.Format(ShellText.Window_RefusedQuestion, name), false);
        }

        return workspaces.Select(shell.PrepareWrite).FirstOrDefault(reason => reason is not null) is { } typed ? (typed, true) : null;
    }

    /// <summary>
    /// Something runs on the workspace's session or in one of its views, or waits for an answer about a write: its view stays where
    /// it is (ADR 0065, 0066).
    /// </summary>
    private bool IsAtWork(Guid workspaceId) =>
        editing.HoldsSession(workspaceId) || editing.HasHalt(workspaceId) || shell.Work.HasRun(workspaceId) || shell.BackgroundReads.ReadingFor(workspaceId) is not null
        || DiffTabOf(workspaceId) is { IsBusy: true };

    /// <summary>
    /// A question about the connection waits in this window (a commit or rollback to confirm, a tab to close, a proposal of an
    /// agent, unlocking): it stays with its answer – moved away, the answer acted on the former window, or the question came up
    /// unasked once the connection was back (ADR 0065; review 3.83.0 windows, A15: only write problems counted).
    /// </summary>
    private bool AsksAbout(ConnectionScope scope)
    {
        Guid?[] asked =
        [
            ConfirmCommit?.WorkspaceId, ConfirmRollback?.WorkspaceId, ConfirmClosePinned, ConfirmReset, ConfirmDeleteWorkspace?.Id,
            ConfirmCloseTab?.Tab.WorkspaceId, ConfirmCloseTabs?.Target.WorkspaceId, ConfirmRedo?.Workspace.WorkspaceId, RedoRowsDiffer?.Workspace.WorkspaceId,
            AgentProposal?.WorkspaceId, shell.PendingUnlock, .. PendingLeave?.WorkspaceIds.Select(id => (Guid?)id) ?? [],
            .. ConfirmDrop?.Items.Select(i => (Guid?)i.Workspace.WorkspaceId) ?? [], .. ConfirmStopExports?.Exports.Select(e => e.WorkspaceId) ?? [],
        ];
        return asked.OfType<Guid>().Any(id => scope.Workspaces.Find(id) is not null) || ConfirmDrop?.Unsaved.Any(u => u.State.ConnectionId == scope.Id) == true;
    }
}
