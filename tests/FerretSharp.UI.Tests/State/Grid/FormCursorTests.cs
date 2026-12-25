using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The form follows the grid's row (WP-21): after writing and reloading the row may move, a new row becomes a loaded one,
/// rows may drop out of the loaded range. Before R3b this logic lived in the component and had no test.
/// </summary>
public sealed class FormCursorTests
{
    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        ["ID"], [], false);

    private readonly FakeGrid _grid = new();

    private static RowData Row(decimal id) => new(new RowKey.PrimaryKey([id]), [id, $"Kunde {id}"]);

    [Fact]
    public void Shows_a_loaded_row_and_knows_its_key()
    {
        _grid.Load(Row(10), Row(11));
        var cursor = new FormCursor(_grid);

        cursor.Show(new GridCell(1, null, 0));

        Assert.Equal(Row(11).Key, cursor.Key);
        Assert.True(cursor.Shows(new GridCell(1, null, 1))); // another column of the same row
        Assert.False(cursor.Shows(new GridCell(0, null, 0)));
    }

    /// <summary>
    /// Review 3.44.0, A10: the form open over a query without rows (or a filter that left fewer rows) said "loading row" for
    /// ever – it waited for a block that never comes.
    /// </summary>
    [Fact]
    public void A_row_past_the_end_of_the_grid_is_lost_with_a_reason()
    {
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, null)); // opened before the first block
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged());

        _grid.RowCount = 0; // the query read to its end: nothing
        Assert.Equal(FormFollow.Lost, cursor.RowsChanged());
        Assert.Equal("Keine Zeilen zum Anzeigen.", cursor.Lost);

        _grid.Load(Row(10), Row(11));
        _grid.RowCount = 2;
        cursor.Show(new GridCell(5, null, null)); // the focus kept from a larger result
        Assert.Null(cursor.Cell);
        Assert.Equal("Das Grid hat jetzt weniger Zeilen – im Grid eine Zeile wählen.", cursor.Lost);

        cursor.Show(new GridCell(1, null, null));
        Assert.Null(cursor.Lost);
        Assert.Equal(Row(11).Key, cursor.Key);
    }

    [Fact]
    public void Key_becomes_known_when_the_block_arrives()
    {
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, null)); // opened before the first block

        Assert.Null(cursor.Key);
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged());

        _grid.Load(Row(10));

        Assert.Equal(FormFollow.KeyKnown, cursor.RowsChanged());
        Assert.Equal(Row(10).Key, cursor.Key);
    }

    [Fact]
    public void A_row_that_moved_after_reloading_is_found_by_its_key()
    {
        _grid.Load(Row(10), Row(11), Row(12));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(1, null, 1));

        _grid.Load(Row(9), Row(10), Row(11), Row(12)); // a row was inserted before it

        Assert.Equal(FormFollow.Moved, cursor.RowsChanged());
        Assert.Equal(new GridCell(2, null, 1), cursor.Cell);
    }

    [Fact]
    public void A_row_no_longer_loaded_is_lost_with_a_reason()
    {
        _grid.Load(Row(10), Row(11));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(1, null, null));

        _grid.Load(Row(20), Row(21));

        Assert.Equal(FormFollow.Lost, cursor.RowsChanged());
        Assert.Null(cursor.Cell);
        Assert.Contains("nicht mehr geladen", cursor.Lost);
    }

    [Fact]
    public void A_new_row_becomes_a_loaded_row_once_inserted()
    {
        _grid.Load(Row(10));
        var added = _grid.Changes.AddRow();
        var cursor = new FormCursor(_grid);
        cursor.Show(_grid.CellOf(added, 1)!);
        Assert.Same(added, cursor.NewRow);

        // Writing inserts it (key 99) and the grid reloads with it at position 1.
        var operations = _grid.Changes.PendingOperations();
        _grid.Changes.MarkFlushed(operations, new Dictionary<Guid, RowKey> { [added.Id] = Row(99).Key });
        _grid.Load(Row(10), Row(99));

        Assert.Equal(FormFollow.MovedWithNewKey, cursor.RowsChanged()); // its incoming jumps are counted now
        Assert.Null(cursor.NewRow);
        Assert.Equal(new GridCell(1, null, 1), cursor.Cell);
    }

    [Fact]
    public void A_removed_new_row_is_lost()
    {
        var added = _grid.Changes.AddRow();
        var cursor = new FormCursor(_grid);
        cursor.Show(_grid.CellOf(added, null)!);

        _grid.Changes.Delete(added);

        Assert.Equal(FormFollow.Lost, cursor.RowsChanged());
        Assert.Contains("entfernt", cursor.Lost);
    }

    [Fact]
    public void Arrows_go_through_the_new_rows_first_then_the_loaded_rows()
    {
        _grid.Load(Row(10), Row(11));
        var first = _grid.Changes.AddRow();
        var second = _grid.Changes.AddRow();
        var newRows = _grid.Changes.NewRows;
        var cursor = new FormCursor(_grid);

        cursor.Show(_grid.CellOf(first, 0)!);
        Assert.Null(cursor.Target(-1, newRows, 1));
        Assert.Equal(_grid.CellOf(second, 0), cursor.Target(1, newRows, 1));
        Assert.Equal(new GridCell(0, null, 0), cursor.Target(2, newRows, 1));

        cursor.Show(new GridCell(0, null, 0));
        Assert.Equal(_grid.CellOf(second, 0), cursor.Target(-1, newRows, 1));
        Assert.Equal(new GridCell(1, null, 0), cursor.Target(1, newRows, 1));
        Assert.Null(cursor.Target(2, newRows, 1)); // past the last row
    }

    /// <summary>
    /// Review of `small-pk-edit`, 3: the form remembered the old key of a row whose primary key was changed and written, and
    /// said "no longer loaded" after the reload. It follows the new key – in place or where the new key sorts the row to –,
    /// also after the commit has cleared the tab's changes.
    /// </summary>
    [Fact]
    public void A_row_whose_primary_key_was_written_is_followed_by_its_new_key()
    {
        _grid.Load(Row(10), Row(20));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, 1));
        var change = _grid.Changes.SetValue(Row(10), 0, "15").Change!;
        _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Row(15).Key });

        _grid.Load(Row(15), Row(20)); // reloaded: same place, new key
        Assert.Equal(FormFollow.KeyKnown, cursor.RowsChanged());
        Assert.Equal(Row(15).Key, cursor.Key);

        _grid.Changes.SetValue(Row(15), 0, "30");
        _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Row(30).Key });
        _grid.Changes.Clear(); // committed
        _grid.Load(Row(20), Row(30)); // sorted after the other row now
        Assert.Equal(FormFollow.MovedWithNewKey, cursor.RowsChanged()); // the jumps still held key 15
        Assert.Equal((new GridCell(1, null, 1), Row(30).Key), (cursor.Cell, cursor.Key));
        Assert.Null(cursor.Lost);
    }

    /// <summary>
    /// Review of `small-pk-edit`, 11: after a rollback the row has its old key again, but the tracker still knew it had moved –
    /// the form shown on it turned to the new key at every reload and lost the row.
    /// </summary>
    [Fact]
    public void After_a_rollback_the_row_keeps_its_old_key_in_the_form()
    {
        _grid.Load(Row(10), Row(20));
        var cursor = new FormCursor(_grid);
        var change = _grid.Changes.SetValue(Row(10), 0, "15").Change!;
        _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Row(15).Key });
        _grid.Changes.Clear(); // rolled back

        cursor.Show(new GridCell(0, null, 1)); // the row as the reload shows it: key 10 again
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // F5

        Assert.Equal(Row(10).Key, cursor.Key);
        Assert.Null(cursor.Lost);
    }

    /// <summary>
    /// WP-85 (code review of `small-pk-edit`): one write swapped keys, A 1 → 9 and B 2 → 1. The form on A found key 1 at B
    /// after the reload and showed B without a word. It follows A's change – also while the grid still holds the rows from
    /// before the write, and back to key 1 when the write is undone.
    /// </summary>
    [Fact]
    public void After_a_key_swap_the_form_follows_its_row_not_the_old_key()
    {
        var a = Row(1);
        _grid.Load(a, Row(2));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, 1));
        var moved = _grid.Changes.SetValue(a, 0, "9").Change!;
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // the edit redraws the row
        var other = _grid.Changes.SetValue(Row(2), 0, "1").Change!;
        var batch = _grid.Changes.MarkFlushed(
            _grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [moved.Id] = Row(9).Key, [other.Id] = Row(1).Key });

        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // not reloaded yet: key 1 is B's already
        _grid.Load(Row(1), Row(9)); // reloaded: B has key 1, A sorts behind it
        Assert.Equal(FormFollow.MovedWithNewKey, cursor.RowsChanged());
        Assert.Equal((new GridCell(1, null, 1), Row(9).Key), (cursor.Cell, cursor.Key));

        _grid.Changes.UndoFlush(batch); // ↶: both keys are as before
        _grid.Load(Row(1), Row(2));
        Assert.Equal(FormFollow.MovedWithNewKey, cursor.RowsChanged());
        Assert.Equal((new GridCell(0, null, 1), Row(1).Key), (cursor.Cell, cursor.Key));
        Assert.Same(moved, cursor.Change);
    }

    /// <summary>
    /// Review of WP-85 (before already so): the shown row was deleted and another row took its key in the same write – after
    /// the reload the form showed that row under the old key. It is lost instead, once the rows are read again.
    /// </summary>
    [Fact]
    public void A_shown_row_deleted_while_another_takes_its_key_is_lost()
    {
        var a = Row(1);
        _grid.Load(a, Row(2));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, 1));
        _grid.Changes.Delete(a);
        var deleted = _grid.Changes.Find(a.Key)!;
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // the delete redraws the row
        var other = _grid.Changes.SetValue(Row(2), 0, "1").Change!;
        _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [other.Id] = Row(1).Key });

        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // not reloaded yet
        _grid.Load(Row(1)); // reloaded: B under key 1
        Assert.Equal(FormFollow.Lost, cursor.RowsChanged());
        Assert.Same(deleted, _grid.Changes.Changes.Single(c => c.Deleted is not null));
    }

    /// <summary>
    /// The same with a direct commit, which clears the changes before the rows are read again: the form showed the other row
    /// under the old key. After a rollback the row is back, and the form stays with it.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_shown_row_deleted_while_another_takes_its_key_is_lost_after_a_commit_only(bool rolledBack, bool sortedElsewhere)
    {
        var a = Row(1);
        _grid.Load(a, Row(2));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, 1));
        _grid.Changes.Delete(a);
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // the delete redraws the row
        var other = _grid.Changes.SetValue(Row(2), 0, "1").Change!;
        var batch = _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey> { [other.Id] = Row(1).Key });
        if (rolledBack)
        {
            batch.NoteRolledBack();
        }

        _grid.Changes.Clear();
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged()); // redrawn without its changes, not reloaded yet
        _grid.Load(rolledBack ? [Row(1), Row(2)] : sortedElsewhere ? [Row(3), Row(1)] : [Row(1)]);

        Assert.Equal(rolledBack ? FormFollow.Unchanged : FormFollow.Lost, cursor.RowsChanged());
        Assert.Equal(rolledBack ? new GridCell(0, null, 1) : null, cursor.Cell);
    }

    /// <summary>
    /// Second review of WP-85: both rows had a written change, and after the reload the other row stood at the shown row's
    /// place (sorted by name) – the form lost its row instead of following it.
    /// </summary>
    [Fact]
    public void A_row_sorted_elsewhere_while_another_changed_row_takes_its_place_is_followed()
    {
        _grid.Load(Row(1), Row(2));
        var cursor = new FormCursor(_grid);
        cursor.Show(new GridCell(0, null, 1));
        _grid.Changes.SetValue(Row(1), 1, "Zora");
        Assert.Equal(FormFollow.Unchanged, cursor.RowsChanged());
        _grid.Changes.SetValue(Row(2), 1, "Bert");
        _grid.Changes.MarkFlushed(_grid.Changes.PendingOperations(), new Dictionary<Guid, RowKey>());

        _grid.Load(Row(2), Row(1)); // sorted by name: Bert before Zora

        Assert.Equal(FormFollow.Moved, cursor.RowsChanged());
        Assert.Equal((new GridCell(1, null, 1), Row(1).Key), (cursor.Cell, cursor.Key));
    }

    /// <summary>Loaded rows by position and the tab's changes, like FerretGrid's blocks.</summary>
    private sealed class FakeGrid : IFormGrid
    {
        private List<RowData> _rows = [];

        public ChangeTracker Changes { get; } = new(Kunden);

        public void Load(params RowData[] rows) => _rows = [.. rows];

        public FormRow? RowOf(GridCell cell) =>
            cell.IsNew ? GridRows.NewRow(Changes, cell.NewId) is { } added ? new FormRow(null, added) : null : RowAt(cell.RowIndex);

        public FormRow? RowAt(int rowIndex) =>
            rowIndex >= 0 && rowIndex < _rows.Count ? new FormRow(_rows[rowIndex], Changes.Find(_rows[rowIndex].Key)) : null;

        public int? IndexOf(RowKey key) => _rows.FindIndex(r => Equals(r.Key, key)) is >= 0 and var index ? index : null;

        public GridCell? CellOf(RowChange newRow, int? column) =>
            Changes.NewRows.Contains(newRow) ? new GridCell(-1, GridRows.NewRowId(newRow), column) : null;

        public int? RowCount { get; set; }

        public RowKey KeyNow(RowKey key) => Changes.KeyNow(key);

        public bool Tracks(RowChange change) => Changes.Tracks(change);
    }
}
