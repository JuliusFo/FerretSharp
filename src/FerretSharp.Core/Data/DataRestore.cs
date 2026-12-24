using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>What <see cref="DataRestore.ReadAsync"/> found: the rows to set back, and how many are gone or too large.</summary>
/// <param name="Gone">
/// Rows of the diff that no longer are as the diff saw them: changed again since (also by a statement of this workspace), a
/// changed or added row deleted since, a deleted one there again. Left alone: setting them back would drop what the user never
/// saw (review 3.83.0 copy-export-restore, A4).
/// </param>
/// <param name="TooLarge">
/// Rows with a LOB longer than <see cref="LobLimits.MaxLoadLength"/> then or now: not read at all – the whole value would come
/// over the line twice (review of WP-78).
/// </param>
public sealed record RestoreRead(IReadOnlyList<RestoreRow> Rows, int Gone, int TooLarge = 0);

/// <summary>
/// Reads the rows of a data diff to set back (WP-78, ADR 0048) whole: the values at the start point <c>AS OF SCN</c> on the read
/// session (<paramref name="then"/>), the values now on the workspace's session (<paramref name="now"/>) – what the workspace
/// sees is what its pending UPDATE and DELETE check against when written. The diff itself read LOBs only as preview and length.
/// What happens to a row is decided by whether it was there then and is there now, not by the diff's status: with a filter a row
/// that only moved into it counts as added, and was deleted instead of set back (review 3.83.0 copy-export-restore, A2).
/// </summary>
public static class DataRestore
{
    /// <param name="compared">
    /// The rows as of the comparison (<see cref="TableDiff.ComparedScn"/>) if the diff compared those of a filter: a "deleted" row may
    /// only have left it, and what it held then the diff never showed. Null without a filter.
    /// </param>
    public static async Task<RestoreRead> ReadAsync(
        IDataAccess then, IDataAccess now, TableDetails table, IDataAccess? compared, IReadOnlyList<DiffRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(then);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(rows);
        // The diff read LOBs as preview and length: rows with one beyond what FerretSharp loads whole are left out unread.
        var tooLarge = rows.Count(TooLarge);
        rows = [.. rows.Where(r => !TooLarge(r))];
        var keyColumns = QueryBuilder.RowKeyOf(table) == RowKeyKind.PrimaryKey ? table.PrimaryKey.Select(table.IndexOf).ToList() : null;
        // Every key on both sides: an "added" row may have been there then, a "deleted" one may be there now.
        var keys = rows.Select(r => r.Key).ToList();
        var thenRows = await ByKeyAsync(then, table, keyColumns, keys, cancellationToken);
        var nowRows = await ByKeyAsync(now, table, keyColumns, keys, cancellationToken);

        var left = compared is null ? [] : rows.Where(r => r.Status == DiffStatus.Deleted && nowRows.ContainsKey(r.Key)).Select(r => r.Key).ToList();
        var leftRows = left.Count == 0 ? [] : await ByKeyAsync(compared!, table, keyColumns, left, cancellationToken);

        var result = new List<RestoreRow>();
        var gone = 0;
        foreach (var row in rows)
        {
            var before = thenRows.GetValueOrDefault(row.Key);
            var current = nowRows.GetValueOrDefault(row.Key);
            var asSeen = row.Status switch
            {
                // There now: it had only left the filter and is as it was then, or it was changed or inserted again since.
                DiffStatus.Deleted => before is not null
                    && (current is null || (leftRows.TryGetValue(row.Key, out var seen) && SameAsSeen(table, seen, current))),
                DiffStatus.Changed => before is not null && current is not null && SameAsSeen(table, row.Now, current),
                _ => current is not null && SameAsSeen(table, row.Now, current),
            };
            if (asSeen)
            {
                var status = before is null ? DiffStatus.Added : current is null ? DiffStatus.Deleted : DiffStatus.Changed;
                result.Add(new RestoreRow(status, before, current));
            }
            else
            {
                gone++;
            }
        }

        return new RestoreRead(result, gone, tooLarge);
    }

    /// <summary>The row still holds what the diff showed, in every column it compared (LOBs by preview and length, as it read them).</summary>
    private static bool SameAsSeen(TableDetails table, RowData? seen, RowData current) =>
        seen is null || Enumerable.Range(0, table.Columns.Count)
            .Where(i => QueryBuilder.ProjectionOf(table.Columns[i]) != Projection.NullMarker)
            .All(i => OracleTypeMapper.ValuesEqual(seen.Values[i], current.Values[i]));

    private static bool TooLarge(DiffRow row) =>
        new[] { row.Then, row.Now }.OfType<RowData>().SelectMany(r => r.Values).Any(v => v is LobValue { Length: > LobLimits.MaxLoadLength });

    private static async Task<Dictionary<RowKey, RowData>> ByKeyAsync(
        IDataAccess data, TableDetails table, IReadOnlyList<int>? keyColumns, IReadOnlyList<RowKey> keys, CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
        {
            return [];
        }

        IReadOnlyList<IReadOnlyList<object>> values = [.. keys.Select(KeyValues)];
        var read = await data.ReadByKeysAsync(table, keyColumns, values, wholeLobs: true, maxRows: null, cancellationToken);
        return read.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
    }

    private static IReadOnlyList<object> KeyValues(RowKey key) => key switch
    {
        RowKey.PrimaryKey primary => [.. primary.Values.Select(v => v ?? throw new InvalidOperationException("A primary key holds no NULL."))],
        RowKey.RowId rowId => [rowId.Value],
        _ => throw new InvalidOperationException("Rows of a diff have a key."),
    };
}
