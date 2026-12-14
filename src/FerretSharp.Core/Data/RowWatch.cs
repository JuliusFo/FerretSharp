namespace FerretSharp.Core.Data;

/// <summary>
/// What changed in the rows a watched tab shows (WP-109): each round reads the rows around the visible ones again and compares
/// them by their key with the rows the grid holds at the same positions. Same keys in the same order: only values changed, the
/// grid redraws those cells in place. Anything else – rows inserted, gone, moved by the sort order – the grid reloads.
/// "New" is a key the tab has not seen since the watch began (neither in a round nor in a block the grid loaded); "gone" is a
/// visible row whose key the round no longer read anywhere. Counted since the watch began. Not thread-safe: one round at a time.
/// </summary>
public sealed class RowWatch
{
    private readonly HashSet<RowKey> _seen = [];
    private readonly HashSet<RowKey> _new = [];

    /// <summary>Rows that appeared since the watch began.</summary>
    public int NewRows => _new.Count;

    /// <summary>Visible rows that disappeared since the watch began (deleted, or left the filter).</summary>
    public int GoneRows { get; private set; }

    /// <summary>Cells whose value changed since the watch began, each change counted.</summary>
    public int ChangedCells { get; private set; }

    /// <summary>Rows the tab shows anyway (the blocks the grid loaded): not new when a round reads them.</summary>
    public void Saw(IEnumerable<RowData> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            if (row.Key is not RowKey.None)
            {
                _seen.Add(row.Key);
            }
        }
    }

    /// <summary>Whether the row appeared since the watch began (the grid marks it).</summary>
    public bool IsNew(RowKey key) => _new.Contains(key);

    /// <summary>
    /// Compares one round. <paramref name="before"/>: the rows the grid holds at the positions read, null where it holds none;
    /// <paramref name="after"/>: the rows read now from the same first position (fewer at the end of the table).
    /// </summary>
    /// <param name="visible">The positions within <paramref name="before"/> the user sees: only their disappearance counts.</param>
    /// <param name="heldEnd">
    /// The number of rows the grid holds if it holds all of them (all loaded), counted from the read's first position; null
    /// otherwise. A row read beyond it was appended: the grid must reload to show it.
    /// </param>
    public WatchRound Compare(IReadOnlyList<RowData?> before, IReadOnlyList<RowData> after, Range visible, int? heldEnd = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var moved = false;
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i] is { } held && (i >= after.Count || !Equals(held.Key, after[i].Key)))
            {
                moved = true;
                break;
            }
        }

        if (!moved && heldEnd is { } end && after.Count > end)
        {
            moved = true;
        }

        var heldByKey = new Dictionary<RowKey, RowData>();
        foreach (var held in before)
        {
            if (held is not null && held.Key is not RowKey.None)
            {
                heldByKey.TryAdd(held.Key, held);
            }
        }

        var changed = new List<WatchedRow>();
        var newKeys = new List<RowKey>();
        var readKeys = new HashSet<RowKey>();
        for (var i = 0; i < after.Count; i++)
        {
            var row = after[i];
            readKeys.Add(row.Key);
            if (heldByKey.TryGetValue(row.Key, out var held))
            {
                if (ChangedColumns(held, row) is { Count: > 0 } columns)
                {
                    changed.Add(new WatchedRow(i, row, columns));
                    ChangedCells += columns.Count;
                }
            }
            else if (moved && _seen.Add(row.Key))
            {
                // Only a round that reloads shows rows the grid did not hold; without it they are rows not loaded yet.
                newKeys.Add(row.Key);
                _new.Add(row.Key);
            }
        }

        var (offset, length) = visible.GetOffsetAndLength(before.Count);
        var gone = before.Skip(offset).Take(length).Count(held => held is not null && !readKeys.Contains(held.Key));
        GoneRows += gone;
        return new WatchRound(changed, newKeys, gone, moved);
    }

    private static List<int> ChangedColumns(RowData held, RowData row)
    {
        var columns = new List<int>();
        for (var c = 0; c < Math.Min(held.Values.Count, row.Values.Count); c++)
        {
            if (!SameValue(held.Values[c], row.Values[c]))
            {
                columns.Add(c);
            }
        }

        return columns;
    }

    /// <summary>Values as read: RAW (<c>byte[]</c>) by content, everything else (also LOB previews, records) by value.</summary>
    internal static bool SameValue(object? a, object? b) =>
        a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);
}

/// <summary>One round of a watched tab (<see cref="RowWatch.Compare"/>).</summary>
/// <param name="Changed">Rows read again with other values (position within the read, the row now, the columns that changed).</param>
/// <param name="NewKeys">Rows that appeared – only in a round that <paramref name="Moved"/>.</param>
/// <param name="Gone">Visible rows no longer read.</param>
/// <param name="Moved">Rows were inserted, gone or reordered: the grid reloads instead of redrawing cells.</param>
public sealed record WatchRound(IReadOnlyList<WatchedRow> Changed, IReadOnlyList<RowKey> NewKeys, int Gone, bool Moved)
{
    /// <summary>Nothing to show.</summary>
    public bool IsEmpty => Changed.Count == 0 && !Moved;
}

/// <param name="Position">Position within the round's read.</param>
public sealed record WatchedRow(int Position, RowData Row, IReadOnlyList<int> Columns);
