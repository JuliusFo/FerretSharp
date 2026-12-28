namespace FerretSharp.UI.State;

/// <summary>
/// Tabs of one open workspace. The list keeps its rules itself (review 3.76.0 structure, A10): pinned tabs stand first, the
/// active tab is one of the list and visited once it is made active, and a tab leaving the list stops its work. A tab shown in
/// a window of its own (<see cref="WorkspaceTab.Satellite"/>, WP-115) stays in the list but out of the bar, and is never the
/// active one.
/// </summary>
/// <param name="connectionId">The connection the workspace belongs to (WP-24: several can be open).</param>
public sealed class WorkspaceTabs(Guid workspaceId, Guid connectionId)
{
    private readonly List<WorkspaceTab> _tabs = [];

    public Guid WorkspaceId { get; } = workspaceId;

    public Guid ConnectionId { get; } = connectionId;

    public IReadOnlyList<WorkspaceTab> Tabs => _tabs;

    /// <summary>The tabs in the tab bar, in order: all but those shown in a window of their own (WP-115).</summary>
    public IReadOnlyList<WorkspaceTab> Bar => [.. _tabs.Where(t => t.InBar)];

    public WorkspaceTab? ActiveTab { get; private set; }

    public int ActiveIndex => ActiveTab is null ? -1 : _tabs.IndexOf(ActiveTab);

    public int IndexOf(WorkspaceTab tab) => _tabs.IndexOf(tab);

    /// <summary>
    /// Makes an open tab the active one and marks it visited; null makes none active. False if the tab is not open here, or
    /// shown in a window of its own (WP-115: it comes forward there, <see cref="ShellState.ActivateTab"/>).
    /// </summary>
    public bool Activate(WorkspaceTab? tab)
    {
        if (tab is not null && (!_tabs.Contains(tab) || !tab.InBar))
        {
            return false;
        }

        ActiveTab = tab;
        tab?.Visited = true;
        return true;
    }

    /// <summary>
    /// Makes an open tab the active one without marking it visited: restored tabs and an agent's tab (WP-99 M3) are mounted,
    /// and read, only once shown.
    /// </summary>
    public void Select(WorkspaceTab? tab)
    {
        if (tab is null || (_tabs.Contains(tab) && tab.InBar))
        {
            ActiveTab = tab;
        }
    }

    /// <summary>Puts a tab at the end of its group: pinned ones first (WP-34).</summary>
    public void Add(WorkspaceTab tab) => Insert(tab, _tabs.Count);

    /// <summary>Puts a tab at <paramref name="index"/>, moved into its group: a pinned tab among the pinned ones, another after them (WP-34).</summary>
    public void Insert(WorkspaceTab tab, int index)
    {
        var pinned = PinnedCount;
        _tabs.Insert(tab.Pinned ? Math.Clamp(index, 0, pinned) : Math.Clamp(index, pinned, _tabs.Count), tab);
    }

    /// <summary>
    /// <paramref name="now"/> takes the place of <paramref name="old"/> (a preview tab, WP-90) and becomes active; the old one
    /// stops its work. False if <paramref name="old"/> is not open here.
    /// </summary>
    public bool Replace(WorkspaceTab old, WorkspaceTab now)
    {
        if (_tabs.IndexOf(old) is not (var index and >= 0))
        {
            return false;
        }

        _tabs[index] = now;
        old.Leave();
        Activate(now);
        return true;
    }

    /// <summary>
    /// Takes a tab out (closed); with <paramref name="remember"/> "Reopen closed tab" brings it back. The active one hands over
    /// to the tab on its place, or the last one.
    /// </summary>
    public void Remove(WorkspaceTab tab, bool remember)
    {
        var index = _tabs.IndexOf(tab);
        if (remember)
        {
            RememberClosed(tab);
        }

        _tabs.Remove(tab);
        tab.Leave();
        if (ActiveTab == tab)
        {
            Activate(BarTabAt(index));
        }
    }

    /// <summary>
    /// The active tab goes into a window of its own (WP-115): the tab on its right in the bar becomes active, or the one on
    /// its left, or none. Called once the tab is out of the bar.
    /// </summary>
    internal void LeftBar(WorkspaceTab tab)
    {
        if (ActiveTab == tab)
        {
            ActiveTab = null;
            Activate(BarTabAt(_tabs.IndexOf(tab))); // out of the bar already: the next one on its right, else the last on its left
        }
    }

    /// <summary>The tab of the bar at <paramref name="index"/> of the list or the next one after it, else the last of the bar; null if the bar is empty.</summary>
    private WorkspaceTab? BarTabAt(int index) =>
        _tabs.Skip(Math.Max(index, 0)).FirstOrDefault(t => t.InBar) ?? _tabs.LastOrDefault(t => t.InBar);

    /// <summary>Takes several tabs out, left to right; the active tab is none afterwards if it was among them.</summary>
    /// <returns>Whether the active tab was among them.</returns>
    public bool RemoveAll(Predicate<WorkspaceTab> match, bool remember)
    {
        var removed = _tabs.Where(t => match(t)).ToList();
        if (remember)
        {
            // Left to right, so "Reopen closed tab" brings the rightmost back first; each at its place before any was removed.
            foreach (var tab in removed)
            {
                RememberClosed(tab);
            }
        }

        _tabs.RemoveAll(match);
        foreach (var tab in removed)
        {
            tab.Leave();
        }

        var wasActive = ActiveTab is not null && removed.Contains(ActiveTab);
        if (wasActive)
        {
            ActiveTab = null;
        }

        return wasActive;
    }

    /// <summary>
    /// Takes every tab out – also with the work they run (review 3.76.0 structure, B9: after an error of the tab bar a data diff
    /// went on comparing and could no longer be cancelled).
    /// </summary>
    public void Clear(bool remember) => RemoveAll(_ => true, remember);

    /// <summary>Moves a tab before or after another one of its group. False if its place did not change.</summary>
    public bool Move(WorkspaceTab tab, WorkspaceTab target, bool after)
    {
        if (tab == target || tab.Pinned != target.Pinned || !_tabs.Contains(tab) || !_tabs.Contains(target))
        {
            return false;
        }

        var from = _tabs.IndexOf(tab);
        _tabs.RemoveAt(from);
        var to = _tabs.IndexOf(target) + (after ? 1 : 0);
        _tabs.Insert(to, tab);
        return to != from;
    }

    /// <summary>Pins or unpins a tab: it goes to the end of the pinned ones, or right after them, so the order of the others stays.</summary>
    public bool Pin(WorkspaceTab tab, bool pinned)
    {
        if (tab.Pinned == pinned || !_tabs.Remove(tab))
        {
            return false;
        }

        tab.Pinned = pinned;
        _tabs.Insert(PinnedCount, tab);
        return true;
    }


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
        if (!tab.IsSaved || _tabs.IndexOf(tab) is not (var index and >= 0))
        {
            return;
        }

        _closed.Add(new ClosedTab(tab as TableTab, tab.Save(Tabs), index, (tab as TableTab)?.Origin));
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
    public void Reopened(TableTab? closed, WorkspaceTab reopened)
    {
        if (closed is not { } old || reopened is not TableTab now)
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
/// A closed tab (WP-90): its saved state, its place in the bar, and – for a table tab – the tab itself (to put the reopened one in its
/// place in the jump chains) and the one it was opened from by an FK jump. Not the tab of any other kind: a closed SQL tab was kept
/// with all rows of its results (deep review 3.84.0 long-run, LM2).
/// </summary>
public sealed record ClosedTab(TableTab? Tab, Core.Workspaces.TabState State, int Index, TableTab? Origin);

/// <summary><see cref="Reload"/>: fetch the loaded rows again in place (after writing) – unlike <see cref="Refresh"/>, which starts at the top.</summary>
public enum TabCommand { ApplyFilters, Refresh, FindColumn, Reload, ReloadAfterTyping, RunScript, FocusRow, InsertScript, SaveScript, ToggleCondition, KeepResult, RunFromCell, RowHistory }

// The tabs of the open workspaces of all open connections: the tab part of the shell state (R3b, a file of its own).
