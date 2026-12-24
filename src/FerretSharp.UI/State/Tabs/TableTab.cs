using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components;
using FerretSharp.UI.Resources;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.State;

/// <summary>One editable row of the filter bar.</summary>
public sealed class FilterRow
{
    /// <summary>Separator for IN lists; a comma would clash with German decimal commas.</summary>
    public const char ListSeparator = FilterCondition.ListSeparator;

    public string Column { get; set; } = "";

    public FilterOperator Op { get; set; }

    public string Value { get; set; } = "";

    /// <summary>Upper bound for BETWEEN.</summary>
    public string Value2 { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>The group the row is in (WP-50); null for a row combined with AND.</summary>
    public FilterRowGroup? Group { get; set; }

    public string? Error { get; set; }

    /// <summary>
    /// The values the row was made of, with the texts they gave: a jump, a link or an agent brings a value with blanks at its end
    /// or the list's separator inside, which typed text cannot say – the bar meant another filter than the grid read (deep review
    /// 3.83.0 read path, A12). They hold until the user changes the text or the operator.
    /// </summary>
    private (FilterOperator Op, string Value, string Value2, IReadOnlyList<string> Exact)? _origin;

    public FilterCondition ToCondition() => new(Column, Op, _origin is { } origin && (origin.Op, origin.Value, origin.Value2) == (Op, Value, Value2)
        ? origin.Exact
        : TypedValues(), Enabled) { Group = Group?.ToGroup() };

    private IReadOnlyList<string> TypedValues() => FilterRules.ValueCount(Op) switch
    {
        0 => [],
        2 => [Value.Trim(), Value2.Trim()],
        -1 => Value.Split(ListSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        _ => [Value.Trim()],
    };

    /// <param name="group">The edited group the condition's group stands for; null for a row without one.</param>
    public static FilterRow From(FilterCondition condition, FilterRowGroup? group = null)
    {
        var row = new FilterRow
        {
            Column = condition.Column,
            Op = condition.Op,
            Enabled = condition.Enabled,
            Group = group,
            Value = condition.Op == FilterOperator.In
                ? string.Join(ListSeparator + " ", condition.Values)
                : condition.Values.ElementAtOrDefault(0) ?? "",
            Value2 = condition.Values.ElementAtOrDefault(1) ?? "",
        };
        if (FilterRules.CountProblem(condition) is null)
        {
            row._origin = (row.Op, row.Value, row.Value2, condition.Values); // else what is there is all there is to say
        }

        return row;
    }
}

/// <summary>A group of filter rows as edited in the filter bar (WP-50): OR or NOT, switched on or off as a whole.</summary>
public sealed class FilterRowGroup
{
    public int Id { get; init; }

    public FilterGroupKind Kind { get; set; }

    public bool Enabled { get; set; } = true;

    public FilterGroup ToGroup() => new(Id, Kind, Enabled);
}

/// <summary>An open table in the content area of a workspace.</summary>
public sealed class TableTab(Guid workspaceId, TableSummary table) : WorkspaceTab(workspaceId, "grid-"), IFormTab, ISynonymTab
{
    public TableSummary Table { get; } = table;

    public override string Caption => Table.DisplayName;

    internal override MarkupString Icon => TimeTravel is null ? Icons.For(Table.Kind) : Icons.TimeTravel;

    /// <summary>Ctrl+F only in the views that have something to find (TabView): elsewhere the palette says "not in this tab".</summary>
    public override bool Handles(TabCommand command) => command is TabCommand.ApplyFilters or TabCommand.Refresh
        || (command == TabCommand.FindColumn && Mode is TabMode.Data or TabMode.Structure or TabMode.Ddl);

    /// <summary>
    /// The table is gone from the browsed schema (review 3.40.0, A5). A table of another schema that no synonym reaches was
    /// opened by name (an FK jump, <see cref="FkTargets.SummaryOf"/>) and is never in the cache – its tab stays, as does a tab
    /// with pending or written changes: closing it lost them without a word. Its next load names the problem.
    /// </summary>
    public override bool IsVanished(SchemaCache schema) =>
        schema.Find(Table.Ref) is null
        && string.Equals(Table.Owner, schema.Owner, StringComparison.Ordinal)
        && Changes is not { PendingCount: > 0 } and not { FlushedCount: > 0 };

    public override (TableSummary? Table, PlSqlObjectSummary? Unit) ListedIn(SchemaCache schema) => (schema.Tables.FirstOrDefault(s => s.Ref == Table.Ref), null);

    /// <summary>
    /// The point the tab shows its table at (time travel, WP-78): read only, on the connection's read session, each statement
    /// <c>AS OF SCN</c> (<see cref="TabData"/>). Null for a tab of now; it never changes – another time is another tab.
    /// </summary>
    public TimeTravelState? TimeTravel { get; init; }

    /// <summary>
    /// Comparing the versions of this audit table took too long or failed: off for the tab while template and schema are the ones it
    /// failed with (<see cref="GridAuditChanges"/>); not saved.
    /// </summary>
    public (FerretSharp.Core.Audit.AuditTemplate? Template, DateTimeOffset? Schema)? AuditChangesOff { get; set; }

    /// <summary>The time travel point was checked against the database the connection reaches (<see cref="WorkspaceLifecycle.CheckTimeTravelAsync"/>); not saved.</summary>
    public bool PointChecked { get; set; }

    /// <summary>
    /// The tab is watched (WP-109): it reads on the connection's watch session (<see cref="TabData"/>), is read only and shows
    /// what changes every few seconds. Null while not watched; not saved.
    /// </summary>
    public TabWatch? Watch { get; private set; }

    /// <summary>Why the last watch ended by itself (time ran out, reading failed); null after the user stopped it or started another.</summary>
    public TabWatchEnd? WatchEnd { get; private set; }

    /// <summary>
    /// Why the tab cannot be watched; null if it can. Not a time travel tab or a detail pane (they show a fixed point or follow
    /// another tab), not without a row key (rows are compared by it), not with changes of its own (it would read only what is
    /// committed, decision of the user 2026-12-13: watched tabs are read only).
    /// </summary>
    public string? WatchUnavailable(TableDetails? details) =>
        TimeTravel is not null || IsDetail ? GridText.Watch_NotHere
        : details is not null && QueryBuilder.RowKeyOf(details) == RowKeyKind.None ? GridText.Watch_NoRowKey
        : Changes?.HasChanges == true ? GridText.Watch_HasChanges
        : null;

    /// <summary>Starts watching with <paramref name="interval"/>, holding the connection's watch session open meanwhile.</summary>
    internal void StartWatch(TimeSpan interval, DateTimeOffset now, Core.Connections.ReadSession reads)
    {
        Watch?.Dispose();
        Watch = new TabWatch(interval, now, reads.Hold());
        WatchEnd = null;
        DropEmptyTracker(); // at once, not when the grid follows: an edit arriving meanwhile is refused, not kept pending (review WP-109, 4)
    }

    /// <summary>Stops watching; <paramref name="end"/> says why if it ended by itself (null: the user stopped it).</summary>
    public void StopWatch(TabWatchEnd? end = null)
    {
        if (Watch is null)
        {
            return;
        }

        Watch.Dispose();
        Watch = null;
        WatchEnd = end;
    }

    /// <summary>The tab restored in place of a watched one says that the watch ended with its connection.</summary>
    internal void ShowWatchEnd(TabWatchEnd end) => WatchEnd = end;

    /// <summary>The footer's notice of an ended watch goes.</summary>
    public void DismissWatchEnd() => WatchEnd = null;

    /// <summary>
    /// The view shown. Another one than "Synonyms" gives up a drop the object menu asked for (<see cref="DropRequested"/>) –
    /// whichever way it is set: the view switch, the menu's chips, the explorer (review of WP-68).
    /// </summary>
    public TabMode Mode
    {
        get;
        set
        {
            field = TimeTravel is null ? value : TabMode.Data; // a time travel tab has its data view only (review of WP-78)
            ViewFallsBack = false;
            if (value != TabMode.Synonyms)
            {
                DropRequested = null;
            }
        }
    } = TabMode.Data;

    public SynonymInfo? DropRequested { get; set; }

    /// <summary>
    /// <see cref="Mode"/> is a view the tab may not be able to show – the setting's view for a new tab
    /// (<see cref="TableOpening"/>) or a link's –, not one the user picked here: it falls back to the data if it cannot show it
    /// ("Usage" without a linked C# project; a link built by hand could ask for it, fix/robustness). Setting the mode clears
    /// it. Not saved.
    /// </summary>
    public bool ViewFallsBack { get; private set; }

    /// <summary>Opens the tab on a view it shows only if it can, else on the data (<see cref="TableOpening.Shown"/>).</summary>
    public void UseViewOrData(TabMode mode)
    {
        Mode = mode;
        ViewFallsBack = true;
    }

    /// <summary>
    /// The rows wait for the user (setting "Load rows", <see cref="Core.Settings.RowLoadMode.OnRequest"/>): the grid shows
    /// none and the footer says so until "Load", F5, applying the filters or a sort asks for them. Not saved: a restored tab
    /// reads its rows (decision of the user).
    /// </summary>
    public bool RowsDeferred { get; set; }

    /// <summary>
    /// The grid asks for rows from <paramref name="startRow"/> in the order <paramref name="sorts"/>: true while they still
    /// wait for the user (<see cref="RowsDeferred"/>). Another order than the tab's is a click on a header – it asks for the
    /// rows, and its order arrives with the grid's request before the sort event (ui-grid.md) – and ends the wait like
    /// every request past the first row.
    /// </summary>
    public bool StillDeferred(int startRow, IReadOnlyList<SortSpec> sorts)
    {
        ArgumentNullException.ThrowIfNull(sorts);
        if (RowsDeferred && startRow == 0 && sorts.SequenceEqual(Sorts))
        {
            return true;
        }

        RowsDeferred = false;
        return false;
    }

    /// <summary>
    /// The data view was shown once: from then on the grid stays mounted beside the other views, also when the tab's view
    /// is mounted again (workspace or connection switch). A tab that opens on another view reads no rows until the data
    /// view is shown. Not saved: a restored tab starts on its saved view.
    /// </summary>
    public bool DataShown { get; set; }

    /// <summary>The query built in the relationship view (WP-69), saved with the tab; null if none was started.</summary>
    public Core.Relations.QueryDesignState? Design { get; set; }

    /// <summary>The table the relationship view shows the ways to (WP-74), saved with the tab; null for its neighbours.</summary>
    public TableRef? PathTarget { get; set; }

    /// <summary>Rough scroll position: first visible row, only if it was loaded.</summary>
    public int? FirstVisibleRow { get; set; }

    /// <summary>
    /// Rows as edited in the filter bar (may be invalid or not yet applied): the rows without a group first, then the
    /// rows of each group in the order of <see cref="FilterGroups"/> – as the filter bar shows them, so the index of a
    /// row is that of its condition (errors). Change them through the methods below, which keep that order.
    /// </summary>
    public List<FilterRow> FilterRows { get; } = [];

    /// <summary>The groups of the filter bar in their order (WP-50), also those without a row yet.</summary>
    public List<FilterRowGroup> FilterGroups { get; } = [];

    /// <summary>The rows of a group, or those without one.</summary>
    public IEnumerable<FilterRow> RowsOf(FilterRowGroup? group) => FilterRows.Where(r => r.Group == group);

    /// <summary>The filter rows as edited, as conditions (with their groups).</summary>
    public IReadOnlyList<FilterCondition> EditedFilters() => FilterRows.Select(r => r.ToCondition()).ToList();

    /// <summary>
    /// Replaces the rows and groups of the filter bar (a preset, a link, a restored tab). The groups are numbered 1, 2, …
    /// anew: ids from outside can be anything (<see cref="Core.Query.FilterGroups.Normalize"/>).
    /// </summary>
    public void SetFilterRows(IEnumerable<FilterCondition> filters)
    {
        FilterRows.Clear();
        FilterGroups.Clear();
        var groups = new Dictionary<int, FilterRowGroup>();
        foreach (var filter in Core.Query.FilterGroups.Normalize(filters.ToList()))
        {
            FilterRowGroup? group = null;
            if (filter.Group is { } g && !groups.TryGetValue(g.Id, out group))
            {
                groups[g.Id] = group = new FilterRowGroup { Id = g.Id, Kind = g.Kind, Enabled = g.Enabled };
                FilterGroups.Add(group);
            }

            FilterRows.Add(FilterRow.From(filter, group));
        }

        OrderFilterRows();
    }

    public void ClearFilterRows()
    {
        FilterRows.Clear();
        FilterGroups.Clear();
    }

    /// <summary>Adds a row at the end of a group, or of the rows without one.</summary>
    public void AddFilterRow(FilterRow row, FilterRowGroup? group = null)
    {
        row.Group = group;
        FilterRows.Add(row);
        OrderFilterRows();
    }

    public void RemoveFilterRow(FilterRow row) => FilterRows.Remove(row);

    /// <summary>
    /// Rows from the cell menu (WP-106), added like typed ones; several – marked values and NULL – in an OR group of their
    /// own. With <paramref name="orGroup"/> (Shift) they join the row the menu added last, as long as that is in the bar
    /// unchanged – also in the same group: into its OR group if that is switched on, or – if it stands alone – all into a new
    /// one ("= A", then Shift "= B" is A OR B). A typed row is never pulled into a group (decision of the user); without such
    /// a row the new ones start an OR group of their own, which the next Shift fills. "≠" and IS NOT NULL ignore Shift and
    /// are never joined (<see cref="CellFilters.Narrows"/>): in an OR group they let every row through (review WP-106).
    /// </summary>
    public void AddCellFilter(IReadOnlyList<FilterRow> rows, bool orGroup)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return;
        }

        FilterRowGroup? group = null;
        if (orGroup && rows.All(CellFilters.Narrows))
        {
            var last = _lastCellFilter is { Unchanged: true } added && FilterRows.Contains(added.Row) && CellFilters.Narrows(added.Row) ? added.Row : null;
            group = last?.Group is { Kind: FilterGroupKind.Any, Enabled: true } joined ? joined : AddFilterGroup(FilterGroupKind.Any);
            if (last is { Group: null })
            {
                MoveFilterRow(last, group);
            }
        }
        else if (rows.Count > 1)
        {
            group = AddFilterGroup(FilterGroupKind.Any);
        }

        foreach (var row in rows)
        {
            AddFilterRow(row, group);
        }

        _lastCellFilter = new AddedCellFilter(rows[^1]);
    }

    /// <summary>The row the cell menu added last, as added: Shift joins it only while the user has not changed it (not saved).</summary>
    private AddedCellFilter? _lastCellFilter;

    private sealed class AddedCellFilter(FilterRow row)
    {
        private readonly (string, FilterOperator, string, string, bool, FilterRowGroup?) _added = (row.Column, row.Op, row.Value, row.Value2, row.Enabled, row.Group);

        public FilterRow Row { get; } = row;

        /// <summary>Also still in the group it was added to: a row the user took out stays out (review WP-106).</summary>
        public bool Unchanged => _added == (Row.Column, Row.Op, Row.Value, Row.Value2, Row.Enabled, Row.Group);
    }

    /// <summary>A new, empty group at the end, with the smallest free id.</summary>
    public FilterRowGroup AddFilterGroup(FilterGroupKind kind)
    {
        var group = new FilterRowGroup { Id = Core.Query.FilterGroups.FreeId(FilterGroups.Select(g => g.Id).ToHashSet()), Kind = kind };
        FilterGroups.Add(group);
        return group;
    }

    /// <summary>Moves a row to the end of a group, or out of its group (null); a row no longer in the bar stays out.</summary>
    public void MoveFilterRow(FilterRow row, FilterRowGroup? group)
    {
        if (FilterRows.Remove(row))
        {
            AddFilterRow(row, group);
        }
    }

    /// <summary>
    /// Ends a group: its rows stay, without a group (decision of the user, WP-50). The rows of a disabled group come
    /// disabled: they filtered nothing before.
    /// </summary>
    public void DissolveFilterGroup(FilterRowGroup group)
    {
        foreach (var row in RowsOf(group))
        {
            row.Group = null;
            row.Enabled &= group.Enabled;
        }

        FilterGroups.Remove(group);
        OrderFilterRows();
    }

    /// <summary>Rows without a group first, then group by group; a group only a row knows is added at the end.</summary>
    private void OrderFilterRows()
    {
        foreach (var group in FilterRows.Select(r => r.Group).OfType<FilterRowGroup>().Distinct().Where(g => !FilterGroups.Contains(g)).ToList())
        {
            FilterGroups.Add(group);
        }

        var ordered = RowsOf(null).Concat(FilterGroups.SelectMany(RowsOf)).ToList();
        FilterRows.Clear();
        FilterRows.AddRange(ordered);
    }

    /// <summary>
    /// The filter rows the grid currently shows – unless a SQL condition is applied. In SQL mode they wait for the way back;
    /// what the grid reads is <see cref="ReadFilter"/>, and a link, LINQ, time travel and the data diff take its filter rows.
    /// </summary>
    public IReadOnlyList<FilterCondition> AppliedFilters { get; set; } = [];

    /// <summary>
    /// The tab filters by a condition written in SQL instead of its filter bar (WP-79); null for the filter bar. The filter
    /// rows and <see cref="AppliedFilters"/> stay meanwhile: going back finds them. Saved with the tab. Never set in a time travel
    /// tab (decision of the user).
    /// </summary>
    public SqlConditionState? SqlCondition { get; private set; }

    /// <summary>Why the condition was not applied or Oracle refused it (shown at the field); not saved.</summary>
    public string? ConditionError { get; set; }

    /// <summary>The tab filters by a SQL condition (WP-79).</summary>
    public bool SqlMode => SqlCondition is not null;

    /// <summary>
    /// A SQL condition filters the grid: its rows are not those of filter rows, so a link, time travel and the data diff cannot
    /// take them. An empty condition applied ("Clear") filters nothing (review of WP-79).
    /// </summary>
    public bool ConditionApplied => ReadFilter.IsSql;

    /// <summary>
    /// What the grid reads: the applied condition (an empty one: every row), or else the applied filter rows – in a linked
    /// tab (WP-113) followed by the link's conditions.
    /// </summary>
    public RowFilter ReadFilter => SqlCondition?.Applied switch
    {
        null => RowFilter.Of(ShownFilters),
        { } sql when sql.Trim().Length == 0 => RowFilter.None,
        { } sql => RowFilter.Where(sql),
    };

    /// <summary>
    /// Switches to SQL mode with <paramref name="origin"/> – the filter bar's filter as SQL, or empty. The grid keeps showing
    /// the filter rows until a condition is applied. Not in a time travel tab.
    /// </summary>
    public void StartCondition(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (TimeTravel is null && Link is null) // a linked tab filters by its rows (RowFilter is rows or SQL, WP-113)
        {
            SqlCondition = new SqlConditionState(origin, Origin: origin);
            ConditionError = null;
        }
    }

    /// <summary>The condition as edited; does nothing outside SQL mode.</summary>
    public void EditCondition(string text)
    {
        if (SqlCondition is { } condition && condition.Text != text)
        {
            SqlCondition = condition with { Text = text };
        }
    }

    /// <summary>
    /// Takes the edited condition as the one the grid shows; false with <see cref="ConditionError"/> if it cannot stand after
    /// WHERE (<see cref="WhereCondition.Problem"/>). An empty condition shows all rows.
    /// </summary>
    public bool ApplyCondition()
    {
        if (SqlCondition is not { } condition)
        {
            return false;
        }

        ConditionError = condition.Text.Trim().Length == 0 ? null : WhereCondition.Problem(condition.Text);
        if (ConditionError is not null)
        {
            return false;
        }

        SqlCondition = condition with { Applied = condition.Text };
        return true;
    }

    /// <summary>
    /// The filter as edited, for showing its statement ("SQL" in the filter bar): the condition being written if it can stand
    /// after WHERE, the filter rows if they are valid – otherwise what the grid shows.
    /// </summary>
    public RowFilter EditedFilter(TableDetails table)
    {
        if (SqlCondition is { } condition)
        {
            return condition.Text.Trim().Length == 0 ? RowFilter.None
                : WhereCondition.Problem(condition.Text) is null ? RowFilter.Where(condition.Text)
                : ReadFilter;
        }

        var edited = EditedFilters();
        return RowFilter.Of(WithLink(QueryBuilder.Validate(table, edited).Count == 0 ? edited : AppliedFilters));
    }

    /// <summary>The filter rows the grid shows, followed by the conditions of the link (WP-113) in a linked tab.</summary>
    public IReadOnlyList<FilterCondition> ShownFilters => WithLink(AppliedFilters);

    /// <summary><paramref name="filters"/> followed by the link's conditions – after them, so a row's index stays that of its error.</summary>
    public IReadOnlyList<FilterCondition> WithLink(IReadOnlyList<FilterCondition> filters) =>
        Link is { Filters.Count: > 0 } link ? [.. filters, .. link.Filters] : filters;

    /// <summary>
    /// The relationship the tab follows (WP-113): its rows are those of the focused row in the source tab. Null for a tab that
    /// filters by itself. Not saved here – <see cref="ToState"/> writes it with the source's index.
    /// </summary>
    public TabLink? Link { get; private set; }

    /// <summary>The link's conditions or hold changed, or the link ended: the tab's view shows it and reads anew once shown.</summary>
    public event Action? LinkChanged;

    /// <summary>
    /// Makes the tab follow <paramref name="link"/>. A linked tab is never a preview and has no SQL condition (a filter is
    /// rows or SQL, <see cref="RowFilter"/>).
    /// </summary>
    public void LinkTo(TabLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        Detach();
        Link = link;
        SqlCondition = null;
        ConditionError = null;
        _preview = null;
        link.Source.Focus.Moved += FollowLink;
        link.Source.Focus.Ended += Unlink;
    }

    /// <summary>Follows the source's focused row now (it moved, or the tab's own pending changes are gone); reports a change.</summary>
    public void FollowLink()
    {
        if (Link is not { } link)
        {
            return;
        }

        var shown = link.Filters;
        if (link.Follow(link.Source.Focus.Row, Changes is { PendingCount: > 0 }))
        {
            RowsStale |= !ReferenceEquals(shown, link.Filters);
            LinkChanged?.Invoke();
        }
    }

    /// <summary>
    /// The rows the grid shows are no longer those of <see cref="ReadFilter"/> (a linked tab followed its source while hidden):
    /// the view reads anew once the tab is shown. Not saved – a restored tab reads anyway.
    /// </summary>
    public bool RowsStale { get; set; }

    /// <summary>
    /// "Unlink", and the source leaving its workspace: the tab filters by itself from now on, the link's last conditions are
    /// its own filter rows – it shows the same rows, nothing is read.
    /// </summary>
    public void Unlink()
    {
        if (Link is not { } link)
        {
            return;
        }

        Detach();
        KeepFilters(link.Filters);
        LinkChanged?.Invoke();
    }

    /// <summary>Conditions of a link that ends or cannot come back become filter rows of the tab, after its own (edited and applied).</summary>
    public void KeepFilters(IReadOnlyList<FilterCondition> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        if (filters.Count > 0)
        {
            var edited = EditedFilters();
            AppliedFilters = [.. AppliedFilters, .. filters];
            SetFilterRows([.. edited, .. filters]);
        }
    }

    private void Detach()
    {
        if (Link is { } link)
        {
            link.Source.Focus.Moved -= FollowLink;
            link.Source.Focus.Ended -= Unlink;
            Link = null;
        }
    }

    /// <summary>A closed linked tab stops following its source, and so does its detail pane.</summary>
    public override void StopWork()
    {
        Detach();
        _detail?.End();
        StopWatch();
    }

    /// <summary>
    /// The tab is the one a detail pane shows (WP-114): not in the tab bar, read only – its grid never edits, and nothing
    /// links to it or opens a detail pane in it.
    /// </summary>
    public bool IsDetail { get; init; }

    private DetailPane? _detail;

    /// <summary>The read-only detail pane under the grid (WP-114); made on first use, never for a detail pane's own tab.</summary>
    public DetailPane? Detail => IsDetail ? null : _detail ??= new DetailPane(this);

    /// <summary>The tab has a detail pane with a relationship (open or closed) – the only kind worth saving.</summary>
    public bool HasDetail => _detail?.Tab is not null;

    /// <summary>Back to the filter bar: its rows and the filters they applied show again.</summary>
    public void EndCondition()
    {
        SqlCondition = null;
        ConditionError = null;
    }

    /// <summary>The SQL mode of another tab (a duplicate) or of a saved one; ignored in a time travel tab.</summary>
    public void UseCondition(SqlConditionState? condition)
    {
        SqlCondition = TimeTravel is null && Link is null ? condition : null;
        ConditionError = null;
    }

    /// <summary>The applied condition on one line, for the tab's title and the footer; null if none is applied.</summary>
    public string? ConditionSummary => SqlCondition?.Applied is { } sql && sql.Trim().Length > 0
        ? string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        : null;

    /// <summary>
    /// The filter rows as edited, if all enabled ones are valid for <paramref name="table"/>; null otherwise. Each row gets
    /// its error (or none), so the filter bar shows what is wrong – applying, saving and updating a preset all check so.
    /// </summary>
    public IReadOnlyList<FilterCondition>? ValidFilters(TableDetails table)
    {
        var conditions = EditedFilters();
        var errors = QueryBuilder.Validate(table, conditions);
        for (var i = 0; i < FilterRows.Count; i++)
        {
            FilterRows[i].Error = errors.GetValueOrDefault(i);
        }

        return errors.Count == 0 ? conditions : null;
    }

    public IReadOnlyList<SortSpec> Sorts { get; set; } = [];

    /// <summary>The filter preset last applied in full (WP-37); the filter bar shows it and whether the rows changed since.</summary>
    public Guid? Preset { get; set; }

    /// <summary>
    /// Filter rows and sort order came from a link (WP-37) and were made for the sender's version of the table: fitted to
    /// this one when its structure first arrives (<see cref="UseStructure"/>), like a preset – rows on missing columns come
    /// disabled, sorts the table cannot do go. Not saved: a restored tab was fitted already.
    /// </summary>
    public bool FitToStructure { get; set; }

    /// <summary>Columns the user pinned to the left, in pin order (without the always pinned primary key).</summary>
    public IReadOnlyList<string> PinnedColumns { get; set; } = [];

    /// <summary>
    /// The grid shows all <c>INVISIBLE</c> columns (WP-119, decision of the user: a switch per tab), not only those of
    /// <see cref="TableDetails.ShownByDefault"/>.
    /// </summary>
    public bool ShowInvisible { get; set; }

    /// <summary>What the tab knows of the rows its grid reads: number, end, count, snapshot. Not saved.</summary>
    public LoadedRows Loaded { get; } = new();

    /// <summary>
    /// Edits of this tab (v2); null while the table cannot be edited (read-only connection, view, no row key) or
    /// its structure is not loaded yet. Not saved with the workspace: uncommitted work is confirmed before leaving.
    /// </summary>
    public ChangeTracker? Changes { get; private set; }

    /// <summary>
    /// The tab's tracker for rows of <paramref name="details"/>: the one it has, or a new one with the gate of its workspace
    /// (review 3.76.0 structure, A6: the tracker refuses edits while the workspace writes; before, it was made at seven places,
    /// each its own way). Null if the tab holds a tracker for other columns – it addresses columns by position.
    /// </summary>
    public ChangeTracker? TrackerFor(TableDetails details, WriteGate gate)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (Changes is null)
        {
            return Changes = new ChangeTracker(details, gate);
        }

        return SameColumns(Changes.Table, details) ? Changes : null;
    }

    /// <summary>Editing switched off (locked again after commit or rollback): a tracker without changes goes, there is nothing to keep.</summary>
    public void DropEmptyTracker()
    {
        if (Changes is { HasChanges: false })
        {
            Changes = null;
        }
    }

    /// <summary>A tracker made for another version of the table addresses columns by position: only the same columns in the same order do.</summary>
    private static bool SameColumns(TableDetails tracked, TableDetails read) =>
        tracked.Columns.Select(c => c.Name).SequenceEqual(read.Columns.Select(c => c.Name), StringComparer.Ordinal);

    /// <summary>A row to focus once the grid has loaded it (change overview, WP-30); not saved.</summary>
    public RowChange? FocusRequest { get; set; }

    public string? Error { get; set; }

    /// <summary>The database error behind <see cref="Error"/>, for the details dialog; null for validation errors.</summary>
    public DatabaseException? Failure { get; set; }

    /// <summary>Filters the grid shows: the active filter rows, or one for an applied SQL condition.</summary>
    public int ActiveFilterCount => SqlCondition?.Applied is { } sql
        ? (sql.Trim().Length == 0 ? 0 : 1)
        : Core.Query.FilterGroups.Active(ShownFilters).Count();

    /// <summary>The tab this one was opened from by an FK jump ("Back"); it may have been closed since.</summary>
    public TableTab? Origin { get; set; }

    /// <summary>The tab the user came back from with "Back" ("Forward"); not saved.</summary>
    public TableTab? Forward { get; set; }

    /// <summary>
    /// Where "Back" leads: the origin tab if open or out of the bar on a place it comes back to (<see cref="PlaceOf"/>), or –
    /// if it was closed – the nearest open tab further back along the chain of jumps. Null if there is none.
    /// </summary>
    public TableTab? BackTarget(IReadOnlyCollection<WorkspaceTab> open) =>
        Origin is { } origin && PlaceOf(origin, open) is not null ? origin : OpenOrigin(open);

    /// <summary>
    /// <paramref name="other"/> is out of the tab bar because a preview jump replaced it on the place of this tab, directly or
    /// over several jumps (WP-90): "Back"/"Forward" and the trail put it back there. The tabs in between are out too.
    /// </summary>
    private bool Restorable(TableTab? other, IReadOnlyCollection<WorkspaceTab> open) =>
        other is not null && open.Contains(this) && !open.Contains(other) && (InLineage(this, other) || InLineage(other, this));

    /// <summary>Walking back from <paramref name="from"/> over replaced origins only, all out of the bar, reaches <paramref name="to"/>.</summary>
    private static bool InLineage(TableTab from, TableTab to)
    {
        var seen = new HashSet<TableTab> { from };
        for (var tab = from; tab.ReplacedOrigin && tab.Origin is { } origin && seen.Add(origin); tab = origin)
        {
            if (origin == to)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The nearest open tab back along the chain of jumps (closed and replaced ones skipped); null if there is none.</summary>
    private TableTab? OpenOrigin(IReadOnlyCollection<WorkspaceTab> open)
    {
        var seen = new HashSet<TableTab> { this };
        for (var tab = Origin; tab is not null && seen.Add(tab); tab = tab.Origin)
        {
            if (open.Contains(tab))
            {
                return tab;
            }
        }

        return null;
    }

    /// <summary>Where "Forward" leads: the tab the user went back from, if open or on a place it comes back to; the same rule as the trail.</summary>
    public TableTab? ForwardTarget(IReadOnlyCollection<WorkspaceTab> open) =>
        Forward is { } tab && PlaceOf(tab, open) is not null ? tab : null;

    /// <summary>
    /// The chain of FK jumps this tab is part of (WP-90, the trail above the grid): the tabs it came from, itself, and the way
    /// forward. A link can be shown if it is open or can be put back on this tab's place (<see cref="IsReachable"/>).
    /// Empty if the tab has neither origin nor way forward.
    /// </summary>
    public IReadOnlyList<TableTab> Trail()
    {
        var back = new List<TableTab>();
        var seen = new HashSet<TableTab> { this };
        for (var tab = Origin; tab is not null && seen.Add(tab); tab = tab.Origin)
        {
            back.Add(tab);
        }

        var forward = new List<TableTab>();
        for (var tab = Forward; tab is not null && seen.Add(tab); tab = tab.Forward)
        {
            forward.Add(tab);
        }

        if (back.Count == 0 && forward.Count == 0)
        {
            return [];
        }

        back.Reverse();
        return [.. back, this, .. forward];
    }

    /// <summary>A link of <see cref="Trail"/> leads somewhere: an open tab, or one that goes back on a place (<see cref="PlaceOf"/>).</summary>
    public bool IsReachable(TableTab link, IReadOnlyCollection<WorkspaceTab> open) =>
        link == this || PlaceOf(link, open) is not null;

    /// <summary>
    /// Where <paramref name="link"/> of <see cref="Trail"/> shows (WP-90): itself if open, else the open tab of the trail on
    /// whose place a preview jump replaced it – not only this tab's place (E2E: from A the trail A › P › Q, Q replaced P and
    /// came back, P open again, leads to Q on P's place). Null if it leads nowhere (closed).
    /// </summary>
    public TableTab? PlaceOf(TableTab link, IReadOnlyCollection<WorkspaceTab> open) =>
        open.Contains(link) ? link : Trail().FirstOrDefault(tab => tab.Restorable(link, open));

    /// <summary>
    /// What the tab looked like when an FK jump opened it as a preview (WP-90); null for a tab that stays. Not saved: after a
    /// restart every tab stays (decision of the user).
    /// </summary>
    private PreviewStart? _preview;

    private sealed record PreviewStart(IReadOnlyList<FilterCondition> Filters, IReadOnlyList<SortSpec> Sorts, TabMode Mode, string? Condition, bool ShowInvisible);

    /// <summary>
    /// A preview tab (WP-90, title in italics): the next FK jump out of it takes its place, as long as it was not touched –
    /// see <see cref="LeavePreviewIfTouched"/>.
    /// </summary>
    public bool IsPreview => _preview is not null;

    /// <summary>
    /// This tab took the place of its <see cref="Origin"/>, an untouched preview tab (WP-90): "Back" puts the origin back
    /// on that place instead of looking for it among the open tabs.
    /// </summary>
    public bool ReplacedOrigin { get; set; }

    /// <summary>Marks a tab just opened by an FK jump as a preview: what it shows now is what "untouched" means.</summary>
    public void StartPreview() => _preview = new PreviewStart(AppliedFilters, Sorts, Mode, SqlCondition?.Applied, ShowInvisible);

    /// <summary>The tab stays (double click on its title, pinned, Ctrl+click on the jump): no later jump replaces it.</summary>
    public void KeepOpen() => _preview = null;

    /// <summary>
    /// A preview tab the user touched stays from now on (decision of the user, 2026-12-03): a filter or SQL condition applied,
    /// the sort order or the view changed, a cell edited, the designer opened, pinned – and the invisible columns shown or hidden
    /// (decision of the user, WP-119). Scrolling and marking rows do not count.
    /// True if it just stopped being a preview.
    /// </summary>
    public bool LeavePreviewIfTouched()
    {
        if (_preview is not { } start)
        {
            return false;
        }

        var touched = Pinned
                      || !ReferenceEquals(AppliedFilters, start.Filters)
                      || !Sorts.SequenceEqual(start.Sorts)
                      || Mode != start.Mode
                      || ShowInvisible != start.ShowInvisible
                      || SqlCondition?.Applied != start.Condition
                      || Changes is { HasChanges: true }
                      || Designer is not null;
        if (touched)
        {
            _preview = null;
        }

        return touched;
    }

    /// <summary>"Leere ausblenden" in the form, per tab (decision of the user).</summary>
    public bool FormHideEmpty { get; set; }

    /// <summary>
    /// Indexes and column statistics the column inspector read for the table (WP-92): once per tab, again by its reload
    /// button; not saved.
    /// </summary>
    public ColumnInspectorData? Inspection { get; set; }

    /// <summary>The table's structure once the tab has loaded it (for labels outside the tab, e.g. its header).</summary>
    public TableDetails? Details { get; set; }

    /// <summary>
    /// Counts up when the table's structure changed in the database (WP-22: DDL, "Schema neu laden"): the tab's view is
    /// keyed on it and builds grid, form and detail views again from the new structure.
    /// </summary>
    public int StructureVersion { get; set; }

    /// <summary>
    /// The structure changed in the database while uncommitted changes held the tab to the old one: commit or rollback
    /// rebuilds it (<see cref="WorkspaceEditing"/>). Not saved.
    /// </summary>
    public bool StructureStale { get; set; }

    /// <summary>
    /// A stale tab whose changes are gone – committed, rolled back, or discarded, undone, reverted (review 3.31.0, A30) –
    /// starts over with the new structure. True if it did.
    /// </summary>
    public bool DropStaleStructure()
    {
        if (!StructureStale || Changes is { HasChanges: true })
        {
            return false;
        }

        StructureStale = false;
        Changes = null; // the grid makes a tracker for the new structure
        StructureVersion++;
        return true;
    }

    /// <summary>
    /// The structure the tab's views work with, given the one just loaded (R4a): uncommitted changes address columns by
    /// position, so while there are any the tab keeps the structure they were made against. A tracker without changes made
    /// for another structure goes – the grid makes a new one.
    /// </summary>
    public TableDetails UseStructure(TableDetails loaded) => UseStructure(loaded, out _);

    /// <inheritdoc cref="UseStructure(TableDetails)"/>
    /// <param name="missing">Columns a link's filters and sorts name that the table does not have (deep review 3.83.0 read path, A28).</param>
    public TableDetails UseStructure(TableDetails loaded, out IReadOnlyList<string> missing)
    {
        missing = [];
        if (Changes is { } changes && !ReferenceEquals(changes.Table, loaded))
        {
            if (changes.HasChanges)
            {
                return Details = changes.Table;
            }

            Changes = null;
        }

        StructureStale = false;
        Inspection = null; // indexes and statistics of the old structure (review WP-92: an index made in the designer stayed unknown)
        if (FitToStructure)
        {
            FitToStructure = false;
            var fitted = FilterPresets.Fit(loaded, AppliedFilters, Sorts);
            missing = fitted.MissingColumns;
            AppliedFilters = fitted.Filters;
            Sorts = fitted.Sorts ?? [];
            SetFilterRows(fitted.Filters);
        }

        return Details = loaded;
    }

    /// <summary>
    /// The open edit mode of the "Columns" view (WP-23): its draft and the failure of the last run. Kept here because DDL
    /// that changed the structure rebuilds the tab's views – the draft then reopens with what did not run yet. Not saved.
    /// </summary>
    public DesignerSession? Designer { get; set; }

    /// <summary>
    /// Another view asked for the edit mode at one of its tabs ("Edit" in the "Constraints" view): the "Columns" view opens
    /// it there and clears the request.
    /// </summary>
    public DesignerSection? OpenDesignerAt { get; set; }

    /// <summary>
    /// The quick open box asked for a column (WP-88): the grid scrolls to it once it is created, like the column jump
    /// (Ctrl+F), and clears the request. A column the table no longer has is dropped silently.
    /// </summary>
    public string? JumpToColumn { get; set; }

    /// <summary>
    /// The "Columns" view opens "Entity from table" once it shows (the report's "Create entity", WP-72) and clears the request.
    /// </summary>
    public bool OpenEntityCode { get; set; }

    /// <summary>
    /// A designer change that ran and touches the C# model (WP-41): the "Columns" view offers it for the project until it is
    /// written or put away. Kept here because the DDL rebuilt the tab's views. Not saved.
    /// </summary>
    public CodeChangeRequest? CodeChange { get; set; }

    /// <summary>
    /// A designer change that ran in one go (WP-105): the "Columns" view offers to bring it to other connections until that
    /// change ran on another connection or the offer is put away. Kept here because the DDL rebuilt the tab's views. Not saved.
    /// Several runs are several offers: the second put the first away, and that change never came anywhere (review 3.83.0
    /// table-design, A19).
    /// </summary>
    public IReadOnlyList<RolloutOffer> Rollouts { get; private set; } = [];

    /// <summary>One more change for other connections, after those not taken yet; null (none to offer) leaves them.</summary>
    public void Offer(RolloutOffer? offer) => Rollouts = offer is null ? Rollouts : [.. Rollouts, offer];

    /// <summary>The offer is taken or put away.</summary>
    public void Withdraw(RolloutOffer offer) => Rollouts = [.. Rollouts.Where(o => !ReferenceEquals(o, offer))];

    /// <summary>
    /// The draft of a new index in the "Indexes" view (WP-23): kept here like <see cref="Designer"/> – the view is built again
    /// when the structure changes, and closing the tab asks about it (review 3.83.0 table-design, A36). Not saved.
    /// </summary>
    public IndexDraftEditor? IndexDraft { get; set; }

    private readonly List<ForeignKeyInfo> _designerForeignKeys = [];

    /// <summary>
    /// A relationship of the C# model to add as a foreign key ("Create constraint" in the "Constraints" view), with
    /// <see cref="OpenDesignerAt"/>: an open edit mode takes it at once, one that opens or still loads once it has loaded –
    /// several asked for meanwhile all arrive (code review of the model constraints: the last one won).
    /// </summary>
    public void RequestForeignKey(ForeignKeyInfo relation) => _designerForeignKeys.Add(relation);

    /// <summary>The relationships asked for and not taken yet (<see cref="RequestForeignKey"/>); taken, they are gone.</summary>
    public IReadOnlyList<ForeignKeyInfo> TakeForeignKeys()
    {
        var taken = _designerForeignKeys.ToList();
        _designerForeignKeys.Clear();
        return taken;
    }

    /// <summary>
    /// Short form of the active filters ("KUNDE_ID = 4711"), to tell several tabs of one table apart. With a C# model
    /// enum and bool values read as their members ("KUNDENART = Gewerbe").
    /// </summary>
    public string? FilterSummary(int maxLength = 40, TablePresentation? presentation = null)
    {
        var text = string.Join(", ", FilterTexts(presentation));
        return text.Length == 0 ? null : text.Length <= maxLength ? text : text[..(maxLength - 1)].TrimEnd() + "…";
    }

    /// <summary>The active filters, one text each; a group (WP-50) as one: <c>(A | B)</c>, <c>¬(A | B)</c>.</summary>
    public IEnumerable<string> FilterTexts(TablePresentation? presentation = null)
    {
        if (SqlCondition?.Applied is not null)
        {
            if (ConditionSummary is { } condition)
            {
                yield return condition;
            }

            yield break;
        }

        var filters = ShownFilters;
        foreach (var term in Core.Query.FilterGroups.Terms(filters))
        {
            var texts = term.Indexes.Select(i => Text(filters[i])).ToList();
            yield return term.Group switch
            {
                null => texts[0],
                { Kind: FilterGroupKind.None } => $"¬({string.Join(" | ", texts)})",
                _ when texts.Count == 1 => texts[0],
                _ => $"({string.Join(" | ", texts)})",
            };
        }

        string Text(FilterCondition f) => FilterText.Row(f, presentation);
    }

    /// <param name="workspaceTabs">The tabs of the workspace in order, to save the origin and a link's source as an index.</param>
    public override TabState ToState(IReadOnlyList<WorkspaceTab> workspaceTabs)
    {
        // A link whose source is not among the tabs (cannot happen: leaving ends it) is saved as the filter rows it gives.
        var source = Link is { } link ? IndexOf(workspaceTabs, link.Source) : -1;
        var (edited, applied) = Link is not null && source < 0 ? (WithLink(EditedFilters()), ShownFilters) : (EditedFilters(), AppliedFilters);
        return new TabState(Table.Ref, Mode, edited, applied, Sorts, FirstVisibleRow)
        {
            Link = Link is { } kept && source >= 0
                ? new TabLinkState(source, kept.Relation.ForeignKey, kept.Relation.Direction, kept.Filters, kept.ResultSource)
                : null,
            PinnedColumns = PinnedColumns,
            ShowInvisible = ShowInvisible,
            Preset = Preset,
            OriginTab = OpenOrigin(workspaceTabs) is { } origin ? IndexOf(workspaceTabs, origin) : null,
            Form = FormTabs.Save(this),
            Design = Design,
            PathTarget = PathTarget,
            TimeTravel = TimeTravel,
            SqlCondition = SqlCondition,
            Detail = _detail?.ToState(),
        };
    }

    private static int IndexOf(IReadOnlyList<WorkspaceTab> tabs, WorkspaceTab tab)
    {
        for (var i = 0; i < tabs.Count; i++)
        {
            if (tabs[i] == tab)
            {
                return i;
            }
        }

        return -1;
    }

    public static TableTab Restore(Guid workspaceId, TableSummary table, TabState state)
    {
        var tab = new TableTab(workspaceId, table)
        {
            TimeTravel = state.TimeTravel, // before the mode: a time travel tab keeps its data view
            Mode = state.Mode,
            AppliedFilters = state.AppliedFilters,
            Sorts = state.Sorts,
            FirstVisibleRow = state.FirstVisibleRow,
            PinnedColumns = state.PinnedColumns,
            ShowInvisible = state.ShowInvisible,
            Preset = state.Preset,
            Design = state.Design,
            PathTarget = state.PathTarget,
        }.WithForm(state.Form);
        tab.SetFilterRows(state.FilterRows);
        tab.UseCondition(state.SqlCondition);
        return tab;
    }
}
