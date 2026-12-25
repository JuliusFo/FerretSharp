using System.Text.Json.Serialization;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

public enum FilterOperator
{
    Equals,
    NotEquals,
    Contains,
    StartsWith,
    EndsWith,
    Gt,
    Gte,
    Lt,
    Lte,
    Between,
    In,
    IsNull,
    IsNotNull,
}

/// <summary>
/// What a filter means where the grid's SQL (<see cref="QueryBuilder"/>) and the C# of <c>LinqFilter</c> must agree, decided
/// once (review 3.76.0 structure, A17; date ranges: <see cref="DateRange"/>).
/// </summary>
public static class FilterSemantics
{
    /// <summary>
    /// "Ends with" on CHAR/NCHAR compares without the blank padding: 'XAB  ' ends with AB (review 3.31.0, A32; 3.76.0 B4 –
    /// the C# had no <c>TrimEnd()</c>).
    /// </summary>
    public static bool TrimsPadding(FilterOperator op, ColumnInfo column) => op == FilterOperator.EndsWith && OracleTypes.IsFixedChar(column.DataType);
}

/// <summary>
/// One filter row of the filter bar. <paramref name="Values"/> holds the text as typed (German or ISO formats);
/// count by operator: 0 (IS [NOT] NULL), 2 (BETWEEN), n (IN), otherwise 1. Disabled rows are kept but ignored.
/// </summary>
public sealed record FilterCondition(string Column, FilterOperator Op, IReadOnlyList<string> Values, bool Enabled = true)
{
    /// <summary>Separates the values of an IN list in the filter bar; a comma would clash with German decimal commas.</summary>
    public const char ListSeparator = ';';

    /// <summary>
    /// The group the row belongs to (WP-50); null for a row combined with AND like before. Every row of a group carries
    /// the same group, so the list stays flat and each consumer (files, presets, links) takes the groups along.
    /// </summary>
    public FilterGroup? Group { get; init; }

    /// <summary>
    /// The entry is a filter over a path of relationships instead of a column (WP-80): <see cref="Column"/> and
    /// <see cref="Values"/> are empty then – a FerretSharp before WP-80 reads a row without a column and names the error, it never
    /// filters by something else. Always combined by AND, never in a <see cref="Group"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RelationFilter? Relation { get; init; }

    public static FilterCondition Of(string column, FilterOperator op, params string[] values) => new(column, op, values);

    /// <summary>The entry of a relation filter (WP-80).</summary>
    public static FilterCondition Over(RelationFilter relation, bool enabled = true) => new("", FilterOperator.IsNotNull, [], enabled) { Relation = relation };

    /// <summary>The same row: column, operator, values, switch and group (the record compares its value list by reference).</summary>
    public bool SameAs(FilterCondition other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Column == other.Column && Op == other.Op && Enabled == other.Enabled && Group == other.Group
               && Values.SequenceEqual(other.Values, StringComparer.Ordinal)
               && (Relation is { } relation ? other.Relation is { } also && relation.SameAs(also) : other.Relation is null);
    }

    /// <summary>
    /// Rows read from a file that may have been edited by hand (workspace, filter presets), repaired so nothing throws and no
    /// row is lost (code review WP-113): an entry that is null is left out; a missing column becomes empty and a value list or
    /// value set to null an empty one – the filter bar names the row's error and the user picks the column or value. An
    /// operator or group kind FerretSharp does not know has no meaning to keep: it becomes a known one (equals, any) and the
    /// row or group comes disabled, the way a preset brings a row for a missing column (<see cref="FilterPresets.Fit"/>).
    /// </summary>
    public static IReadOnlyList<FilterCondition> FromFile(IEnumerable<FilterCondition?>? rows) =>
        (rows ?? []).OfType<FilterCondition>().Select(Repaired).ToList();

    /// <summary>
    /// The conditions of a link or a detail pane from a file: they always apply, whatever group or switch the file gives them. Not
    /// whole if one had to be repaired or names no column – then nobody knows which rows the link meant, and it must end.
    /// </summary>
    internal static (IReadOnlyList<FilterCondition> Rows, bool Whole) FromFileOfLink(IEnumerable<FilterCondition?>? rows)
    {
        var given = rows?.ToList();
        var read = (given ?? []).OfType<FilterCondition>().Select(r => r with { Group = null, Enabled = true }).ToList();
        var repaired = FromFile(read); // an operator FerretSharp does not know comes disabled, and stays so
        
        // Nothing left of what the file listed, or no list at all: the link would read every row. An empty list is what a pane
        // without a row in focus writes.
        var lost = given is null || given.Count > 0 && read.Count == 0;
        return (repaired, !lost && repaired.Zip(read).All(p => ReferenceEquals(p.First, p.Second) && p.First.Column.Length > 0));
    }

    private static FilterCondition Repaired(FilterCondition row)
    {
        if (row.Relation is { } relation)
        {
            // In a group, or with another one inside: kept, so applying it names the error – taken apart it would filter otherwise
            // without a word (code review WP-80, 10).
            return RelationFilter.FromFile(relation) is { } read ? Over(read, row.Enabled) with { Group = row.Group } : new("", FilterOperator.IsNotNull, [], Enabled: false);
        }

        var knownOp = Enum.IsDefined(row.Op);
        var group = row.Group is { } g && !Enum.IsDefined(g.Kind) ? g with { Kind = FilterGroupKind.Any, Enabled = false } : row.Group;
        var valuesFit = row.Values is { } values && values.All(v => v is not null);
        return row.Column is not null && knownOp && valuesFit && ReferenceEquals(group, row.Group)
            ? row
            : row with
            {
                Column = row.Column ?? "",
                Op = knownOp ? row.Op : FilterOperator.Equals,
                Values = valuesFit ? row.Values : (row.Values ?? []).Select(v => v ?? "").ToList(),
                Enabled = row.Enabled && knownOp,
                Group = group,
            };
    }

    /// <summary>Two lists of the same rows in the same order (<see cref="SameAs"/>).</summary>
    public static bool Same(IReadOnlyList<FilterCondition> a, IReadOnlyList<FilterCondition> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Count == b.Count && a.Zip(b).All(pair => pair.First.SameAs(pair.Second));
    }
}

/// <summary>How the rows of a filter group combine (WP-50); groups combine with each other and the other rows by AND.</summary>
public enum FilterGroupKind
{
    /// <summary>At least one row applies: <c>(a OR b)</c>.</summary>
    Any,

    /// <summary>No row applies: <c>!(a || b)</c> as in C# – a row whose condition is unknown because of NULL counts as "does not apply".</summary>
    None,
}

/// <summary>A group of filter rows (WP-50). A disabled group is ignored as a whole; its rows keep their own switches.</summary>
/// <param name="Id">Tells the groups of one filter list apart; only unique within that list.</param>
public sealed record FilterGroup(int Id, FilterGroupKind Kind, bool Enabled = true);

/// <summary>
/// What a filter list means (WP-50): the rows without a group, each its own term, and the groups – all combined by AND.
/// A group's kind and switch come from its first row (a list read from outside may disagree), a group without an enabled
/// row filters nothing, like a disabled row.
/// </summary>
public static class FilterGroups
{
    /// <summary>One AND term: a row without a group, or a group with its enabled rows (indexes into the list).</summary>
    public sealed record Term(FilterGroup? Group, IReadOnlyList<int> Indexes);

    /// <summary>The groups of the list by id, as their first row has them.</summary>
    public static IReadOnlyDictionary<int, FilterGroup> Of(IReadOnlyList<FilterCondition> filters)
    {
        var groups = new Dictionary<int, FilterGroup>();
        foreach (var filter in filters)
        {
            if (filter.Group is { } group)
            {
                groups.TryAdd(group.Id, group);
            }
        }

        return groups;
    }

    /// <summary>Whether the row filters: it is enabled, and so is its group.</summary>
    public static bool IsActive(FilterCondition filter, IReadOnlyDictionary<int, FilterGroup> groups) =>
        filter.Enabled && (filter.Group is not { } group || groups.GetValueOrDefault(group.Id, group).Enabled);

    /// <summary>The rows that filter, in list order.</summary>
    public static IEnumerable<FilterCondition> Active(IReadOnlyList<FilterCondition> filters)
    {
        var groups = Of(filters);
        return filters.Where(f => IsActive(f, groups));
    }

    /// <summary>The AND terms of the list, in the order of their first row; groups without an active row are left out.</summary>
    public static IReadOnlyList<Term> Terms(IReadOnlyList<FilterCondition> filters)
    {
        var groups = Of(filters);
        var terms = new List<(FilterGroup? Group, List<int> Indexes)>();
        var byGroup = new Dictionary<int, List<int>>();
        for (var i = 0; i < filters.Count; i++)
        {
            var filter = filters[i];
            if (!IsActive(filter, groups))
            {
                continue;
            }

            if (filter.Group is not { } group)
            {
                terms.Add((null, [i]));
            }
            else if (byGroup.TryGetValue(group.Id, out var indexes))
            {
                indexes.Add(i);
            }
            else
            {
                byGroup[group.Id] = indexes = [i];
                terms.Add((groups[group.Id], indexes));
            }
        }

        return terms.Select(t => new Term(t.Group, t.Indexes)).ToList();
    }

    /// <summary>
    /// The list with its groups numbered 1, 2, … in the order of their first row, each row carrying its group as that
    /// row has it. Ids from outside (a file edited by hand, a link) can be anything up to <see cref="int.MaxValue"/>; a new
    /// group after such an id would overflow and join another group.
    /// </summary>
    public static IReadOnlyList<FilterCondition> Normalize(IReadOnlyList<FilterCondition> filters)
    {
        var groups = new Dictionary<int, FilterGroup>();
        return filters.Select(f =>
        {
            if (f.Group is not { } group)
            {
                return f;
            }

            if (!groups.TryGetValue(group.Id, out var normalized))
            {
                groups[group.Id] = normalized = group with { Id = groups.Count + 1 };
            }

            return f.Group == normalized ? f : f with { Group = normalized };
        }).ToList();
    }

    /// <summary>
    /// <paramref name="added"/> with new group ids, so its groups stay apart from those of <paramref name="existing"/>
    /// when both go into one list (a preset applied after the current rows).
    /// </summary>
    public static IReadOnlyList<FilterCondition> Renumber(IReadOnlyList<FilterCondition> existing, IReadOnlyList<FilterCondition> added)
    {
        var used = existing.Select(f => f.Group?.Id).OfType<int>().ToHashSet();
        var map = new Dictionary<int, FilterGroup>();
        return added.Select(f =>
        {
            if (f.Group is not { } group)
            {
                return f;
            }

            if (!map.TryGetValue(group.Id, out var renumbered))
            {
                map[group.Id] = renumbered = group with { Id = FreeId(used) };
            }

            return f with { Group = renumbered };
        }).ToList();
    }

    /// <summary>The smallest id from 1 up that is not in <paramref name="used"/>, now taken (never past an id from outside).</summary>
    public static int FreeId(ISet<int> used)
    {
        var id = 1;
        while (!used.Add(id))
        {
            id++;
        }

        return id;
    }
}

public sealed record SortSpec(string Column, bool Descending)
{
    /// <summary>
    /// Sort entries read from a file that may have been edited by hand: one that is null or names no column is left out (nothing to repair) – a
    /// link from the tab escaped the missing name and threw (code review WP-113).
    /// </summary>
    public static IReadOnlyList<SortSpec> FromFile(IEnumerable<SortSpec?>? sorts) =>
        (sorts ?? []).Where(s => !string.IsNullOrEmpty(s?.Column)).Select(s => s!).ToList();
}

/// <summary>Rows <paramref name="Offset"/> to <paramref name="Offset"/> + <paramref name="Limit"/> of a query.</summary>
public sealed record PageSpec(int Offset, int Limit)
{
    /// <summary>
    /// In a locked session: true starts a new snapshot, false stays in the one the session has – the first block read again
    /// while the others stay on screen (deep review 3.83.0 read path, A6). Null: a page from row 0 starts one.
    /// </summary>
    public bool? NewSnapshot { get; init; }
}

/// <summary>Operator rules per column category; values are read by <see cref="ValueInput"/>.</summary>
public static class FilterRules
{
    private static readonly FilterOperator[] Comparable =
    [
        FilterOperator.Equals, FilterOperator.NotEquals, FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt,
        FilterOperator.Lte, FilterOperator.Between, FilterOperator.In, FilterOperator.IsNull, FilterOperator.IsNotNull,
    ];

    private static readonly FilterOperator[] TextOperators =
    [
        FilterOperator.Contains, FilterOperator.Equals, FilterOperator.NotEquals, FilterOperator.StartsWith, FilterOperator.EndsWith,
        FilterOperator.In, FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte, FilterOperator.Between,
        FilterOperator.IsNull, FilterOperator.IsNotNull,
    ];

    private static readonly FilterOperator[] LobOperators =
        [FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.IsNull, FilterOperator.IsNotNull];

    private static readonly FilterOperator[] RawOperators =
        [FilterOperator.Equals, FilterOperator.NotEquals, FilterOperator.In, FilterOperator.IsNull, FilterOperator.IsNotNull];

    private static readonly FilterOperator[] NullOnly = [FilterOperator.IsNull, FilterOperator.IsNotNull];


    /// <summary>Operators offered for a column; the first one is the default for a new filter row.</summary>
    public static IReadOnlyList<FilterOperator> OperatorsFor(ColumnCategory category) => category switch
    {
        ColumnCategory.Text => TextOperators,
        ColumnCategory.Number or ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone => Comparable,
        ColumnCategory.Clob => LobOperators,
        ColumnCategory.Raw => RawOperators,
        _ => NullOnly,
    };

    private static readonly FilterOperator[] MemberOperators =
        [FilterOperator.Equals, FilterOperator.NotEquals, FilterOperator.In, FilterOperator.IsNull, FilterOperator.IsNotNull];

    /// <summary>
    /// The operators the filter bar offers for a column; for an enum column (<paramref name="members"/>) only those that
    /// compare members. The row's own operator always stays in the list, so the select shows what the row holds – also one
    /// the column's type does not take (a preset after a change of type, a repaired row, code review WP-113); applying it
    /// names the error.
    /// </summary>
    public static IReadOnlyList<FilterOperator> Offered(ColumnCategory category, bool members, FilterOperator? current)
    {
        var all = OperatorsFor(category);
        var offered = members ? MemberOperators.Where(all.Contains).ToList() : [.. all];
        if (current is { } op && !offered.Contains(op))
        {
            offered.Add(op);
        }

        return offered;
    }

    public static int ValueCount(FilterOperator op) => op switch
    {
        FilterOperator.IsNull or FilterOperator.IsNotNull => 0,
        FilterOperator.Between => 2,
        FilterOperator.In => -1, // one or more
        _ => 1,
    };

    /// <summary>
    /// The error when the row has fewer or more values than its operator takes, before anything reads <c>Values[0]</c> – a
    /// workspace edited by hand can bring a row with none (code review WP-113).
    /// </summary>
    public static string? CountProblem(FilterCondition filter)
    {
        var expected = ValueCount(filter.Op);
        var count = filter.Values.Count;
        return expected > 0 && count != expected || expected < 0 && count == 0
            ? expected == 2 ? QueryText.FilterTwoValuesNeeded : QueryText.FilterValueMissing
            : null;
    }

    /// <returns>A user-facing error, or null if the condition can be turned into SQL.</returns>
    public static string? Validate(ColumnInfo column, FilterCondition filter)
    {
        var category = ColumnCategories.Of(column);
        if (!OperatorsFor(category).Contains(filter.Op))
        {
            return TextFormat.Format(QueryText.FilterOperatorNotAvailable, column.DisplayType);
        }

        if (ValueCount(filter.Op) == 0)
        {
            return null;
        }

        if (CountProblem(filter) is { } count)
        {
            return count;
        }

        foreach (var value in filter.Values)
        {
            if (value.Length == 0)
            {
                return category == ColumnCategory.Text && filter.Op is FilterOperator.Equals or FilterOperator.NotEquals
                    ? TextFormat.Format(QueryText.FilterEmptyTextIsNull, OperatorLabels.Label(FilterOperator.IsNull))
                    : QueryText.FilterValueMissing;
            }

            var error = category switch
            {
                ColumnCategory.Number when !ValueInput.TryParseFilterNumber(column, value, out _) =>
                    TextFormat.Format(ValueInput.IsLongNumber(value) ? QueryText.NumberTooLongToFilter : QueryText.NotANumber, value),
                ColumnCategory.Date or ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone when !ValueInput.TryParseFilterDate(column, value, out _) =>
                    TextFormat.Format(QueryText.NotADate, value),
                ColumnCategory.Date when ValueInput.TryParseFilterDate(column, value, out var date) && date.Value.Ticks % TimeSpan.TicksPerSecond != 0 =>
                    TextFormat.Format(QueryText.DateHasNoFractions, value), // cut off by the bind, it found the whole second (deep review 3.83.0 read path, A20)
                ColumnCategory.Raw when !ValueInput.TryParseHex(value, out _) => TextFormat.Format(QueryText.NotAHexValue, value),
                _ => null,
            };
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }
}
