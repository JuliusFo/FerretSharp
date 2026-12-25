using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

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

    /// <summary>The row is a filter over a path of relationships (WP-80); column, operator and values are not used then.</summary>
    public RelationRow? Relation { get; init; }

    public string? Error { get; set; }

    /// <summary>
    /// The values the row was made of, with the texts they gave: a jump, a link or an agent brings a value with blanks at its end
    /// or the list's separator inside, which typed text cannot say – the bar meant another filter than the grid read (deep review
    /// 3.83.0 read path, A12). They hold until the user changes the text or takes an operator that reads it otherwise
    /// (<see cref="Holds"/>).
    /// </summary>
    private (FilterOperator Op, string Value, string Value2, IReadOnlyList<string> Exact)? _origin;

    /// <summary>Takes the values picked in a list as they are: a member can be stored as a blank (deep review 3.84.0 clr-model, MD7).</summary>
    public void Pick(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Value = string.Join(ListSeparator + " ", values);
        _origin = values.Count > 0 ? (Op, Value, Value2, values) : null;
        Error = null;
    }

    public FilterCondition ToCondition() => Relation is { } relation ? FilterCondition.Over(relation.ToFilter(), Enabled) : new(Column, Op, _origin is { } origin && (origin.Value, origin.Value2) == (Value, Value2) && Holds(origin.Op, origin.Exact)
        ? origin.Exact
        : TypedValues(), Enabled) { Group = Group?.ToGroup() };

    /// <summary>
    /// The exact values are those of the operator now chosen, too: between =, ≠ and "in", where the typed text could differ from
    /// them only by the blanks at its ends – a picked member stored as a blank was gone after the change (code review of R21, 5).
    /// Text with a separator is read again: <c>A;B</c> is two values for "in".
    /// </summary>
    private bool Holds(FilterOperator op, IReadOnlyList<string> exact) =>
        op == Op || TakesSameValues(op) && TakesSameValues(Op) && (Op == FilterOperator.In || exact.Count == 1) && !exact.Any(v => v.Contains(ListSeparator, StringComparison.Ordinal));

    private static bool TakesSameValues(FilterOperator op) => op is FilterOperator.Equals or FilterOperator.NotEquals or FilterOperator.In;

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
        if (condition.Relation is { } relation)
        {
            // In a group or with another one inside (a file edited by hand) it comes switched off: it cannot filter as written (code
            // review WP-80, 10).
            var plain = condition.Group is null && relation.Conditions.All(c => c.Relation is null);
            return new FilterRow { Relation = RelationRow.From(relation), Enabled = condition.Enabled && plain };
        }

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

/// <summary>
/// A relation filter as edited (WP-80): "has" or "has no", the path, and the rows on the table at its end – a row set of its own,
/// with groups like the filter bar's.
/// </summary>
public sealed class RelationRow(IReadOnlyList<RelationFilterStep> steps)
{
    public RelationMatch Match { get; set; }

    /// <summary>The path; change it through <see cref="AddStep"/> and <see cref="RemoveLastStep"/>.</summary>
    public IReadOnlyList<RelationFilterStep> Steps { get; private set; } = steps;

    /// <summary>The conditions on the last table of the path.</summary>
    public FilterRowSet Filter { get; } = new();

    public bool CanAddStep => Steps.Count < RelationFilter.MaxSteps;

    /// <summary>One table further. The conditions were made for the table that was the last one: they go.</summary>
    public void AddStep(RelationFilterStep step)
    {
        if (CanAddStep)
        {
            Steps = [.. Steps, step];
            Filter.Clear();
        }
    }

    /// <summary>One table back; the first step stays (without it there is no filter to edit). The conditions go as in <see cref="AddStep"/>.</summary>
    public void RemoveLastStep()
    {
        if (Steps.Count > 1)
        {
            Steps = [.. Steps.Take(Steps.Count - 1)];
            Filter.Clear();
        }
    }

    public RelationFilter ToFilter() => new(Match, Steps, Filter.ToConditions());

    public static RelationRow From(RelationFilter filter)
    {
        var row = new RelationRow(filter.Steps) { Match = filter.Match };
        row.Filter.Set(filter.Conditions.Where(c => c.Relation is null));
        return row;
    }
}

/// <summary>
/// The rows and groups of a filter as edited: the filter bar's of a tab, or those of a relation filter in it (WP-80). Change them
/// through its methods, which keep the order.
/// </summary>
public sealed class FilterRowSet
{
    private static int s_lastKey;

    /// <summary>Tells the row sets shown in one filter bar apart: a dragged row is only dropped in its own.</summary>
    public string Key { get; } = "s" + Interlocked.Increment(ref s_lastKey).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Rows as edited (may be invalid or not yet applied): the rows without a group first, then the rows of each group in the
    /// order of <see cref="Groups"/>, then the relation filters – as the filter bar shows them, so the index of a row is that of its
    /// condition (errors).
    /// </summary>
    public List<FilterRow> Rows { get; } = [];

    /// <summary>The groups in their order (WP-50), also those without a row yet.</summary>
    public List<FilterRowGroup> Groups { get; } = [];

    /// <summary>The relation filters (WP-80), always combined by AND; none in the rows of a relation filter.</summary>
    public IEnumerable<FilterRow> Relations => Rows.Where(r => r.Relation is not null);

    /// <summary>
    /// The row added last by the user: its column picker takes the focus on its first render, the editor then clears this – a row
    /// moved into or out of a group is rendered anew and would open its picker again.
    /// </summary>
    public FilterRow? JustAdded { get; set; }

    /// <summary>The rows of a group, or those without one (not the relation filters).</summary>
    public IEnumerable<FilterRow> RowsOf(FilterRowGroup? group) => Rows.Where(r => r.Group == group && r.Relation is null);

    /// <summary>The rows as conditions (with their groups).</summary>
    public IReadOnlyList<FilterCondition> ToConditions() => Rows.Select(r => r.ToCondition()).ToList();

    /// <summary>
    /// Replaces the rows and groups (a preset, a link, a restored tab). The groups are numbered 1, 2, … anew: ids from outside can
    /// be anything (<see cref="FilterGroups.Normalize"/>).
    /// </summary>
    public void Set(IEnumerable<FilterCondition> filters)
    {
        Clear();
        var groups = new Dictionary<int, FilterRowGroup>();
        foreach (var filter in FilterGroups.Normalize(filters.ToList()))
        {
            FilterRowGroup? group = null;
            if (filter is { Relation: null, Group: { } g } && !groups.TryGetValue(g.Id, out group))
            {
                groups[g.Id] = group = new FilterRowGroup { Id = g.Id, Kind = g.Kind, Enabled = g.Enabled };
                Groups.Add(group);
            }

            Rows.Add(FilterRow.From(filter, group));
        }

        Order();
    }

    public void Clear()
    {
        Rows.Clear();
        Groups.Clear();
    }

    /// <summary>Adds a row at the end of a group, or of the rows without one.</summary>
    public void Add(FilterRow row, FilterRowGroup? group = null)
    {
        row.Group = row.Relation is null ? group : null;
        Rows.Add(row);
        Order();
    }

    public void Remove(FilterRow row) => Rows.Remove(row);

    /// <summary>A new, empty group at the end, with the smallest free id.</summary>
    public FilterRowGroup AddGroup(FilterGroupKind kind)
    {
        var group = new FilterRowGroup { Id = FilterGroups.FreeId(Groups.Select(g => g.Id).ToHashSet()), Kind = kind };
        Groups.Add(group);
        return group;
    }

    /// <summary>Moves a row to the end of a group, or out of its group (null); a row no longer in the bar stays out.</summary>
    public void Move(FilterRow row, FilterRowGroup? group)
    {
        if (Rows.Remove(row))
        {
            Add(row, group);
        }
    }

    /// <summary>
    /// Ends a group: its rows stay, without a group (decision of the user, WP-50). The rows of a disabled group come
    /// disabled: they filtered nothing before.
    /// </summary>
    public void Dissolve(FilterRowGroup group)
    {
        foreach (var row in RowsOf(group))
        {
            row.Group = null;
            row.Enabled &= group.Enabled;
        }

        Groups.Remove(group);
        Order();
    }

    /// <summary>Rows without a group first, then group by group, then the relation filters; a group only a row knows is added at the end.</summary>
    private void Order()
    {
        foreach (var group in Rows.Select(r => r.Group).OfType<FilterRowGroup>().Distinct().Where(g => !Groups.Contains(g)).ToList())
        {
            Groups.Add(group);
        }

        var ordered = RowsOf(null).Concat(Groups.SelectMany(RowsOf)).Concat(Relations).ToList();
        Rows.Clear();
        Rows.AddRange(ordered);
    }
}
