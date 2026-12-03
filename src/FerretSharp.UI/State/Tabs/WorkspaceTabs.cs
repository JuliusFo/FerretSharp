namespace FerretSharp.UI.State;

/// <summary>Tabs of one open workspace.</summary>
/// <param name="connectionId">The connection the workspace belongs to (WP-24: several can be open).</param>
public sealed class WorkspaceTabs(Guid workspaceId, Guid connectionId)
{
    public Guid WorkspaceId { get; } = workspaceId;

    public Guid ConnectionId { get; } = connectionId;

    public List<WorkspaceTab> Tabs { get; } = [];

    public WorkspaceTab? ActiveTab { get; set; }

    public int ActiveIndex => ActiveTab is null ? -1 : Tabs.IndexOf(ActiveTab);

    /// <summary>The pinned tabs stand first (WP-34); this many.</summary>
    public int PinnedCount => Tabs.TakeWhile(t => t.Pinned).Count();

    /// <summary>The table tabs (editing, FK navigation); LINQ tabs have no rows of their own.</summary>
    public IEnumerable<TableTab> TableTabs => Tabs.OfType<TableTab>();

    /// <summary>How many closed tabs a workspace remembers for "Reopen closed tab" (WP-90).</summary>
    public const int ClosedLimit = 20;

    private readonly List<ClosedTab> _closed = [];

    /// <summary>
    /// Tabs the user closed, the last one last (WP-90): only while the app runs, never saved (decision of the user). Tabs that
    /// vanish with their object, and tabs a preview jump replaced, are not in it.
    /// </summary>
    public IReadOnlyList<ClosedTab> Closed => _closed;

    /// <summary>Remembers a tab the user is closing, while it is still in <see cref="Tabs"/> (its state and place). Not for tabs that are not saved.</summary>
    public void RememberClosed(WorkspaceTab tab)
    {
        if (!tab.IsSaved || Tabs.IndexOf(tab) is not (var index and >= 0))
        {
            return;
        }

        _closed.Add(new ClosedTab(tab, tab.Save(Tabs), index, (tab as TableTab)?.Origin));
        if (_closed.Count > ClosedLimit)
        {
            _closed.RemoveAt(0);
        }
    }

    /// <summary>The last closed tab, taken off the list; null if there is none.</summary>
    public ClosedTab? TakeClosed()
    {
        if (_closed.Count == 0)
        {
            return null;
        }

        var last = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        return last;
    }

    /// <summary>
    /// A reopened tab stands in for the closed one in the chains of FK jumps (review of WP-90): open tabs, the tabs out of
    /// the bar in their chains, and closed ones that came from it lead back to the new tab, not to the old object.
    /// </summary>
    public void Reopened(WorkspaceTab closed, WorkspaceTab reopened)
    {
        if (closed is not TableTab old || reopened is not TableTab now)
        {
            return;
        }

        // Every tab of a chain: the bar, the tabs out of it that a preview replaced, and those the closed ones came from.
        var chained = TableTabs.Concat(_closed.Select(c => c.Origin).OfType<TableTab>()).ToList();
        foreach (var tab in chained.Concat(chained.SelectMany(t => t.Trail())).Distinct().ToList())
        {
            if (tab.Origin == old)
            {
                tab.Origin = now;
            }

            if (tab.Forward == old)
            {
                tab.Forward = now;
            }
        }

        for (var i = 0; i < _closed.Count; i++)
        {
            if (_closed[i].Origin == old)
            {
                _closed[i] = _closed[i] with { Origin = now };
            }
        }
    }
}

/// <summary>
/// A closed tab (WP-90): the tab itself (to put the reopened one in its place in the jump chains), its saved state, its place
/// in the bar, and – for a table tab – the tab it was opened from by an FK jump.
/// </summary>
public sealed record ClosedTab(WorkspaceTab Tab, Core.Workspaces.TabState State, int Index, TableTab? Origin);

/// <summary><see cref="Reload"/>: fetch the loaded rows again in place (after writing) – unlike <see cref="Refresh"/>, which starts at the top.</summary>
public enum TabCommand { ApplyFilters, Refresh, FindColumn, Reload, RunScript, FocusRow, InsertScript, SaveScript, ToggleCondition, KeepResult, RunFromCell }

// The tabs of the open workspaces of all open connections: the tab part of the shell state (R3b, a file of its own).
