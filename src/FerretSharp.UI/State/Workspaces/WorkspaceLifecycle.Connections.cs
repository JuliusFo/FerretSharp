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
    public Task ConnectAsync(ConnectionProfile profile)
    {
        if (hub.WindowOf(profile.Id) is { } owner && owner != window && owner.Controller is { } there)
        {
            // Open in another window (WP-112): that window connects it again, with its password dialog (review WP-112).
            hub.RequestFocus(owner);
            return there.Lifecycle.ConnectAsync(profile);
        }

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
        GuardLostAsync(TextFormat.Format(ShellText.Lifecycle_ReconnectWhat, scope.Profile?.Name), ShellText.Dialogs_DropAndReconnect, WorkspacesOf(scope),
            () => scope.Lost is null || !hub.Open.Contains(scope) ? Task.CompletedTask : reconnect());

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
    /// "Disconnect" does – and connect again with the saved profile, so kind, read-only, address, user and schema apply.
    /// </summary>
    public Task ReconnectChangedAsync(ConnectionProfile profile)
    {
        shell.CancelReconnectOffer();
        if (hub.Find(profile.Id) is not { } scope)
        {
            return Task.CompletedTask;
        }

        return GuardAsync(TextFormat.Format(ShellText.Lifecycle_DisconnectWhat, profile.Name), WorkspacesOf(scope), async () =>
        {
            await DisconnectCoreAsync(scope);
            await ConnectAsync(profile);
        });
    }

    /// <summary>Disconnects the shown connection (after asking about its uncommitted work); another open one is shown.</summary>
    public Task DisconnectAsync() => window.Current is { } current ? DisconnectAsync(current) : Task.CompletedTask;

    /// <summary>Disconnects an open connection, shown or not, after asking about its uncommitted work.</summary>
    public Task DisconnectAsync(ConnectionScope scope) =>
        GuardAsync(TextFormat.Format(ShellText.Lifecycle_DisconnectWhat, scope.Profile?.Name), WorkspacesOf(scope), () => DisconnectCoreAsync(scope));

    /// <summary>
    /// Disconnects several connections (WP-66, "Disconnect all" of a group) after one question about the uncommitted work
    /// of all of them – one after the other, each question would replace the one before. All of them close at once
    /// (review 3.54.0, A1).
    /// </summary>
    public Task DisconnectAllAsync(IReadOnlyList<ConnectionScope> scopes, string what) =>
        GuardAsync(what, scopes.SelectMany(WorkspacesOf).ToList(), () => DisconnectCoreAsync(scopes));

    public Task DeleteAsync(ConnectionProfile profile)
    {
        shell.CancelDelete();
        if (hub.Find(profile.Id) is not { } scope)
        {
            return DeleteCoreAsync(profile);
        }

        return GuardAsync(ConnectionViewText.Connection_Delete, WorkspacesOf(scope), async () =>
        {
            await DisconnectCoreAsync(scope);
            await DeleteCoreAsync(profile);
        });
    }

    /// <summary>
    /// Quitting with uncommitted work in any open connection, or while exports run (review 3.44.0, A5), asks first (the
    /// window's closing handler, <see cref="ExitGuard"/>).
    /// </summary>
    public bool CanExit => !SchemaRunRunning && shell.BackgroundReads.Running.Count == 0 && editing.WithWork().All(w => IsLost(w.WorkspaceId));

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

    /// <summary>Asking before quitting while these exports run: they would be cancelled (review 3.44.0, A5).</summary>
    public IReadOnlyList<BackgroundRead>? ConfirmExitExports { get; private set; }

    private Action? _approveExit;

    public Task RequestExitAsync(Action approve)
    {
        if (SchemaRunRunning)
        {
            ExitBlockedByRun = true;
            shell.NotifyChanged();
            return Task.CompletedTask;
        }

        if (shell.BackgroundReads.Running is { Count: > 0 } running)
        {
            (ConfirmExitExports, _approveExit) = (running.ToList(), approve);
            shell.NotifyChanged();
            return Task.CompletedTask;
        }

        return GuardExitAsync(approve);
    }

    /// <summary>The work of a lost connection does not hold up quitting (<see cref="CanExit"/>).</summary>
    private Task GuardExitAsync(Action approve) =>
        GuardConnectedAsync(ShellText.Lifecycle_ExitWhat, shell.AllWorkspaces, () =>
        {
            approve();
            return Task.CompletedTask;
        });

    /// <summary>
    /// "Cancel exports and quit": cancels them and waits a moment for their temporary files to go (a read hanging on the VPN
    /// is not waited for), then asks about uncommitted work as usual.
    /// </summary>
    public async Task ExitCancellingExportsAsync()
    {
        if (_approveExit is not { } approve)
        {
            return;
        }

        CancelExitExports();
        await shell.BackgroundReads.CancelAllAsync(ExportsCancelWait);
        await GuardExitAsync(approve); // an export still hanging is not asked about again
    }

    /// <summary>How long quitting waits for cancelled exports to end.</summary>
    internal static readonly TimeSpan ExportsCancelWait = TimeSpan.FromSeconds(3);

    public void CancelExitExports()
    {
        (ConfirmExitExports, _approveExit) = (null, null);
        shell.NotifyChanged();
    }

    private IReadOnlyList<WorkspaceTabs> WorkspacesOf(ConnectionScope scope) => shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id).ToList();

    private Task DisconnectCoreAsync(ConnectionScope scope) => DisconnectCoreAsync([scope]);

    private async Task DisconnectCoreAsync(IReadOnlyList<ConnectionScope> scopes)
    {
        SaveTabs();
        foreach (var workspace in scopes.SelectMany(WorkspacesOf))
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

        await hub.CloseAsync(scopes);

        if (window.Current is null)
        {
            shell.ShowConnections();
        }
    }

    private async Task DeleteCoreAsync(ConnectionProfile profile)
    {
        await connections.DeleteAsync(profile.Id, CancellationToken.None);
        foreach (var satellite in shell.Work.Satellites.Open.Where(s => s.IsWaiting && s.ConnectionId == profile.Id).ToList())
        {
            satellite.End(); // it waited for a connection that is gone now (WP-115)
        }

        await window.Shown.Workspaces.DeleteForConnectionAsync(profile.Id);
        history.Delete(profile.Id);
        conditions.Delete(profile.Id);
        recentObjects.Delete(profile.Id);
        schemaStates?.Forget(profile.Id); // WP-47: the schema as read last and what was seen of it
    }
}
