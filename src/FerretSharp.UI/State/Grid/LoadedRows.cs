using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>
/// What a table tab knows of its query's rows (deep review 3.83.0 read path, B1): how many there are at least, whether that is
/// all, the counted total, the snapshot, the blocks that failed. The grid reports each block here and gets the answer for
/// grid.js; footer, form, watching and filling read only this. Before, AG Grid, the held blocks and single fields of the tab
/// each knew a part, and "row 0" stood for "a new query". No database, no grid: <c>LoadedRowsTests</c>. UI thread only.
/// </summary>
public sealed class LoadedRows
{
    /// <summary>Blocks whose last answer in this query (or reload) was full: an empty block right behind one is the end.</summary>
    private readonly HashSet<int> _full = [];

    private readonly HashSet<int> _failed = [];

    /// <summary>Blocks that arrived in this query (or reload): the grid may answer them again from what it holds.</summary>
    private readonly HashSet<int> _current = [];

    /// <summary>The blocks of a reload in place that have not come yet.</summary>
    private readonly HashSet<int> _round = [];

    /// <summary>Blocks of a reload the user cancelled: answered as failed without a query (<see cref="Skips"/>).</summary>
    private readonly HashSet<int> _skipped = [];

    /// <summary>Rows known to exist from the first one on; the number of rows if <see cref="AllLoaded"/>.</summary>
    public int Count { get; private set; }

    /// <summary>The end is known: <see cref="Count"/> is the number of rows.</summary>
    public bool AllLoaded { get; private set; }

    /// <summary>"Count rows"; null until counted, and again once the rows are read anew (A4: it outlived a commit).</summary>
    public long? Total { get; private set; }

    /// <summary>How long the last block's query took.</summary>
    public TimeSpan? QueryTime { get; private set; }

    /// <summary>Snapshot the shown rows come from (read-only profiles): the one of the query's first block; null without one.</summary>
    public DateTimeOffset? AsOf { get; private set; }

    /// <summary>
    /// A later block came from another snapshot than the first: another tab of the workspace started a new one meanwhile (the
    /// session has one snapshot for all its tabs). Rows may then repeat or be missing at the border.
    /// </summary>
    public bool SnapshotMoved { get; private set; }

    /// <summary>A new query is under way and no block has answered yet: there is no number to show, the old one is another query's.</summary>
    public bool Waiting { get; private set; } = true;

    /// <summary>Counts queries and reloads: a count started before belongs to other rows.</summary>
    public int Version { get; private set; }

    /// <summary>Blocks the grid shows empty, or with rows of before: the tab keeps saying so (A5).</summary>
    public bool HasFailed => _failed.Count > 0;

    /// <summary>
    /// The rows held for the block at <paramref name="start"/> are of this query and reload. A held block may be of before a
    /// rollback: AG Grid drops blocks waiting for a reload when the user scrolls on, and never asks for them.
    /// </summary>
    public bool IsCurrent(int start) => _current.Contains(start);

    /// <summary>A new query – filter, sort order, F5: nothing is known.</summary>
    /// <param name="sameRows">Only the order is another: the counted number stays, and so does a count under way.</param>
    public void Begin(bool sameRows = false)
    {
        var (total, version) = (Total, Version);
        Forget();
        if (sameRows)
        {
            (Total, Version) = (total, version);
        }

        _failed.Clear();
        (Count, AllLoaded, QueryTime, AsOf, SnapshotMoved, Waiting) = (0, false, null, null, false, true);
    }

    /// <summary>
    /// The held blocks are read again where they are (after writing, commit, rollback). The end stays until its block says
    /// otherwise; if that block is not held (<paramref name="endHeld"/>), nobody would, and it is no longer known.
    /// </summary>
    /// <param name="held">The first rows of the held blocks.</param>
    public void Reload(IEnumerable<int> held, bool endHeld)
    {
        ArgumentNullException.ThrowIfNull(held);
        Forget();
        _round.UnionWith(held);
        _round.UnionWith(_failed);
        AllLoaded &= endHeld;
    }

    private void Forget()
    {
        Version++;
        Total = null;
        _full.Clear();
        _current.Clear();
        _round.Clear();
        _skipped.Clear();
    }

    /// <summary>
    /// An empty block at <paramref name="start"/> says only that the rows end somewhere before it (A2: it was taken for the end).
    /// True if they have to be counted to know where; false if that is known.
    /// </summary>
    /// <param name="asked">The size of a block.</param>
    public bool NeedsCount(int start, int asked) => start > 0 && !(AllLoaded && Count <= start) && !_full.Contains(start - asked);

    /// <summary>A block arrived.</summary>
    /// <param name="start">Its first row.</param>
    /// <param name="asked">The size of a block.</param>
    /// <param name="page">Its rows.</param>
    /// <param name="counted">The number of rows, counted because the block was empty (<see cref="NeedsCount"/>).</param>
    /// <param name="first">The first block of a query.</param>
    /// <returns>The number of rows for grid.js; -1 while the end is not known.</returns>
    public int Page(int start, int asked, RowPage page, long? counted = null, bool first = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        var rows = page.Rows.Count;
        _failed.Remove(start);
        _round.Remove(start);
        Waiting = false;
        QueryTime = page.Elapsed;
        (AsOf, SnapshotMoved) = Snapshots.Next(first, AsOf, SnapshotMoved, page.DataAsOf);
        if (rows >= asked)
        {
            _full.Add(start);
            if (start + rows >= Count)
            {
                (Count, AllLoaded) = (start + rows, false); // there may be more, also where the end was before (A1)
            }
        }
        else
        {
            _full.Remove(start);
            if (rows > 0 || start == 0)
            {
                End(start + rows);
            }
            else if (counted is { } count)
            {
                End((int)Math.Min(count, start));
            }
            else if (!(AllLoaded && Count <= start))
            {
                End(start); // right behind a full block
            }
        }

        _current.Add(start);
        return AllLoaded ? Count : -1;
    }

    private void End(int count)
    {
        (Count, AllLoaded) = (count, true);
        foreach (var blocks in new[] { _full, _failed, _round, _skipped, _current }) // AG Grid drops blocks behind the end and never asks for them again
        {
            blocks.RemoveWhere(start => start >= count);
        }
    }

    /// <summary>
    /// A block could not be read. "Cancel" of a reload's block ends the whole reload, not only that block (A5); of any other, only
    /// that one: blocks AG Grid dropped during a reload stay in <see cref="_round"/>.
    /// </summary>
    public void Failed(int start, bool byUser)
    {
        Waiting = false;
        _failed.Add(start);
        _current.Remove(start);
        if (_round.Remove(start) && byUser)
        {
            _skipped.UnionWith(_round);
            _round.Clear();
        }
    }

    /// <summary>
    /// The block at <paramref name="start"/> belongs to a reload the user cancelled: it fails without a query, once. AG Grid asks for
    /// all of them right after the cancel, before any other: once another is asked for, the rest was dropped and is read when it comes.
    /// </summary>
    public bool Skips(int start)
    {
        if (!_skipped.Remove(start))
        {
            _skipped.Clear();
            return false;
        }

        _failed.Add(start);
        return true;
    }

    /// <summary>"Count rows" answered.</summary>
    public void Counted(long total) => Total = total;

    /// <summary>Something was written since: the count no longer holds, the rows are read again later (<see cref="TableTab.ReloadDue"/>).</summary>
    public void ForgetCount() => Total = null;
}
