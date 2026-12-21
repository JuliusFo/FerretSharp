using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>Watching a table tab (WP-109): start, stop, give up the watch session.</summary>
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// Starts watching <paramref name="tab"/> on its connection's watch session; says why not (notice) if the tab cannot be
    /// watched. The tab's grid follows: it reads the committed state anew and stops editing.
    /// </summary>
    public bool StartWatch(TableTab tab, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.WatchUnavailable(tab.Details) is { } refusal)
        {
            shell.Notify(refusal, on: shell.SourceOf(tab.WorkspaceId));
            return false;
        }

        tab.StartWatch(interval ?? TabWatch.DefaultInterval, _time.GetUtcNow(), ScopeOf(tab.WorkspaceId).Active.WatchReads);
        tab.KeepOpen(); // a preview tab stays: the next FK jump would replace it and end the watch unseen (review WP-109, 8)
        shell.NotifyChanged();
        return true;
    }

    /// <summary>The user stops watching: the grid reads on the workspace's session again and may edit.</summary>
    public void StopWatch(TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        tab.StopWatch();
        shell.NotifyChanged();
    }

    /// <summary>"Disconnect session" of a watched tab whose read hangs: the watch session is given up, the next round opens a new one.</summary>
    public void ResetWatchReads(Guid workspaceId)
    {
        ScopeOf(workspaceId).Active.WatchReads.Reset();
        shell.Notify(ShellText.Lifecycle_ReadsReset, on: shell.SourceOf(workspaceId));
    }
}
