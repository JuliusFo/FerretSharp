using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>The filter rows of a tab that shows what the check counted (WP-43).</summary>
public static class QualityFilters
{
    /// <summary>
    /// The rows without a parent: "has none" over the relationship (WP-80), and every key column IS NOT NULL – a key with a NULL
    /// counts as "has none" there but references nothing.
    /// </summary>
    public static IReadOnlyList<FilterCondition> Orphans(ForeignKeyInfo relation)
    {
        ArgumentNullException.ThrowIfNull(relation);
        var none = new RelationFilter(RelationMatch.HasNone, [RelationFilterStep.Of(relation, toChild: false, relation.From)], []);
        return [.. relation.FromColumns.Select(c => new FilterCondition(c, FilterOperator.IsNotNull, [])), FilterCondition.Over(none)];
    }

    /// <summary>The rows with one of the values the enum does not know.</summary>
    public static IReadOnlyList<FilterCondition> Values(string column, IReadOnlyList<string> values) =>
        [new(column, FilterOperator.In, [.. values.Take(QueryBuilder.MaxInListSize)])];
}
