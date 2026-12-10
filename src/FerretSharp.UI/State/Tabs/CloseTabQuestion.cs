namespace FerretSharp.UI.State;

/// <summary>What closing a tab would lose, so the user is asked first.</summary>
public enum CloseTabLoss
{
    /// <summary>Pending changes of a table tab (not written yet).</summary>
    PendingChanges,

    /// <summary>
    /// A value typed but not confirmed yet: in a grid cell being edited (asked from shortcuts.js by the shortcut and the
    /// tab bar) or in a field of the form beside the grid. The dialog takes the focus, which usually turns the value into
    /// a pending change – the dialog then counts pending changes instead.
    /// </summary>
    TypedValue,

    /// <summary>The draft of the table designer (WP-23): a table tab in edit mode, a new table.</summary>
    TableDraft,

    /// <summary>
    /// Keys typed into a SQL or LINQ tab's editor that the tab does not know of yet (its debounce): "Reopen closed tab"
    /// (WP-90) would bring the tab back without them. Its text alone is no loss any more – reopening brings it back.
    /// </summary>
    EditorText,
}

/// <summary>A tab waiting for "Discard and close".</summary>
public sealed record CloseTabQuestion(WorkspaceTab Tab, CloseTabLoss Loss)
{
    /// <summary>Why <paramref name="tab"/> must not close without asking; null if nothing would be lost.</summary>
    /// <param name="typedValue">
    /// Something typed is not taken yet: a grid cell being edited, or keys a SQL editor has not reported (its debounce).
    /// </param>
    public static CloseTabQuestion? For(WorkspaceTab tab, bool typedValue) => tab switch
    {
        TableTab { Changes.PendingCount: > 0 } => new(tab, CloseTabLoss.PendingChanges),
        TableTab { Designer.Draft.HasChanges: true } or NewTableTab { Designer.HasChanges: true } => new(tab, CloseTabLoss.TableDraft),
        TableTab when typedValue => new(tab, CloseTabLoss.TypedValue),
        // The text of a SQL or LINQ tab comes back with "Reopen closed tab" (WP-90, decision of the user 2026-12-03): asked
        // only for keys its editor has not reported yet (review WP-77), which reopening would not bring back.
        SqlTab or LinqTab when typedValue => new(tab, CloseTabLoss.EditorText),
        _ => null,
    };
}

/// <summary>
/// Which tabs a "close" from the tab's right-click menu or a shortcut takes, seen from one tab. Pinned tabs (WP-34) close only
/// by themselves (<see cref="This"/>).
/// </summary>
public enum TabCloseScope
{
    /// <summary>The tab itself.</summary>
    This,

    /// <summary>Every other tab of the workspace that is not pinned.</summary>
    Others,

    /// <summary>The tabs to the right of it that are not pinned.</summary>
    ToTheRight,

    /// <summary>Every tab of the workspace that is not pinned.</summary>
    All,
}

/// <summary>
/// Several tabs waiting to close, some of which would lose something (<see cref="Losing"/>): discard and close all, close
/// only the others (<see cref="Others"/>), or cancel.
/// </summary>
/// <param name="Target">The tab the menu or shortcut was used on; stays active if it stays open.</param>
public sealed record CloseTabsQuestion(WorkspaceTab Target, IReadOnlyList<WorkspaceTab> Tabs, IReadOnlyList<CloseTabQuestion> Losing)
{
    /// <summary>The tabs that close without losing anything.</summary>
    public IReadOnlyList<WorkspaceTab> Others => [.. Tabs.Where(t => Losing.All(q => q.Tab != t))];

    /// <summary>The tabs of <paramref name="tabs"/> (in order) that <paramref name="scope"/> takes, seen from <paramref name="target"/>.</summary>
    public static IReadOnlyList<WorkspaceTab> Select(IReadOnlyList<WorkspaceTab> tabs, WorkspaceTab target, TabCloseScope scope)
    {
        if (!tabs.Contains(target))
        {
            return [];
        }

        // The bar's commands take the tabs of the bar: one in a window of its own stays (WP-115).
        tabs = [.. tabs.Where(t => t.InBar || t == target)];

        return scope switch
        {
            TabCloseScope.This => [target],
            TabCloseScope.Others => [.. tabs.Where(t => t != target && !t.Pinned)],
            TabCloseScope.ToTheRight => [.. tabs.SkipWhile(t => t != target).Skip(1).Where(t => !t.Pinned)],
            _ => [.. tabs.Where(t => !t.Pinned)],
        };
    }
}
