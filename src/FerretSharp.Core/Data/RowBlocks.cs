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

    /// <summary>When each block came (<see cref="ChangeTracker.Now"/>): what was written since moved its rows on, what before did not.</summary>
    private readonly Dictionary<int, long> _came = [];

    /// <summary>
    /// Which rows stood in a block that went, as hashes (2 KB a block): AG Grid keeps rows of it selected by their index, and read again
    /// other rows may stand there (<see cref="MovedFrom"/>).
    /// </summary>
    private readonly Dictionary<int, int[]> _gone = [];

    /// <summary>
    /// Counts up whenever rows no longer stand where they did (<see cref="ForgetMoved"/>, <see cref="Clear"/>): whoever names a row by its
    /// index says of which count, or means another row (deep review 3.84.0 write path, A2).
    /// </summary>
    public int Moves { get; private set; }

    /// <summary>Keeps the rows of the block starting at <paramref name="startRow"/> (replacing an older read of it).</summary>
    public void Keep(int startRow, IReadOnlyList<RowData> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _blocks[startRow] = rows;
        _came[startRow] = ChangeTracker.Now;
        _gone.Remove(startRow);
        while (_blocks.Count > MaxBlocks)
        {
            var farthest = _blocks.Keys.MaxBy(start => Math.Abs(start - startRow));
            _gone[farthest] = [.. _blocks[farthest].Select(HashOf)];
            _blocks.Remove(farthest);
        }
    }

    /// <summary>Equal for what <see cref="RowData.IsSameRow"/> calls the same row.</summary>
    private static int HashOf(RowData row) => (row.Key is RowKey.None ? new RowKey.PrimaryKey(row.Values) : row.Key).GetHashCode();

    /// <summary>
    /// The grid index from which rows of the held block at <paramref name="startRow"/> stand elsewhere, or are gone, in
    /// <paramref name="rows"/> read for it now (a delete was written, a row came in between): what is selected by position means
    /// other rows from there on. Rows added behind the held ones move nothing. A block that had to go (<see cref="MaxBlocks"/>) is compared
    /// with what stood in it then. Null if nothing moved or the block was never read. Ask before <see cref="Keep"/>.
    /// </summary>
    /// <param name="keysSince">
    /// For the moment the block came: the key a held row has now if its primary key was changed and written since, null if it is gone
    /// (<see cref="ChangeTracker.KeysSince"/> – the last known move may be another row's, code review R24, 3); in a block that went, such a
    /// row counts as moved.
    /// </param>
    public int? MovedFrom(int startRow, IReadOnlyList<RowData> rows, Func<long, Func<RowKey, RowKey?>> keysSince)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(keysSince);
        if (!_blocks.TryGetValue(startRow, out var held))
        {
            if (!_gone.TryGetValue(startRow, out var gone))
            {
                return null;
            }

            var same = gone.Zip(rows).TakeWhile(pair => pair.First == HashOf(pair.Second)).Count();
            return same < gone.Length ? startRow + same : null;
        }

        var keyNow = keysSince(_came[startRow]);
        for (var i = 0; i < held.Count; i++)
        {
            if (i >= rows.Count || keyNow(held[i].Key) is not { } key || !rows[i].IsSameRow(held[i] with { Key = key }))
            {
                return startRow + i;
            }
        }

        return null;
    }

    /// <summary>
    /// The rows from <paramref name="from"/> on moved and nothing is selected there any more: what blocks that went held of before says
    /// nothing about a selection made since.
    /// </summary>
    public void ForgetMoved(int from)
    {
        Moves++;
        foreach (var start in _gone.Keys.Where(start => start >= from).ToList())
        {
            _gone.Remove(start);
        }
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

    /// <summary>When the block with this grid index came, for <see cref="ChangeTracker.KeySince"/>; now if it is not kept.</summary>
    public long CameAt(int index) =>
        _blocks.FirstOrDefault(b => index >= b.Key && index < b.Key + b.Value.Count) is { Value: not null } block ? _came[block.Key] : ChangeTracker.Now;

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

    /// <summary>Grid index by key of every kept row that has one: for many keys at once (<see cref="IndexOf"/> looks through all rows for each).</summary>
    public Dictionary<RowKey, int> Places()
    {
        var places = new Dictionary<RowKey, int>();
        foreach (var (index, row) in All())
        {
            if (row.Key is not RowKey.None)
            {
                places.TryAdd(row.Key, index);
            }
        }

        return places;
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
    public void Clear()
    {
        Moves++;
        _blocks.Clear();
        _gone.Clear();
    }
}
