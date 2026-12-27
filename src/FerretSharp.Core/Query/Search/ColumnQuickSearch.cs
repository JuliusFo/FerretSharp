using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>A column the quick open box found (WP-88): its table or view and the column.</summary>
public sealed record ColumnHit(TableSummary Table, ColumnInfo Column);

/// <summary>
/// The column search of the quick open box (WP-88, decision of the user): a dot in the query searches columns. The part
/// before the first dot finds the tables by the rule of <see cref="ObjectSearch"/> (also by C# entity name), the part after
/// it the columns by the rule of <see cref="ColumnSearch"/> (also by C# property name). An empty part matches everything
/// on its side: <c>.ort</c> finds the columns with "ort" of every table, <c>kunde.</c> every column of the tables "kunde"
/// finds. Hits by column rank, then by table rank, then in list and schema order.
/// </summary>
public static class ColumnQuickSearch
{
    public const char Separator = '.';

    /// <summary>
    /// The query searches columns: it has a dot. A quoted object name may have one too (<c>"A.B"</c>): those
    /// <see cref="ObjectsNamed"/> finds besides the columns (review WP-88).
    /// </summary>
    public static bool IsColumnQuery(string? query) => (query ?? "").Contains(Separator, StringComparison.Ordinal);

    /// <summary>
    /// The objects whose name (<paramref name="name"/>: the shown one, a synonym's) contains the whole query, dot included,
    /// case ignored, in list order – the rare quoted name with a dot, which the column search would hide (review WP-88). Also those
    /// one of whose <c>OWNER.NAME</c> (<paramref name="qualified"/>: its own and those of its synonyms) begins with it: the app shows and
    /// copies names so (deep review 3.84.0 schema-objects, A21).
    /// </summary>
    public static IReadOnlyList<T> ObjectsNamed<T>(IEnumerable<T> objects, Func<T, string> name, Func<T, IEnumerable<string>> qualified, string? query)
    {
        var text = (query ?? "").Trim();
        return Split(text) is var (owner, rest) && owner.Length + rest.Length > 0
            ? [.. objects.Where(o => name(o).Contains(text, StringComparison.OrdinalIgnoreCase)
                || owner.Length > 0 && rest.Length > 0 && qualified(o).Any(q => q.StartsWith(text, StringComparison.OrdinalIgnoreCase)))]
            : [];
    }

    /// <summary>The query split at its first dot into table and column part, each trimmed; null without a dot.</summary>
    public static (string Table, string Column)? Split(string? query)
    {
        var text = query ?? "";
        var dot = text.IndexOf(Separator, StringComparison.Ordinal);
        return dot < 0 ? null : (text[..dot].Trim(), text[(dot + 1)..].Trim());
    }

    /// <summary>The matching columns, best first; none without a dot or with nothing typed on either side of it.</summary>
    /// <param name="entityName">The C# entity name of a table; null if it has none.</param>
    /// <param name="propertyName">The C# property name of a column of a table; null if it has none.</param>
    /// <param name="synonyms">Further synonyms of a table (<see cref="SchemaCache.OtherSynonymsOf(TableRef)"/>).</param>
    public static IReadOnlyList<ColumnHit> Find(
        IEnumerable<TableColumns> tables, string? query, Func<TableRef, string?>? entityName = null, Func<TableRef, string, string?>? propertyName = null,
        Func<TableRef, IEnumerable<SynonymInfo>>? synonyms = null)
    {
        if (Split(query) is not var (tablePart, columnPart) || tablePart.Length == 0 && columnPart.Length == 0)
        {
            return [];
        }

        var columnTerms = NameRank.Terms(columnPart);
        var hits = new List<(ColumnHit Hit, NameMatch Column, NameMatch Table, int Order)>();
        var order = 0;
        foreach (var (table, columns) in tables)
        {
            var tableRank = tablePart.Length == 0 ? NameMatch.Contains : ObjectSearch.Rank(table, tablePart, entityName?.Invoke(table.Ref), synonyms?.Invoke(table.Ref));
            if (tableRank is not { } tableMatch)
            {
                order += columns.Count;
                continue;
            }

            foreach (var column in columns)
            {
                var columnRank = columnTerms.Length == 0
                    ? NameMatch.Contains
                    : NameRank.Best(NameRank.Of(column.Name, columnTerms),
                        propertyName?.Invoke(table.Ref, column.Name) is { } property ? NameRank.OfClrName(property, columnTerms) : null);
                if (columnRank is { } columnMatch)
                {
                    hits.Add((new ColumnHit(table, column), columnMatch, tableMatch, order));
                }

                order++;
            }
        }

        return [.. hits.OrderBy(h => h.Column).ThenBy(h => h.Table).ThenBy(h => h.Order).Select(h => h.Hit)];
    }
}
