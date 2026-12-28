using System.Globalization;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

// The data quality check (WP-43, ADR 0077).
public static partial class QueryBuilder
{
    /// <summary>
    /// The rows of <paramref name="relation"/> without a parent, by key: the key's columns, its rows, all rows and all keys found, the
    /// most frequent keys first. The same rows as the filter "has none" with every key column IS NOT NULL
    /// (<c>Builder.RelationCondition</c>); the totals come from the same scan as the examples.
    /// </summary>
    public static QuerySpec BuildOrphans(ForeignKeyInfo relation, int examples)
    {
        ArgumentNullException.ThrowIfNull(relation);
        var columns = relation.FromColumns.Select(c => $"{Alias}.{OracleIdentifier.Quote(c)}").ToList();
        var match = relation.ToColumns.Zip(columns).Select(p => $"r1.{OracleIdentifier.Quote(p.First)} = {p.Second}");
        var keys = string.Join(", ", columns);
        return new(
            $"""
            SELECT {keys}, COUNT(*), SUM(COUNT(*)) OVER (), COUNT(*) OVER ()
              FROM {OracleIdentifier.Qualify(relation.From.Owner, relation.From.Name)} {Alias}
             WHERE {string.Join(" AND ", columns.Select(c => c + " IS NOT NULL"))}
               AND NOT EXISTS (SELECT 1 FROM {OracleIdentifier.Qualify(relation.To.Owner, relation.To.Name)} r1 WHERE {string.Join(" AND ", match)})
             GROUP BY {keys}
             ORDER BY COUNT(*) DESC, {keys}
             FETCH FIRST {examples.ToString(CultureInfo.InvariantCulture)} ROWS ONLY
            """, []);
    }

    /// <summary>The different values of a column without NULL, in their order.</summary>
    public static QuerySpec BuildDistinct(TableRef table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        var name = $"{Alias}.{OracleIdentifier.Quote(column)}";
        return new(
            $"""
            SELECT DISTINCT {name}
              FROM {OracleIdentifier.Qualify(table.Owner, table.Name)} {Alias}
             WHERE {name} IS NOT NULL
             ORDER BY {name}
            """, []);
    }

    /// <summary>The highest value of several columns, a row each: its place in <paramref name="columns"/> and the value. With an index on the column Oracle reads one entry of it.</summary>
    public static QuerySpec BuildMaxima(string owner, IReadOnlyList<(string Table, string Column)> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentOutOfRangeException.ThrowIfZero(columns.Count);
        return new(string.Join("\nUNION ALL\n", columns.Select((c, i) =>
            $"SELECT {i.ToString(CultureInfo.InvariantCulture)} AS place, MAX({Alias}.{OracleIdentifier.Quote(c.Column)}) AS highest FROM {OracleIdentifier.Qualify(owner, c.Table)} {Alias}")), []);
    }
}
