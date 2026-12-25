namespace FerretSharp.Core.Data;

/// <summary>
/// The raw rows behind a grid that loads in blocks (AG Grid's infinite row model): kept as long as the grid keeps the
/// block, so copying, the context menu and editing work on the values, not the display texts. When more than
/// <see cref="MaxBlocks"/> are kept, the block farthest from the newest one goes – like AG Grid does (R2: was in both grids).
/// </summary>
public sealed class RowBlocks
{
    /// <summary>maxBlocksInCache in grid.js.</summary>
    public const int MaxBlocks = 40;

    private readonly Dictionary<int, IReadOnlyList<RowData>> _blocks = [];

    /// <summary>Keeps the rows of the block starting at <paramref name="startRow"/> (replacing an older read of it).</summary>
    public void Keep(int startRow, IReadOnlyList<RowData> rows)
    {
        _blocks[startRow] = rows;
        while (_blocks.Count > MaxBlocks)
        {
            _blocks.Remove(_blocks.Keys.MaxBy(start => Math.Abs(start - startRow)));
        }
    }

    /// <summary>
    /// The grid index from which rows of the held block at <paramref name="startRow"/> stand elsewhere, or are gone, in
    /// <paramref name="rows"/> read for it now (a delete was written, a row came in between): what is selected by position means
    /// other rows from there on. Rows added behind the held ones move nothing. Null if nothing moved or the block is not held. Ask
    /// before <see cref="Keep"/>.
    /// </summary>
    /// <param name="keyNow">The key a held row has now if its primary key was changed and written (<see cref="ChangeTracker.KeyNow"/>).</param>
    public int? MovedFrom(int startRow, IReadOnlyList<RowData> rows, Func<RowKey, RowKey> keyNow)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(keyNow);
        if (!_blocks.TryGetValue(startRow, out var held))
        {
            return null;
        }

        for (var i = 0; i < held.Count; i++)
        {
            if (i >= rows.Count || !rows[i].IsSameRow(held[i]) && !rows[i].IsSameRow(held[i] with { Key = keyNow(held[i].Key) }))
            {
                return startRow + i;
            }
        }

        return null;
    }

    /// <summary>
    /// Puts <paramref name="row"/> at this grid index (a watched tab read the row again, WP-109); false if its block is no
    /// longer kept.
    /// </summary>
    public bool Replace(int index, RowData row)
    {
        foreach (var (start, rows) in _blocks)
        {
            if (index >= start && index < start + rows.Count)
            {
                var replaced = rows.ToArray();
                replaced[index - start] = row;
                _blocks[start] = replaced;
                return true;
            }
        }

        return false;
    }

    /// <summary>The row with this grid index; null if its block is no longer (or not yet) kept.</summary>
    public RowData? At(int index)
    {
        foreach (var (start, rows) in _blocks)
        {
            if (index >= start && index < start + rows.Count)
            {
                return rows[index - start];
            }
        }

        return null;
    }

    /// <summary>
    /// Grid index of the row with this key among the kept blocks (the form finds its row again after writing or
    /// reloading, WP-21); null if it is not kept or the rows have no key.
    /// </summary>
    public int? IndexOf(RowKey key)
    {
        if (key is RowKey.None)
        {
            return null;
        }

        foreach (var (start, rows) in _blocks)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Key.Equals(key))
                {
                    return start + i;
                }
            }
        }

        return null;
    }

    /// <summary>Every kept row with its grid index (to redraw the rows names were looked up for, WP-31).</summary>
    public IEnumerable<(int Index, RowData Row)> All() =>
        _blocks.SelectMany(block => block.Value.Select((row, i) => (block.Key + i, row))).ToList();

    /// <summary>The first rows of the kept blocks.</summary>
    public IReadOnlyList<int> Starts => [.. _blocks.Keys];

    /// <summary>The block starting at <paramref name="startRow"/>; null if it is not kept.</summary>
    public IReadOnlyList<RowData>? Block(int startRow) => _blocks.GetValueOrDefault(startRow);

    /// <summary>The query has only <paramref name="count"/> rows now (read again after a delete): blocks behind them hold rows that are gone.</summary>
    public void Cut(int count)
    {
        foreach (var start in _blocks.Keys.Where(start => start >= count).ToList())
        {
            _blocks.Remove(start);
        }
    }

    /// <summary>A new query (filter, sort order): the kept blocks are stale.</summary>
    public void Clear() => _blocks.Clear();
}
