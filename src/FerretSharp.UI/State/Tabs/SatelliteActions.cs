using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// The global shortcuts in a tab's window of its own (WP-115, decision of the user 2026-12-10): those of the tab itself –
/// apply filters, refresh, find a column, the SQL tab's run and save, the condition, writing its pending changes – and
/// closing the tab's window. The window-wide ones (commit, rollback, the palette, switching connections) belong to the
/// window of the connection and do nothing here.
/// </summary>
public static class SatelliteActions
{
    /// <summary>Runs <paramref name="action"/> for the satellite's tab; false if it does nothing in a satellite (or not now).</summary>
    /// <param name="shell">The controller of the window of the tab's connection.</param>
    /// <param name="cellEditing">A cell of the tab's grid is being edited (closing would lose the value).</param>
    public static bool Run(ShortcutAction action, TabSatellite satellite, ShellController shell, bool cellEditing)
    {
        if (!satellite.IsOpen)
        {
            return false;
        }

        var tab = satellite.Tab;
        switch (action)
        {
            case ShortcutAction.ApplyFilters:
                return Command(shell, tab, TabCommand.ApplyFilters, TabCommand.ApplyFilters);
            case ShortcutAction.Refresh:
                return Command(shell, tab, TabCommand.Refresh, TabCommand.Refresh);
            case ShortcutAction.FindColumn:
                if (Command(shell, tab, TabCommand.FindColumn, TabCommand.FindColumn))
                {
                    return true;
                }

                // As in the window of the connection (ShellActions.ToldWhenPressed, decision of the user 2026-12-11): the notice
                // shows in this window and in the connection's.
                shell.State.Notify(ShellText.Palette_NotInThisTab);
                return false;
            case ShortcutAction.RunScript:
                return Command(shell, tab, TabCommand.RunScript, TabCommand.RunScript);
            case ShortcutAction.SaveScript:
                return Command(shell, tab, TabCommand.SaveScript, TabCommand.RunScript);
            case ShortcutAction.KeepResult:
                return Command(shell, tab, TabCommand.KeepResult, TabCommand.RunScript);
            case ShortcutAction.ToggleCondition when tab is TableTab { TimeTravel: null }:
                shell.State.RequestTabCommand(tab, TabCommand.ToggleCondition);
                return true;
            case ShortcutAction.RowHistory when tab is TableTab table && RowHistoryRows.Unavailable(table) is null:
                shell.State.RequestTabCommand(tab, TabCommand.RowHistory);
                return true;
            case ShortcutAction.Flush:
                if (shell.State.FindWorkspace(tab.WorkspaceId) is not { } workspace || !shell.Hub.ScopeOfWorkspace(tab.WorkspaceId).Workspaces.IsWritable(tab.WorkspaceId))
                {
                    return false;
                }

                shell.Run(() => shell.Lifecycle.FlushAsync(workspace, satellite));
                return true;
            case ShortcutAction.CloseTab:
                if (shell.Lifecycle.SatelliteCloseRefused(satellite, cellEditing))
                {
                    return false;
                }

                shell.State.ReturnFromSatellite(satellite);
                return true;
            default:
                return false;
        }
    }

    private static bool Command(ShellController shell, WorkspaceTab tab, TabCommand command, TabCommand handled)
    {
        if (!tab.Handles(handled))
        {
            return false;
        }

        shell.State.RequestTabCommand(tab, command);
        return true;
    }
}
