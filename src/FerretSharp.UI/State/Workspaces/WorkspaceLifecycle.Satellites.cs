using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

// A tab in a window of its own (WP-115, decisions of the user 2026-12-09/10): the tab stays in its workspace with its session
// and transaction; its view is built anew in the other window (rows load again, filters, pending changes and undo stay), as
// when a connection moves to another window (WP-112).
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// "Open in own window": the tab leaves the bar for a window of its own. Not while work runs on its workspace's session
    /// (its progress and its result are drawn by the view, which is built anew) or a value typed into a form is not valid;
    /// values typed but not confirmed become pending changes first. Null and a notice if not.
    /// </summary>
    /// <param name="at">Where the tab was dropped when it was dragged out of the window; the window opens there.</param>
    /// <param name="cellEditing">A value is being typed in the tab (from the shortcut): its view is built anew, the value would be gone.</param>
    public TabSatellite? ShowInOwnWindow(WorkspaceTab tab, ScreenPoint? at = null, bool cellEditing = false)
    {
        if (tab.Satellite is null && (cellEditing ? (ShellText.Satellite_RefusedTyping, false) : SatelliteRefusal(tab, ShellText.Satellite_OpenRefusedBusy)) is { } refused)
        {
            shell.Notify(refused.Text, on: shell.SourceOf(tab.WorkspaceId), masked: refused.Typed ? ShellText.Notices_ValueRefused : null);
            return null;
        }

        return shell.ShowInOwnWindow(tab, at);
    }

    /// <summary>
    /// The satellite's window is about to close and give its tab back to the bar (the view is built anew there): true if it
    /// stays open, because work runs on the tab's workspace or a value typed into a form is not valid; the reason is shown.
    /// </summary>
    /// <param name="cellEditing">A value is being typed in the satellite's page (review WP-115): it would be gone.</param>
    public bool SatelliteCloseRefused(TabSatellite satellite, bool cellEditing = false)
    {
        if (!satellite.IsOpen || satellite.IsWaiting
            || (cellEditing ? (ShellText.Satellite_RefusedTyping, false) : SatelliteRefusal(satellite.Tab, ShellText.Satellite_CloseRefusedBusy)) is not { } refused)
        {
            return false;
        }

        shell.Notify(refused.Text, on: shell.SourceOf(satellite.Tab.WorkspaceId), masked: refused.Typed ? ShellText.Notices_ValueRefused : null);
        return true;
    }

    /// <summary>
    /// The user gives the tab back – the button of the satellite's bar, its native window closing: its page is asked first
    /// whether a value is being typed (<see cref="TabSatellite.Typing"/>; review WP-115), then like <see cref="SatelliteCloseRefused"/>.
    /// True if the tab went back (the satellite ended, the host closes its window).
    /// </summary>
    public async Task<bool> ReturnFromSatelliteAsync(TabSatellite satellite)
    {
        var typing = await TypingInAsync(satellite.Typing);
        if (!satellite.IsOpen || SatelliteCloseRefused(satellite, typing))
        {
            return false;
        }

        shell.Work.Return(satellite, hub);
        return true;
    }

    /// <summary>Whether a value is being typed in the page of a window about to close; false if it does not answer in time.</summary>
    private async Task<bool> TypingInAsync(Func<Task<bool>>? typing)
    {
        if (typing is null)
        {
            return false;
        }

        try
        {
            return await typing().WaitAsync(TypingAnswer, _time);
        }
        catch (TimeoutException)
        {
            // A page that hangs without crashing does not answer (second review WP-115): its window would never close.
            logger.LogWarning("A window did not say whether a value is typed; it closes");
            return false;
        }
        catch (Exception ex)
        {
            // Its page cannot even be asked (a script that did not load): the app would never close (code review R14, 8).
            logger.LogError(ex, "A window could not be asked whether a value is typed; it closes");
            return false;
        }
    }

    /// <summary>How long closing a window or giving a tab back waits for its page to say whether a value is typed.</summary>
    internal static readonly TimeSpan TypingAnswer = TimeSpan.FromSeconds(2);

    /// <param name="busy">The text when work runs on the workspace, with the tab's name.</param>
    /// <returns>The reason; <c>Typed</c>: it names a typed value that is not valid.</returns>
    private (string Text, bool Typed)? SatelliteRefusal(WorkspaceTab tab, string busy)
    {
        var id = tab.WorkspaceId;
        if (editing.HoldsSession(id) || editing.HasHalt(id) || shell.BackgroundReads.ReadingIn(id) is not null)
        {
            return (TextFormat.Format(busy, tab.Caption), false);
        }

        return shell.PrepareWrite(id) is { } typed ? (typed, true) : null;
    }
}
