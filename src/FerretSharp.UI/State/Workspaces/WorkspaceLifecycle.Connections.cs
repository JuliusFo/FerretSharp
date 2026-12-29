using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

// The connection-level part of the lifecycle (R3b, a file of its own): showing, reconnecting, disconnecting, deleting a
// connection and quitting – each asking first about the uncommitted work it would drop.
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// Shows the connection, opening it if it is not open yet (WP-24): the connection shown so far stays open in the
    /// background with its workspaces and transactions, so there is nothing to ask. A connection found lost in the
    /// background is only shown – with the banner, so the user sees that its uncommitted work is gone – and connected
    /// again through <see cref="ReconnectAsync"/>; a failed one is connected again right away. Always with the profile as saved
    /// (<see cref="Saved"/>).
    /// </summary>
    /// <remarks>
    /// Not open yet, it goes to the window it was in last (<see cref="ShellState.ConnectInRememberedWindow"/>) with the link or
    /// script waiting for it, from wherever the user connects it (review 3.83.0 windows, A30: menus and pages opened it here).
    /// </remarks>
    public Task ConnectAsync(ConnectionProfile profile)
    {
        if (hub.WindowOf(profile.Id) is { } owner && owner != window && owner.Controller is { } there)
        {
            // Open in another window (WP-112): that window connects it again, with its password dialog (review WP-112).
            hub.RequestFocus(owner);
            return there.Lifecycle.ConnectAsync(profile);
        }

        return shell.ConnectInRememberedWindow(Saved(profile)) ? Task.CompletedTask : ConnectHereAsync(profile);
    }

    /// <summary><see cref="ConnectAsync"/> in this window, wherever the connection was last.</summary>
    internal Task ConnectHereAsync(ConnectionProfile profile)
    {
        profile = Saved(profile);
        var origin = shell.TakeConnectOrigin(profile.Id);
        SaveTabs();
        if (hub.Find(profile.Id) is { Lost: not null } lost)
        {
            window.Show(lost);
            return Task.CompletedTask;
        }

        // WP-35: an imported connection has no password yet – ask instead of failing with "no password saved".
        if (hub.Find(profile.Id) is not { } open || ConnectionHub.NeedsConnect(open))
        {
            if (!connections.HasPassword(profile.Id))
            {
                shell.RequestPassword(profile, origin);
                return Task.CompletedTask;
            }
        }

        AllowHistories(profile);

        // Showing (and opening the scope) here on the UI thread; only connecting runs in the background – ActiveConnection
        // reports progress through its Changed event and never throws.
        var scope = window.Show(profile);
        if (ConnectionHub.NeedsConnect(scope))
        {
            _ = Task.Run(() => scope.Active.ConnectAsync(profile, CancellationToken.None));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Connects without showing the connection (WP-105: the targets of a designer change): opens its scope in the
    /// background and connects it there. One with no saved password is shown and asked for it like <see cref="ConnectAsync"/>
    /// (the password dialog serves the shown connection only); a lost one is left to its banner.
    /// </summary>
    /// <returns>Ends when connecting has ended; false if it was not started here.</returns>
    public async Task<bool> ConnectInBackgroundAsync(ConnectionProfile profile)
    {
        // Deleted while the dialog was open: nothing to connect (review WP-105).
        if (!connections.Profiles.Any(p => p.Id == profile.Id))
        {
            return false;
        }

        profile = Saved(profile);
        if (hub.Find(profile.Id) is { } open && (open.Lost is not null || !ConnectionHub.NeedsConnect(open)))
        {
            return false;
        }

        if (!connections.HasPassword(profile.Id))
        {
            await ConnectAsync(profile);
            return false;
        }

        AllowHistories(profile);
        var scope = window.OpenInBackground(profile);
        await Task.Run(() => scope.Active.ConnectAsync(profile, CancellationToken.None));
        return true;
    }

    /// <summary>
    /// "Reconnect" after the connection was lost: its transactions are gone. What the app still holds of it – pending changes,
    /// drafts – is named first and dropped only if the user agrees (review 3.83.0, A2; decision of the user). Its old
    /// sessions and workspace tabs are dropped; the workspaces are restored from what was saved. Connects with the profile as
    /// saved, like <see cref="ReconnectInPlaceAsync"/>: the banner holds the one of the lost session, and a change the session
    /// waited for (environment, read-only) would wait on (review WP-103).
    /// </summary>
    public Task ReconnectAsync(ConnectionProfile profile)
    {
        if (hub.Find(profile.Id) is not { } scope)
        {
            shell.Connect(Saved(profile));
            return Task.CompletedTask;
        }

        return GuardReconnectAsync(scope, () =>
        {
            DropLost(scope);
            window.Show(scope);
            shell.ShowExplorer();
            var saved = Saved(profile);
            _ = Task.Run(() => scope.Active.ConnectAsync(saved, CancellationToken.None));
            return Task.CompletedTask;
        });
    }

    /// <summary>Asks about the work reconnecting drops; answered after the connection came back otherwise, nothing happens.</summary>
    private Task GuardReconnectAsync(ConnectionScope scope, Func<Task> reconnect) =>
        GuardAsync(new Leaving(TextFormat.Format(ShellText.Lifecycle_ReconnectWhat, scope.Profile?.Name), () => WorkspacesOf([scope]),
            () => scope.Lost is null || !hub.Open.Contains(scope) ? Task.CompletedTask : reconnect())
        {
            DropLabel = ShellText.Dialogs_DropAndReconnect,
            OnlyLost = true,
        });

    /// <summary>
    /// "Reconnect" in a dialog about a lost connection (the rollout, the DDL of a comparison): like <see cref="ReconnectAsync"/>,
    /// but where the user is – after the same question about the work it drops.
    /// </summary>
    public Task ReconnectInPlaceAsync(ConnectionScope scope) => GuardReconnectAsync(scope, () => ConnectInPlaceAsync(scope, byUser: true));

    /// <summary>
    /// Reconnecting by itself (<see cref="AutoReconnect"/>, which starts only if nothing would be lost): where the user is – a
    /// connection in the background stays there, the shown one stays on its page. A later attempt after a failed one only
    /// connects; a login refused before is not tried again. Ends when connecting has ended (opening the session has limits,
    /// <see cref="SessionOpening"/>: nobody watches the attempt).
    /// </summary>
    public Task ReconnectByItselfAsync(ConnectionScope scope) => ConnectInPlaceAsync(scope, byUser: false);

    private Task ConnectInPlaceAsync(ConnectionScope scope, bool byUser)
    {
        if (scope.Profile is not { } shown)
        {
            return Task.CompletedTask;
        }

        var profile = Saved(shown);

        if (scope.Lost is not null)
        {
            DropLost(scope);
        }

        return Task.Run(() => scope.Active.ConnectAsync(profile, CancellationToken.None, byUser));
    }

    /// <summary>
    /// The profile as saved now (review 3.76.0 structure, A4): whoever connects passes the one they hold – the banner the lost
    /// session's, "Try again" the failed one's –, and a change saved since (address, user, environment) would not apply
    /// (review WP-103, B7). The one passed if it is not saved (deleted meanwhile).
    /// </summary>
    private ConnectionProfile Saved(ConnectionProfile profile) => connections.Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? profile;

    /// <summary>The lost connection's transactions are gone: its tabs' changes are forgotten, the workspaces restored from what was saved.</summary>
    private void DropLost(ConnectionScope scope)
    {
        foreach (var workspace in WorkspacesOf(scope))
        {
            editing.Forget(workspace.WorkspaceId);
        }

        SaveTabs();
        scope.Active.BeginReconnect();
        shell.ClearWorkspaces(scope.Id);
    }

    /// <summary>
    /// The connection was edited while open (review 3.31.0, A8): disconnect – asking about its uncommitted work first, as
    /// "Disconnect" does – and connect again with the saved profile, so kind, read-only, address, user and schema apply. In the
    /// window it is in, whichever one edited it (review 3.83.0 windows, A14).
    /// </summary>
    public async Task ReconnectChangedAsync(ConnectionProfile profile)
    {
        var scope = hub.Find(profile.Id);
        if (scope is not null)
        {
            await SaveBeforeClosingAsync([scope]);
        }

        if (scope is not null && await RefusedByTypingAsync(scope)) // after the wait for the files: typed meanwhile it counts, too (code review 2)
        {
            return; // the offer stays: without it the session would go on with the profile of before, also one marked as production
        }

        if (shell.ReconnectOffer?.Id == profile.Id)
        {
            shell.CancelReconnectOffer(); // not the next one's: a second click also gets here after the wait
        }

        if (scope is null)
        {
            return;
        }

        await GuardAsync(new Leaving(TextFormat.Format(ShellText.Lifecycle_DisconnectWhat, profile.Name), () => WorkspacesOf([scope]), async () =>
        {
            if (!hub.Open.Contains(scope))
            {
                return; // disconnected meanwhile, maybe opened again: that one has the saved profile
            }

            var home = hub.WindowOf(scope);
            await DisconnectCoreAsync(scope);
            // Its window may have closed while the sessions did, seconds over a silent VPN: then the main one takes it.
            var there = (hub.IsOpen(home) ? home.Controller : null) ?? hub.MainWindow.Controller;
            await (there?.Lifecycle ?? this).ConnectHereAsync(profile);
        }) { EndsSessions = true, Closing = () => StillOpen([scope]), RefusedByTyping = () => RefusedByTypingAsync(scope) });
    }

    /// <summary>Disconnects an open connection, shown or not, after asking about its uncommitted work.</summary>
    public Task DisconnectAsync(ConnectionScope scope) =>
        DisconnectAllAsync([scope], DisconnectWhat(scope));

    private static string DisconnectWhat(ConnectionScope scope) => TextFormat.Format(ShellText.Lifecycle_DisconnectWhat, scope.Profile?.Name);

    /// <summary>
    /// Disconnects several connections (WP-66, "Disconnect all" of a group) after one question about the uncommitted work
    /// of all of them – one after the other, each question would replace the one before. All of them close at once
    /// (review 3.54.0, A1). Not while a value is typed in one of them, as the × (code review WP-121) – except in a lost one: there
    /// it can no longer be written, and the banner must be able to let go of the connection.
    /// </summary>
    public async Task DisconnectAllAsync(IReadOnlyList<ConnectionScope> scopes, string what)
    {
        var page = shell.Page;
        await SaveBeforeClosingAsync(scopes);
        Task<bool> RefusedAsync() => RefusedByTypingAsync([.. StillOpen(scopes).Where(s => s.Lost is null)], workspaceId: null);
        if (await RefusedAsync()) // after the wait for the files, as before quitting: typed meanwhile it was dropped (code review 2)
        {
            return;
        }

        await GuardAsync(new Leaving(what, () => WorkspacesOf(scopes), () => DisconnectCoreAsync(scopes, page))
        {
            EndsSessions = true,
            Closing = () => StillOpen(scopes),
            RefusedByTyping = RefusedAsync,
        });
    }

    /// <summary>A value is being typed in one of its tabs, and it is not lost: said, and nothing closes.</summary>
    private async Task<bool> RefusedByTypingAsync(ConnectionScope scope) =>
        scope.Lost is null && await RefusedByTypingAsync([scope], workspaceId: null);



    private IReadOnlyList<ConnectionScope> StillOpen(IReadOnlyList<ConnectionScope> scopes) => [.. scopes.Where(hub.Open.Contains)];

    public async Task DeleteAsync(ConnectionProfile profile)
    {
        shell.CancelDelete();
        if (hub.Find(profile.Id) is not { } scope)
        {
            await DeleteCoreAsync(profile);
            return;
        }

        if (await RefusedByTypingAsync(scope))
        {
            return;
        }

        await GuardAsync(new Leaving(ConnectionViewText.Connection_Delete, () => WorkspacesOf([scope]), async () =>
        {
            await DisconnectCoreAsync(scope);
            if (hub.Find(profile.Id) is not null)
            {
                // Opened again while its sessions closed or the question waited: its workspaces are in use (A20).
                shell.Notify(TextFormat.Format(ShellText.Lifecycle_NotDeletedOpenAgain, profile.Name), level: NoticeLevel.Warning, on: new(profile.Id));
                return;
            }

            await DeleteCoreAsync(profile);
        }) { EndsSessions = true, RefusedByTyping = () => RefusedByTypingAsync(scope) });
    }

    /// <summary>
    /// Quitting with uncommitted work in any open connection, or while exports run (review 3.44.0, A5), asks first (the
    /// window's closing handler, <see cref="ExitGuard"/>).
    /// </summary>
    /// <remarks>
    /// Also with the work of a lost connection (review 3.83.0 windows, A4; it went without a word), a table draft or a value
    /// typed in a form (A5), and while a statement or DDL runs (A6), or with a workspace that could not be saved (review 3.84.0
    /// saved-state, GS2).
    /// </remarks>
    public bool CanExit => !SchemaRunRunning && shell.BackgroundReads.Running.Count == 0 && hub.Open.All(s => s.Workspaces.Unsaved.Count == 0)
        && LostWork.Of(shell, editing, shell.AllWorkspaces, w => IsLost(w.WorkspaceId)).Count == 0
        && !shell.AllWorkspaces.Any(w => !IsLost(w.WorkspaceId) && LostWork.IsUnfinished(editing, w));

    /// <summary>
    /// A rollout or a comparison's DDL runs (review 3.75.0, A3): quitting – or the restart into an update – would stop it in the
    /// middle of a statement, and nobody would know which targets got the change. Quitting waits; the run's own dialog cancels it.
    /// </summary>
    private bool SchemaRunRunning => schemaRunRunning?.Invoke() == true;

    /// <summary>Quitting was asked for while a schema run runs: the notice says to wait or cancel the run first.</summary>
    public bool ExitBlockedByRun { get; private set; }

    public void DismissExitBlocked()
    {
        ExitBlockedByRun = false;
        shell.NotifyChanged();
    }

    /// <summary>
    /// Asking before quitting (review 3.44.0, A5), disconnecting, closing a workspace … while these exports run: they would be
    /// cancelled.
    /// </summary>
    public StopExportsQuestion? ConfirmStopExports { get; private set; }

    public Task RequestExitAsync(Action approve)
    {
        Leaving exit = null!;
        exit = new Leaving(ShellText.Lifecycle_ExitWhat, () => [.. shell.AllWorkspaces], () =>
        {
            // A question locks only its own window, and a commit can take minutes: an export, a rollout or a value typed in
            // another one meanwhile counts as much as before the question (code review R14, 2).
            if (exit.Asked)
            {
                return ExitAsync(exit);
            }

            approve();
            return Task.CompletedTask;
        }) { ToFront = true, Closing = () => hub.Open };
        return ExitAsync(exit);
    }

    /// <summary>Quits unless something holds it up; asks about what is open. Again after every answer, until nothing is new.</summary>
    private async Task ExitAsync(Leaving exit)
    {
        await SaveBeforeClosingAsync(hub.Open);
        if (await RefusedByTypingAsync(hub.Windows, shell.Work.Satellites.Open))
        {
            return;
        }

        if (SchemaRunRunning)
        {
            ExitBlockedByRun = true;
            shell.NotifyChanged();
            hub.RequestFocus(window);
            return;
        }

        if (shell.BackgroundReads.Running.Except(exit.StoppedExports).ToList() is { Count: > 0 } running)
        {
            ConfirmStopExports = new StopExportsQuestion(exit.What, running, async () =>
            {
                exit.StoppedExports.AddRange(running); // one started since the question is asked about (second pass of the code review R14, N2)
                await BackgroundReads.CancelAsync(running, ExportsCancelWait);
                await ExitAsync(exit);
            });
            shell.NotifyChanged();
            hub.RequestFocus(window);
            return;
        }

        exit.Asked = false; // nothing is awaited from here to the approval, unless something is asked
        await GuardAsync(exit);
    }

    /// <summary>
    /// "Cancel exports": cancels them and waits a moment for their temporary files to go (a read hanging on the VPN is not waited
    /// for), then goes on – with the question about uncommitted work as usual.
    /// </summary>
    public Task StopExportsAsync()
    {
        if (ConfirmStopExports is not { } question)
        {
            return Task.CompletedTask;
        }

        KeepExporting();
        return question.Then();
    }

    /// <summary>How long leaving waits for cancelled exports to end.</summary>
    internal static readonly TimeSpan ExportsCancelWait = TimeSpan.FromSeconds(3);

    public void KeepExporting()
    {
        ConfirmStopExports = null;
        shell.NotifyChanged();
    }

    private IReadOnlyList<WorkspaceTabs> WorkspacesOf(ConnectionScope scope) => shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id).ToList();

    /// <summary>
    /// The workspaces of those still open: one disconnected meanwhile (from another window) and opened again is a scope of its
    /// own, whose work an answer about the former must not touch (review 3.83.0 windows, A20).
    /// </summary>
    private IReadOnlyList<WorkspaceTabs> WorkspacesOf(IReadOnlyList<ConnectionScope> scopes) => [.. scopes.Where(hub.Open.Contains).SelectMany(WorkspacesOf)];

    private Task DisconnectCoreAsync(ConnectionScope scope) => DisconnectCoreAsync([scope]);

    /// <param name="page">Where the user was at the click: gone elsewhere since, they stay there (A23).</param>
    private async Task DisconnectCoreAsync(IReadOnlyList<ConnectionScope> asked, ShellPage? page = null)
    {
        var scopes = asked.Where(hub.Open.Contains).ToList();
        if (scopes.Count == 0)
        {
            return;
        }

        SaveTabs();
        foreach (var workspace in WorkspacesOf(scopes))
        {
            editing.Forget(workspace.WorkspaceId);
        }

        // Right after saving, not once the sessions have closed – seconds over a silent VPN (review 2026-12-21, K1): a tab's own
        // window said "no longer open" meanwhile, and tabs moved or closed in between no longer matched the saved list.
        // Opened again while they close, the connection restores its tabs from what was saved (review 3.31.0, A29).
        foreach (var scope in scopes)
        {
            shell.ClearWorkspaces(scope.Id);
        }

        var closing = hub.CloseAsync(scopes); // they have left the window already
        if (window.Current is null && (page is null || page == shell.Page))
        {
            // Not once the sessions have closed: over a silent VPN that took the user out of the settings seconds later (A23).
            shell.ShowConnections();
        }

        await closing;
    }

    /// <summary>
    /// A connection deleted here may be back with its id: "Save" in a dialog that was open in another window (code review of R28, 9).
    /// Not waited for – every entry of a history comes after it in the same gate.
    /// </summary>
    private void AllowHistories(ConnectionProfile profile)
    {
        if (connections.Profiles.Any(p => p.Id == profile.Id))
        {
            _ = history.AllowAsync(profile.Id, CancellationToken.None);
            _ = conditions.AllowAsync(profile.Id, CancellationToken.None);
            _ = recentObjects.AllowAsync(profile.Id, CancellationToken.None);
            _ = quality?.AllowAsync(profile.Id, CancellationToken.None);
            _ = schemaHistory?.AllowAsync(profile.Id, CancellationToken.None);
            _ = schemaStates?.AllowAsync(profile.Id);
        }
    }

    private async Task DeleteCoreAsync(ConnectionProfile profile)
    {
        await connections.DeleteAsync(profile.Id, CancellationToken.None);
        ConnectionDeleted?.Invoke(profile.Id);
        foreach (var satellite in shell.Work.Satellites.Open.Where(s => s.IsWaiting && s.ConnectionId == profile.Id).ToList())
        {
            satellite.End(); // it waited for a connection that is gone now (WP-115)
        }

        List<string> left = [.. await window.Shown.Workspaces.DeleteForConnectionAsync(profile.Id)];
        left.AddRange(await history.DeleteAsync(profile.Id, CancellationToken.None));
        left.AddRange(await conditions.DeleteAsync(profile.Id, CancellationToken.None));
        left.AddRange(await recentObjects.DeleteAsync(profile.Id, CancellationToken.None));
        left.AddRange(quality is null ? [] : await quality.DeleteAsync(profile.Id, CancellationToken.None));
        left.AddRange(schemaHistory is null ? [] : await schemaHistory.DeleteAsync(profile.Id, CancellationToken.None));
        left.AddRange(schemaStates is null ? [] : await schemaStates.ForgetAsync(profile.Id)); // WP-47: the schema as read last and what was seen of it
        if (left.Count > 0)
        {
            // SQL and filter values nobody can reach any more through the app (review 3.84.0 saved-state, GS7).
            shell.Notify(TextFormat.Format(ShellText.Lifecycle_DeletedFilesLeft, profile.Name), left, level: NoticeLevel.Warning, on: NoticeSource.App);
        }
    }
}
