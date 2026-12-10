using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;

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
    public TabSatellite? ShowInOwnWindow(WorkspaceTab tab, ScreenPoint? at = null)
    {
        if (tab.Satellite is null && SatelliteRefusal(tab, ShellText.Satellite_OpenRefusedBusy) is { } refused)
        {
            shell.Notify(refused);
            return null;
        }

        return shell.ShowInOwnWindow(tab, at);
    }

    /// <summary>
    /// The satellite's window is about to close and give its tab back to the bar (the view is built anew there): true if it
    /// stays open, because work runs on the tab's workspace or a value typed into a form is not valid; the reason is shown.
    /// </summary>
    public bool SatelliteCloseRefused(TabSatellite satellite)
    {
        if (!satellite.IsOpen || satellite.IsWaiting || SatelliteRefusal(satellite.Tab, ShellText.Satellite_CloseRefusedBusy) is not { } refused)
        {
            return false;
        }

        shell.Notify(refused);
        return true;
    }

    /// <param name="busy">The text when work runs on the workspace, with the tab's name.</param>
    private string? SatelliteRefusal(WorkspaceTab tab, string busy)
    {
        var id = tab.WorkspaceId;
        if (editing.HoldsSession(id) || editing.HasHalt(id) || shell.BackgroundReads.ReadingIn(id) is not null)
        {
            return TextFormat.Format(busy, tab.Caption);
        }

        return shell.PrepareWrite(id);
    }
}
