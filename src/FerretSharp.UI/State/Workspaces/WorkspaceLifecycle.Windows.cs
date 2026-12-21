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

        hub.OpenWindow().ConnectWhenShown(profile);
    }

    /// <summary>
    /// Moves the connection to <paramref name="target"/>, or to a new window; says why not if work runs on it (a write, an
    /// export, a question waiting for an answer) or a value typed into a form is not valid.
    /// </summary>
    public void MoveToWindow(ConnectionScope scope, ShellWindow? target)
    {
        if (Refusal(scope, ShellText.Window_MoveRefusedBusy) is { } refused)
        {
            shell.Notify(refused.Text, on: new(scope.Id), masked: refused.Typed ? ShellText.Notices_ValueRefused : null);
            return;
        }

        var to = target ?? hub.OpenWindow();
        var from = hub.WindowOf(scope);
        if (!hub.Move(scope, to))
        {
            return; // that window has closed meanwhile: it stays, and keeps connecting again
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
        var satellites = shell.Work.Satellites.Open.Where(s => !s.IsWaiting && s.ScopeIn(hub) is { } scope && window.Open.Contains(scope)).ToList();
        var typing = await Task.WhenAll([TypingInAsync(window.Typing), .. satellites.Select(s => TypingInAsync(s.Typing))]);
        if (typing[0])
        {
            shell.Notify(ShellText.Satellite_RefusedTyping);
            return true;
        }

        if (satellites.Where((_, i) => typing[i + 1]).FirstOrDefault() is { } typed)
        {
            shell.Notify(TextFormat.Format(ShellText.Window_CloseRefusedTyping, typed.Tab.Caption));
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
        if (workspaces.Any(id => editing.HoldsSession(id) || editing.HasHalt(id) || shell.BackgroundReads.ReadingIn(id) is not null))
        {
            return (TextFormat.Format(busy, name), false);
        }

        var owner = shell.OtherWindowOf(scope.Id) ?? shell;
        return workspaces.Select(owner.PrepareWrite).FirstOrDefault(reason => reason is not null) is { } typed ? (typed, true) : null;
    }
}
