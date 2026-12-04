namespace FerretSharp.UI.State;

/// <summary>Tabs agents open (WP-99 M3): where they go and how many there are.</summary>
public sealed partial class ShellState
{
    /// <summary>Tabs opened by agents that are open now, over all connections (<see cref="WorkspaceTab.FromAgent"/>).</summary>
    public int AgentTabCount => _workspaces.Sum(w => w.Tabs.Count(t => t.FromAgent));

    /// <summary>
    /// A tab of an agent after the active one of <paramref name="workspace"/> – whichever connection is shown, without switching
    /// the page and without taking the active tab: the user may be typing there (E2E WP-99 M3; proposal, not confirmed). They
    /// are told (<see cref="Notify"/>) and look when they want to. Only a workspace without an active tab shows it at once.
    /// </summary>
    public T OpenForAgent<T>(WorkspaceTabs workspace, T tab) where T : WorkspaceTab
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var index = workspace.ActiveTab is { } active ? workspace.Tabs.IndexOf(active) + 1 : workspace.Tabs.Count;
        Set(() =>
        {
            workspace.Tabs.Insert(Math.Max(index, workspace.PinnedCount), tab); // never among the pinned tabs (WP-34)
            workspace.ActiveTab ??= tab;
        });
        return tab;
    }
}
