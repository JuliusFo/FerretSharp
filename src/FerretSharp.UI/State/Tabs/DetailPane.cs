using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>
/// The read-only detail pane under the grid of a table tab (WP-114): the rows of a related table for the tab's focused row,
/// along one relationship. It is a linked tab (WP-113) that is not in the tab bar – <see cref="Tab"/> follows <see cref="Host"/>
/// through the same <see cref="TabLink"/>, its filter and reading are a table tab's. It never edits (the grid is read only);
/// "Open as tab" makes a linked tab of it. Kept while closed, so it opens again on the same relationship. Used from the UI
/// thread only.
/// </summary>
public sealed class DetailPane(TableTab host)
{
    public TableTab Host { get; } = host;

    /// <summary>The tab the pane shows (its table, filter, sort order, rows); null until a relationship is chosen.</summary>
    public TableTab? Tab { get; private set; }

    /// <summary>The relationship the pane follows; null until one is chosen.</summary>
    public FkLink? Relation => Tab?.Link?.Relation;

    public bool Open { get; private set; }

    /// <summary>The pane's height in pixels; null for the stylesheet's default.</summary>
    public int? Height { get; set; }

    /// <summary>
    /// The pane's filter bar is unfolded (`feat/detail-pane-filters`): folded, the head only counts the pane's own filters. Not
    /// saved – a pane comes back folded.
    /// </summary>
    public bool FiltersShown { get; set; }

    /// <summary>The pane's own active filters, without the relationship's conditions (the count beside "Filter" in its head).</summary>
    public int OwnFilterCount => Tab is { } tab ? Core.Query.FilterGroups.Active(tab.AppliedFilters).Count() : 0;

    /// <summary>The pane opened, closed or follows another relationship: the tab's view draws it anew.</summary>
    public event Action? Changed;

    /// <summary>
    /// Shows the rows of <paramref name="table"/> along <paramref name="relation"/>, starting with <paramref name="filters"/>
    /// (a jump's, or those saved), and opens the pane. A pane that showed another relationship lets go of it, its own filters
    /// with it (they were made for another table); one that showed the same keeps its own filters (`feat/detail-pane-filters`).
    /// <paramref name="confirmed"/>: false for a relationship of the C# model restored before the model is loaded (it waits,
    /// <see cref="TabLink.Confirmed"/>).
    /// </summary>
    public void Show(TableSummary table, FkLink relation, IReadOnlyList<FilterCondition> filters, IReadOnlyList<SortSpec>? sorts = null, bool confirmed = true,
        bool open = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(relation);
        ArgumentNullException.ThrowIfNull(filters);
        var same = Tab is { Link: { } before } previous && before.Relation.Direction == relation.Direction && before.Relation.Is(relation.ForeignKey)
            ? previous
            : null;
        Tab?.StopWork();
        Host.KeepOpen(); // a preview would give way to the next jump, the pane with it (review WP-114)
        var tab = new TableTab(Host.WorkspaceId, table)
        {
            TimeTravel = Host.TimeTravel, PointChecked = Host.PointChecked, Sorts = sorts ?? [], IsDetail = true,
        };
        if (same is not null)
        {
            tab.AppliedFilters = same.AppliedFilters;
            tab.SetFilterRows(same.EditedFilters());
        }

        tab.LinkTo(new TabLink(Host, relation, null, filters, confirmed));
        tab.FollowLink(); // the host's focused row, if its grid reported one: the jump was from there anyway
        tab.RowsStale = false; // a new pane's grid reads its rows when it shows
        Tab = tab;
        Open = open;
        Changed?.Invoke();
    }

    /// <summary>Opens or closes the pane; it keeps its relationship (closed, it reads nothing).</summary>
    public void SetOpen(bool open)
    {
        if (Open != open)
        {
            Open = open;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The pane's rows have to be read again after <paramref name="command"/> for <paramref name="tab"/> (review WP-114): its
    /// tab is not in the tab bar, so no reload of the workspace's table tabs reaches it on its own. F5 or "Reload" of the host;
    /// a reload after writing, commit or rollback of the host or of a tab of the same table in the same workspace – not in a
    /// time travel, which shows a fixed point.
    /// </summary>
    public bool ReloadsOn(WorkspaceTab tab, TabCommand command) => Tab is { } shown && command switch
    {
        TabCommand.Refresh => ReferenceEquals(tab, Host),
        TabCommand.Reload or TabCommand.ReloadAfterTyping => shown.TimeTravel is null
                             && (ReferenceEquals(tab, Host) || tab is TableTab { IsDetail: false } other && other.WorkspaceId == Host.WorkspaceId && other.Table.Ref == shown.Table.Ref),
        _ => false,
    };

    /// <summary>The relationship of the C# model is loaded now (<see cref="ShellState.ConfirmLinks"/>): the pane follows from here on.</summary>
    internal void Confirm(FkLink relation)
    {
        if (Tab?.Link is { Confirmed: false } link)
        {
            link.Confirm(relation);
            Tab.FollowLink();
        }
    }

    /// <summary>The relationship is gone (the C# model no longer has it): the pane offers the choice again.</summary>
    internal void Drop()
    {
        Tab?.StopWork();
        Tab = null;
        Changed?.Invoke();
    }

    /// <summary>The host tab is closed: the pane stops following.</summary>
    internal void End() => Tab?.StopWork();

    /// <summary>The pane's own filters of a saved pane again: the rows as edited, and those the grid reads.</summary>
    internal void UseOwnFilters(IReadOnlyList<FilterCondition> rows, IReadOnlyList<FilterCondition> applied)
    {
        if (Tab is { } tab)
        {
            tab.AppliedFilters = applied;
            tab.SetFilterRows(rows);
        }
    }

    /// <summary>The pane for the file; null without a relationship (nothing to show again).</summary>
    public DetailPaneState? ToState() => Tab is { Link: { } link } tab
        ? new DetailPaneState(link.Relation.ForeignKey, link.Relation.Direction, link.Filters, tab.Sorts, Open, Height)
        {
            FilterRows = tab.EditedFilters(), AppliedFilters = tab.AppliedFilters,
        }
        : null;

    /// <summary>
    /// The relationships the pane can follow from rows of <paramref name="table"/>: those it references (with an audit table's,
    /// <see cref="SchemaCache.LinksOf"/>), then those that reference it – the FK jumps of a row, without jumps into base tables.
    /// </summary>
    public static IReadOnlyList<FkLink> Choices(SchemaCache schema, TableRef table)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return
        [
            .. schema.LinksOf(table).Select(fk => new FkLink(fk, JumpDirection.Outgoing)),
            .. schema.IncomingOf(table).Select(fk => new FkLink(fk, JumpDirection.Incoming)),
        ];
    }
}
