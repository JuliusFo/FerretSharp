using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// What the grid of a query result knows of its rows (review 3.83.0 SQL run, B3; <see cref="LoadedRows"/> is the same for a table):
/// the columns, the order they are in, how many there are at least and whether that is all, the snapshot, the first page as read
/// when the statement ran. In single fields of the grid they came apart: "Load all rows" put the rest of the sorted query behind
/// the first page of the unsorted one (A1), a later page came under the headers of columns that were gone (A8). No database, no grid:
/// <c>ResultRowsTests</c>. UI thread only.
/// </summary>
public sealed class ResultRows
{
    /// <summary>The query's first page in its own order: answered once without reading, and what is kept when nothing of it is loaded.</summary>
    private readonly SqlPage? _firstPage;

    private readonly bool _heldComplete = true;

    private bool _firstPending;

    /// <param name="firstPage">Already read (when the statement ran); null for <paramref name="held"/> rows.</param>
    /// <param name="held">Rows held in memory (WP-81): only these are shown, the query never runs again.</param>
    public ResultRows(QuerySpec query, IReadOnlyList<SqlColumn> columns, SqlPage? firstPage, HeldRows? held = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Columns = columns;
        Order = new ResultOrder(query, columns, held?.Rows);
        _firstPage = firstPage;
        _firstPending = firstPage is not null;
        if (held is not null)
        {
            (_heldComplete, DataAsOf, SnapshotMoved) = (held.Complete, held.DataAsOf, held.SnapshotMoved);
        }
    }

    public IReadOnlyList<SqlColumn> Columns { get; }

    /// <summary>The order the headers ask for, and whether the rows for it are known in memory.</summary>
    public ResultOrder Order { get; }

    /// <summary>Rows read so far; with <see cref="AllLoaded"/> the number the grid can show.</summary>
    public int Count { get; private set; }

    /// <summary>The last page was read, or all rows are in memory: <see cref="Count"/> is the end.</summary>
    public bool AllLoaded { get; private set; }

    /// <summary>The rows are the whole result, not only those held of it (WP-81): the footer says "≥" otherwise.</summary>
    public bool IsWhole => AllLoaded && _heldComplete;

    /// <summary>Snapshot of the first page (locked workspaces).</summary>
    public DateTimeOffset? DataAsOf { get; private set; }

    /// <summary>A later page came from another snapshot.</summary>
    public bool SnapshotMoved { get; private set; }

    /// <summary>The headers ask for <paramref name="sorts"/>: true if that is another order – nothing of it is loaded, the held blocks are of the old one.</summary>
    public bool Apply(IReadOnlyList<ResultSort> sorts)
    {
        if (!Order.Apply(sorts))
        {
            return false;
        }

        (Count, AllLoaded, _firstPending) = (0, false, false);
        return true;
    }

    /// <summary>The first page as read when the statement ran, once and only for the block at row 0 in the query's own order; null: read it.</summary>
    public SqlPage? TakeFirst(int startRow)
    {
        if (startRow != 0 || !_firstPending)
        {
            return null;
        }

        _firstPending = false;
        return _firstPage;
    }

    /// <summary>
    /// A page of the query run again, if its columns are still those of the result.
    /// </summary>
    /// <exception cref="RefusedException">The schema changed since (a column dropped, <c>SELECT *</c> with a new one): the values would stand under other headers.</exception>
    public SqlPage Fitting(SqlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Columns.Select(c => c.Name).SequenceEqual(Columns.Select(c => c.Name), StringComparer.Ordinal)
            ? page
            : throw new RefusedException(SqlEditorText.Result_ColumnsChanged);
    }

    /// <summary>A page arrived. A block read again after scrolling far takes nothing back: neither the rows known nor the end.</summary>
    public void Arrived(int startRow, SqlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        (DataAsOf, SnapshotMoved) = Snapshots.Next(startRow == 0 && Count == 0, DataAsOf, SnapshotMoved, page.DataAsOf);
        Count = Math.Max(Count, startRow + page.Rows.Count);
        AllLoaded |= page.IsLastPage;
    }

    /// <summary>The rows come from memory (<see cref="ResultOrder.Ordered"/>): their number is known.</summary>
    public void InMemory(int count) => (Count, AllLoaded) = (count, true);

    /// <summary>For the footer, after a page or a failure.</summary>
    public SqlGridStatus Status(TimeSpan? elapsed, DatabaseException? error = null) => new(false, Count, IsWhole, elapsed, DataAsOf, error, SnapshotMoved);

    /// <summary>
    /// The rows to keep, as the grid shows them now (<see cref="HeldRows.Of"/>). With another order of which nothing is loaded yet
    /// that is the first page in the query's own.
    /// </summary>
    /// <param name="loaded">The loaded row at a grid index, null if its block is not held.</param>
    public HeldRows Hold(Func<int, RowData?> loaded, int max) => Of(loaded, _firstPage, max);

    /// <summary>
    /// What "Load all rows" starts from: the rows loaded in the order the grid shows, and the query for the ones behind them. The first
    /// page only counts in the query's own order; without it the sorted query is read from its first row (A1).
    /// </summary>
    public (HeldRows Loaded, QuerySpec Query) ToLoadAll(Func<int, RowData?> loaded, int max) =>
        (Of(loaded, Order.Sorts.Count == 0 ? _firstPage : null, max), Order.Query);

    private HeldRows Of(Func<int, RowData?> loaded, SqlPage? firstPage, int max) =>
        HeldRows.Of(Columns, Order.All, _heldComplete, loaded, Count, AllLoaded, firstPage, DataAsOf, SnapshotMoved, max);
}
