using System.Globalization;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>R6b (review 3.40.0, B10): editing in the table grid, out of the component and testable.</summary>
public sealed class GridEditingTests
{
    private static ColumnInfo Col(string name, string type, bool nullable = true, bool identity = false, int? precision = null, int? scale = null) =>
        new(name, type, 30, true, precision, scale, nullable, identity, null, 0);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [Col("LFD", "NUMBER", nullable: false, identity: true), Col("ID", "NUMBER", nullable: false, precision: 10, scale: 0), Col("NAME", "VARCHAR2"), Col("NOTIZ", "CLOB")],
        ["ID"], [], false);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, id, name, null]);

    private readonly FakeGrid _grid = new();

    /// <summary>When the LOB editor opened: before anything a test writes.</summary>
    private readonly long _opened = ChangeTracker.Now;

    private GridEditing Editing => new(_grid, Kunden);

    [Fact]
    public void A_typed_value_is_pending_drawn_and_its_names_looked_up()
    {
        _grid.Rows[0] = Row(1, "Peter");

        var edit = Editing.Edit(0, null, 2, "Petra");

        Assert.Null(edit.Error);
        Assert.NotNull(edit.Row);
        Assert.Equal("Petra", _grid.Changes!.Find(new RowKey.PrimaryKey([1m]))!.ValueOf(2));
        Assert.Equal([1m, 1m, "Petra", null], Assert.Single(_grid.Queued));
        Assert.Equal(1, _grid.ChangesMadeCount);
    }

    [Fact]
    public void An_invalid_value_says_why_and_draws_nothing()
    {
        _grid.Rows[0] = Row(1, "Peter");

        var edit = Editing.Edit(0, null, 2, new string('x', 31)); // NAME VARCHAR2(30), not the key: the value itself is refused

        Assert.StartsWith("Zu lang", edit.Error);
        Assert.Null(edit.Row);
        Assert.Empty(_grid.Queued);
    }

    [Fact]
    public void Nothing_is_kept_without_changes_while_writing_or_for_a_row_no_longer_loaded()
    {
        Assert.Equal("Zeile nicht geladen", Editing.Edit(5, null, 2, "x").Error);

        _grid.WriteRunning = true;
        Assert.Equal("Änderungen dieses Workspaces werden gerade geschrieben oder committet – versuch es noch einmal, sobald das fertig ist.", Editing.Edit(0, null, 2, "x").Error);

        _grid.Changes = null;
        Assert.Equal("Diese Tabelle lässt sich hier nicht bearbeiten.", Editing.Edit(0, null, 2, "x").Error);
        Assert.Equal(0, _grid.ChangesMadeCount);
    }

    [Fact]
    public async Task A_new_row_starts_at_the_first_column_that_can_be_typed_into_and_takes_values()
    {
        var added = await Editing.AddRowAsync([0, 1, 2, 3]);

        Assert.NotNull(added);
        Assert.Equal(1, added.Column); // LFD is an identity column
        Assert.Equal(0, added.PinnedIndex);
        Assert.Equal(1, _grid.NewRowsSet);

        var edit = Editing.Edit(-1, GridRows.NewRowId(added.Row), 2, "Neu");
        Assert.Null(edit.Error);
        Assert.Equal("Neu", added.Row.ValueOf(2));
    }

    /// <summary>
    /// A menu or "Set value" open while the tab reads other rows: its positions mean rows nobody chose (deep review 3.83.0 read path, A3).
    /// </summary>
    [Fact]
    public void Places_hold_only_while_the_same_rows_stand_there()
    {
        _grid.Rows[3] = Row(1, "Peter");
        _grid.Rows[4] = Row(2, "Paul");
        var places = HeldPlaces.Of([3, 4, 3, 99], _grid.RowAt); // 99 is not loaded

        _grid.Rows[3] = Row(1, "Petra"); // read again, another value
        Assert.True(places.Hold(_grid.RowAt));

        _grid.Rows[4] = Row(7, "Other");
        Assert.False(places.Hold(_grid.RowAt));
        _grid.Rows.Remove(4);
        Assert.False(places.Hold(_grid.RowAt));
    }

    /// <summary>The LOB editor saved by key but drew by position: row A stood over row B (A3).</summary>
    [Fact]
    public async Task A_lob_saved_after_the_rows_moved_draws_no_other_row()
    {
        var row = Row(1, "Peter");
        _grid.Rows[0] = Row(2, "Paul");

        Assert.Null(await Editing.SetContentAsync(row, null, 3, null, "Text", _opened, ChangeTracker.Now));

        Assert.NotNull(_grid.Changes!.Find(row.Key));
        Assert.Empty(_grid.Updated);

        _grid.Rows[1] = Row(1, "Peter"); // it stands below now
        Assert.Null(await Editing.SetContentAsync(row, null, 3, null, "Text 2", _opened, ChangeTracker.Now));
        Assert.Equal(1, Assert.Single(Assert.Single(_grid.Updated)).RowIndex);
    }

    /// <summary>
    /// The LOB editor stayed open over a commit: the change took the row as it was opened, and its other columns showed the values of before.
    /// </summary>
    [Fact]
    public async Task A_lob_saved_after_a_commit_lies_on_the_row_as_it_is_now()
    {
        var opened = Row(1, "Peter");
        _grid.Rows[0] = Row(1, "Petra"); // committed and read again meanwhile

        Assert.Null(await Editing.SetContentAsync(opened, null, 3, "alt", "neu", _opened, ChangeTracker.Now));

        var change = _grid.Changes!.Find(opened.Key)!;
        Assert.Equal(_grid.Rows[0].Values[2], change.ValueOf(2));
    }

    /// <summary>
    /// R26: the pending text of a LOB is opened again, and another window writes it meanwhile. What the editor had read became "the
    /// transaction's value": the row conflicted with itself, and the text of before, typed again, counted as no change.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lob_written_by_another_window_while_its_editor_is_open_goes_by_that_write(bool committed)
    {
        var row = _grid.Rows[0] = Row(1, "Peter");
        var changes = _grid.Changes!;
        changes.SetContent(row, 3, "alt", "eins");
        var readAt = ChangeTracker.Now;
        changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey>());
        if (committed)
        {
            changes.Clear();
        }

        var refused = await Editing.SetContentAsync(row, null, 3, "alt", "alt", _opened, readAt);
        if (committed)
        {
            Assert.Equal((GridText.Lob_WrittenMeanwhile, 0), (refused, changes.PendingCount)); // what is there now nobody has seen
            return;
        }

        Assert.Null(refused);
        var update = Assert.Single(changes.PendingOperations());
        Assert.Equal(("alt", "eins"), (update.Values[3], update.Expected[3]));
    }

    /// <summary>
    /// Code review R26: another row was written while the editor was open. The reference stayed the whole text read – against the grid's
    /// preview a change behind its 200 characters counted as none, and the text was gone without a word.
    /// </summary>
    [Fact]
    public async Task A_write_of_another_row_changes_nothing_for_an_open_lob_editor()
    {
        var text = new string('x', 299);
        var other = Row(2, "Paul");
        var row = _grid.Rows[0] = Row(1, "Peter") with { Values = [1m, 1m, "Peter", LobValue.FromContent(text + "1")] };
        var changes = _grid.Changes!;
        var readAt = ChangeTracker.Now;
        changes.SetContent(other, 3, null, "Text");
        changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey>());
        changes.Clear();

        Assert.Null(await Editing.SetContentAsync(row, null, 3, text + "1", text + "2", _opened, readAt));

        var update = Assert.Single(changes.PendingOperations());
        Assert.Equal((text + "2", text + "1"), (update.Values[3], update.Expected[3]));
    }

    /// <summary>
    /// Code review R26, 2: right after an undo the grid still holds the rows of the write taken back, with what its trigger had set. "Set
    /// value" must not take them for the database's; rows read just now it must.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_value_set_compares_with_a_held_row_only_if_it_came_after_the_last_write(bool current)
    {
        _grid.Rows[0] = Row(1, "Peter");
        var changes = _grid.Changes!;
        changes.SetContent(_grid.Rows[0], 3, null, "Text");
        _grid.Rows[0] = Row(1, "TRIGGER");
        _grid.Current = current;

        Editing.FillRows([0], 2, CellFill.Value("TRIGGER"));

        Assert.Equal(current ? [3] : [2, 3], changes.Find(new RowKey.PrimaryKey([1m]))!.PendingColumns.Order());
    }

    /// <summary>The key was changed and written while the LOB editor was open: the text went to a row that is gone (review R16, N4).</summary>
    [Fact]
    public async Task A_lob_saved_after_the_key_was_written_goes_to_the_row_under_its_new_key()
    {
        var row = Row(1, "Peter");
        var changes = _grid.Changes!;
        Assert.True(changes.SetValue(row, 1, "9").IsValid);
        changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey> { [changes.Find(row.Key)!.Id] = new RowKey.PrimaryKey([9m]) });
        _grid.Rows[4] = Row(9, "Peter");

        Assert.Null(await Editing.SetContentAsync(row, null, 3, null, "Text", _opened, ChangeTracker.Now));

        Assert.Equal(new RowKey.PrimaryKey([9m]), Assert.Single(changes.PendingOperations()).Key);
        Assert.Equal(4, Assert.Single(Assert.Single(_grid.Updated)).RowIndex);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A4: the key had moved to another row before the editor opened, or was rolled back – the text went to
    /// that other row. A row deleted since says so.
    /// </summary>
    [Theory]
    [InlineData("committed before", 1)]
    [InlineData("rolled back", 1)]
    [InlineData("deleted since", null)]
    public async Task A_lob_goes_to_the_row_it_was_opened_on(string what, int? key)
    {
        var row = Row(1, "Peter");
        var changes = _grid.Changes!;
        if (what == "deleted since")
        {
            changes.Delete(row);
            changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey>());
        }
        else
        {
            changes.SetValue(row, 1, "9");
            changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey> { [changes.Find(row.Key)!.Id] = new RowKey.PrimaryKey([9m]) });
        }

        changes.Clear(rolledBack: what == "rolled back");
        var opened = what == "committed before" ? ChangeTracker.Now : _opened;
        _grid.Rows[0] = row; // another row has key 1 by now, or it is the same again
        _grid.Rows[1] = Row(9, "Peter");

        var refused = await Editing.SetContentAsync(row, null, 3, null, "Text", opened, ChangeTracker.Now);

        Assert.Equal(key is null, refused is not null);
        Assert.Equal(key is null ? [] : [new RowKey.PrimaryKey([(decimal)key])], changes.PendingOperations().Select(o => o.Key));
    }

    /// <summary>Review 3.86.0, C6: the text typed for the LOB of a new row goes into its INSERT.</summary>
    [Fact]
    public async Task A_lob_of_a_new_row_is_written_with_it()
    {
        var added = _grid.Changes!.AddRow();

        Assert.Null(await Editing.SetContentAsync(null, added, 3, null, "Text", _opened, ChangeTracker.Now));

        var operation = Assert.Single(_grid.Changes.PendingOperations());
        Assert.Equal((OperationKind.Insert, "Text"), (operation.Kind, operation.Values[3]));
        Assert.Equal(1, _grid.ChangesMadeCount);
    }

    /// <summary>A6: the LOB of a new row, saved after its row was committed – a value on a change nobody held, and no word about it.</summary>
    [Fact]
    public async Task A_lob_of_a_new_row_committed_meanwhile_goes_to_the_row_it_became()
    {
        var changes = _grid.Changes!;
        var added = changes.AddRow();
        changes.SetContent(added, 3, "eins"); // its own INSERT is no write of another window (code review R26, 9)
        changes.MarkFlushed(changes.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = new RowKey.PrimaryKey([7m]) });
        changes.Clear(); // committed

        Assert.Equal("Zeile nicht geladen", await Editing.SetContentAsync(null, added, 3, null, "Text", _opened, ChangeTracker.Now)); // not read again yet
        _grid.Rows[2] = Row(7, "Neu");
        Assert.Null(await Editing.SetContentAsync(null, added, 3, null, "Text", _opened, ChangeTracker.Now));

        var operation = Assert.Single(changes.PendingOperations());
        Assert.Equal((OperationKind.Update, (RowKey)new RowKey.PrimaryKey([7m]), "Text"), (operation.Kind, operation.Key, operation.Values[3]));
        Assert.Equal("eins", operation.Expected[3]);
    }

    [Fact]
    public async Task Del_marks_the_selected_loaded_rows()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        var added = _grid.Changes!.AddRow();

        // Deep review 3.84.0 write path, A25: one of them scrolled out of what is held – the others were marked, without a word about it.
        Assert.Empty(await Editing.DeleteKeyAsync([0, 1, 7], null));
        Assert.Equal((0, TextFormat.Format(GridText.Grid_DeleteNotLoaded, 1)), (_grid.Changes.PendingCount - 1, Assert.Single(_grid.Notices)));

        var updates = await Editing.DeleteKeyAsync([0, 1], null);

        Assert.Equal([0, 1], updates.Select(u => u.RowIndex));
        Assert.Equal(ChangeStage.Pending, _grid.Changes.Find(new RowKey.PrimaryKey([2m]))!.Deleted);
        Assert.Same(added, Assert.Single(_grid.Changes.NewRows));
        Assert.Equal(0, _grid.NewRowsSet);
    }

    [Fact]
    public async Task Del_on_a_new_row_drops_only_it_and_spares_the_loaded_rows_still_selected()
    {
        // AG Grid does not select rows pinned at the top: the last clicked loaded row stays selected while a new row has the focus.
        _grid.Rows[0] = Row(1, "Peter");
        var first = _grid.Changes!.AddRow();
        var second = _grid.Changes.AddRow();

        var updates = await Editing.DeleteKeyAsync([0], GridRows.NewRowId(second));

        Assert.Empty(updates);
        Assert.Null(_grid.Changes.Find(new RowKey.PrimaryKey([1m])));
        Assert.Same(first, Assert.Single(_grid.Changes.NewRows));
        Assert.Equal(1, _grid.NewRowsSet);
    }

    [Fact]
    public async Task While_writing_delete_revert_and_new_rows_say_so_and_change_nothing()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.WriteRunning = true;

        Assert.Empty(await Editing.DeleteKeyAsync([0], null));
        await Editing.ChangeRowsAsync([0], delete: true);
        Assert.Null(await Editing.AddRowAsync([0, 1, 2]));

        Assert.Equal(0, _grid.Changes!.PendingCount);
        Assert.Equal(3, _grid.Notices.Count);
    }

    [Fact]
    public async Task The_cell_menu_reverts_a_row_and_redraws_it()
    {
        _grid.Rows[0] = Row(1, "Peter");
        Editing.Edit(0, null, 2, "Petra");

        await Editing.ChangeRowsAsync([0], delete: false);

        Assert.Equal(0, _grid.Changes!.PendingCount);
        Assert.Equal(0, Assert.Single(Assert.Single(_grid.Updated)).RowIndex);
    }

    [Fact]
    public async Task A_lob_value_of_a_loaded_row_is_pending_and_redrawn()
    {
        _grid.Rows[0] = Row(1, "Peter");

        var error = await Editing.SetContentAsync(_grid.Rows[0], null, 3, "alt", "neu", _opened, ChangeTracker.Now);

        Assert.Null(error);
        Assert.NotNull(_grid.Changes!.Find(new RowKey.PrimaryKey([1m])));
        Assert.Single(_grid.Updated);
    }

    // ---------- many cells at once (WP-59) ----------

    [Fact]
    public async Task Marked_cells_get_the_value_rows_not_loaded_are_read_first_and_it_is_one_step()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        _grid.Database[2] = Row(3, "Mary");

        var result = await Editing.FillAsync(new GridMarks(0, 2, ["c2"], false), CellFill.Value("X"));

        Assert.Null(result.Error);
        Assert.Equal([0, 1], result.Rows.Select(u => u.RowIndex)); // the row not loaded shows the change once it is
        Assert.Equal([(1, 2)], _grid.Reads); // with the loaded row before it: the gap must join it (review 3.75.0 write path, A7)
        Assert.Equal(3, _grid.Changes!.PendingCount);
        Assert.Equal(3, _grid.Queued.Count);
        Assert.Equal("3 Zellen gesetzt.", Assert.Single(_grid.Notices));
        Assert.Equal(3, _grid.Changes.UndoEdit().Count);
    }

    [Fact]
    public async Task Whole_columns_are_changed_only_once_all_rows_are_loaded()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        var marks = new GridMarks(-1, -1, ["c2"], true);

        var refused = await Editing.FillAsync(marks, CellFill.Null);
        _grid.AllRows = 2;
        var set = await Editing.FillAsync(marks, CellFill.Null);

        Assert.StartsWith("Ganze Spalten lassen sich erst ändern", refused.Error);
        Assert.Null(set.Error);
        Assert.Equal([0, 1], set.Rows.Select(u => u.RowIndex));
        Assert.Equal(2, _grid.Changes!.PendingCount);
    }

    [Fact]
    public async Task Too_many_rows_or_one_row_to_fill_down_are_refused_before_anything_is_read()
    {
        var many = await Editing.FillAsync(new GridMarks(0, ChangeTracker.MaxFillRows, ["c2"], false), CellFill.Value("X"));
        var one = await Editing.FillAsync(new GridMarks(4, 4, ["c2"], false), CellFill.Down);

        Assert.Contains(ChangeTracker.MaxFillRows.ToString("N0", CultureInfo.CurrentCulture), many.Error); // the machine's number format
        Assert.NotNull(one.Error);
        Assert.Empty(_grid.Reads);
        Assert.False(_grid.Changes!.HasChanges);
    }

    [Fact]
    public void The_selected_rows_get_the_value_in_one_column_if_all_are_loaded()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[2] = Row(3, "Mary");

        Assert.Equal("Zeile nicht geladen", Editing.FillRows([0, 1, 2], 2, CellFill.Value("X")).Error);
        var set = Editing.FillRows([0, 2], 2, CellFill.Value("X"));

        Assert.Null(set.Error);
        Assert.Equal([0, 2], set.Rows.Select(u => u.RowIndex));
        Assert.Equal("X", _grid.Changes!.Find(new RowKey.PrimaryKey([3m]))!.ValueOf(2));

        _grid.WriteRunning = true;
        Assert.NotNull(Editing.FillRows([0], 2, CellFill.Value("Y")).Error);
    }

    [Fact]
    public async Task A_pasted_value_goes_into_the_marks_the_selected_rows_or_the_focused_cell()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        _grid.Rows[2] = Row(3, "Mary");
        var added = _grid.Changes!.AddRow();

        var marked = await Editing.PasteAsync(0, null, 1, "A\r\n", new GridMarks(0, 1, ["c2"], false), []);
        var rows = await Editing.PasteAsync(2, null, 2, "B", null, [1, 2]);
        var cell = await Editing.PasteAsync(0, null, 2, "C", null, []);
        var newRow = await Editing.PasteAsync(-1, GridRows.NewRowId(added), 2, "D", null, []);

        Assert.Equal([0, 1], marked.Select(u => u.RowIndex)); // the marks' column, not the focused one
        Assert.Equal([1, 2], rows.Select(u => u.RowIndex));
        Assert.Equal([0], cell.Select(u => u.RowIndex));
        Assert.Empty(newRow);
        Assert.Equal(1, _grid.NewRowsSet);
        Assert.Equal(["C", "B", "B"], new decimal[] { 1, 2, 3 }.Select(id => _grid.Changes.Find(new RowKey.PrimaryKey([id]))!.ValueOf(2)));
        Assert.Equal("D", added.ValueOf(2));
        Assert.Same(added, Assert.Single(_grid.Changes.UndoEdit())); // each paste one step
    }

    [Fact]
    public async Task Several_cells_or_an_invalid_value_set_nothing_and_say_why()
    {
        _grid.Rows[0] = Row(1, "Peter");

        var several = await Editing.PasteAsync(0, null, 2, "A\tB", null, []);
        var invalid = await Editing.PasteAsync(0, null, 2, new string('x', 31), null, []); // NAME VARCHAR2(30)
        var noText = await Editing.PasteAsync(0, null, 2, null, new GridMarks(0, 0, ["c2"], false), []); // a picture: not NULL

        Assert.Empty(several);
        Assert.Empty(invalid);
        Assert.Empty(noText);
        Assert.False(_grid.Changes!.HasChanges);
        Assert.Equal(3, _grid.Notices.Count);
        Assert.StartsWith("Mehrere Zellen", _grid.Notices[0]);
        Assert.StartsWith("Zu lang", _grid.Notices[1]);
        Assert.StartsWith("In der Zwischenablage liegt kein Text", _grid.Notices[2]);
    }

    /// <summary>Review WP-110, K2: on Prod the history said "a typed value was refused" for a refusal that had nothing to do with one.</summary>
    [Fact]
    public async Task Only_a_refusal_that_names_the_value_is_masked_for_the_notice_history()
    {
        _grid.Rows[0] = Row(1, "Peter");
        var marks = new GridMarks(0, 0, ["c2"], false);

        Assert.Null((await Editing.FillAsync(marks, CellFill.Down)).Masked); // needs two rows
        Assert.Equal(ShellText.Notices_ValueRefused, (await Editing.FillAsync(marks, CellFill.Value(new string('x', 31)))).Masked);

        await Editing.PasteAsync(0, null, 2, new string('x', 31), marks, []);
        await Editing.PasteAsync(0, null, 2, new string('x', 31), null, []);
        await Editing.PasteAsync(9, null, 2, "x", null, []); // not loaded
        _grid.WriteRunning = true;
        await Editing.PasteAsync(0, null, 2, "x", marks, []);
        await Editing.PasteAsync(0, null, 2, "x", null, []);

        Assert.Equal([ShellText.Notices_ValueRefused, ShellText.Notices_ValueRefused, null, null, null], _grid.Masked);
    }

    [Fact]
    public async Task A_value_copied_here_pastes_back_with_its_line_breaks()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.CopiedCell = "Zeile 1\nZeile 2"; // Ctrl+C copies it raw; the clipboard gives CRLF

        await Editing.PasteAsync(0, null, 2, "Zeile 1\r\nZeile 2", null, []);

        Assert.Equal("Zeile 1\nZeile 2", _grid.Changes!.Find(new RowKey.PrimaryKey([1m]))!.ValueOf(2));
    }

    [Fact]
    public async Task An_empty_clipboard_is_null_only_right_after_copying_null()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");

        _grid.CopiedCell = "Petra";
        await Editing.PasteAsync(1, null, 2, "", null, []); // emptied elsewhere: nothing to paste
        _grid.CopiedCell = ""; // Ctrl+C on NULL leaves the clipboard empty
        await Editing.PasteAsync(0, null, 2, "", null, []);

        Assert.Null(_grid.Changes!.Find(new RowKey.PrimaryKey([2m])));
        Assert.Null(_grid.Changes.Find(new RowKey.PrimaryKey([1m]))!.ValueOf(2));
        Assert.StartsWith("In der Zwischenablage liegt kein Text", Assert.Single(_grid.Notices));
    }

    [Fact]
    public async Task Del_on_several_rows_is_one_step()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");

        await Editing.DeleteKeyAsync([0, 1], null);

        Assert.Equal(2, _grid.Changes!.UndoEdit().Count);
        Assert.False(_grid.Changes.HasChanges);
    }

    [Fact]
    public async Task A_write_or_new_changes_while_rows_are_read_set_nothing()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Database[1] = Row(2, "Paul");
        var marks = new GridMarks(0, 1, ["c2"], false);

        _grid.DuringRead = () => _grid.WriteRunning = true;
        var writing = await Editing.FillAsync(marks, CellFill.Value("X"));
        _grid.WriteRunning = false;
        var tracker = _grid.Changes;
        _grid.DuringRead = () => _grid.Changes = new ChangeTracker(Kunden); // a new structure, or locked again
        var replaced = await Editing.FillAsync(marks, CellFill.Value("X"));

        Assert.StartsWith("Änderungen dieses Workspaces werden gerade geschrieben", writing.Error);
        Assert.Equal("Zeile nicht geladen", replaced.Error);
        Assert.False(tracker!.HasChanges);
        Assert.False(_grid.Changes!.HasChanges);
    }

    [Fact]
    public async Task Marked_cells_whose_gap_no_longer_joins_the_loaded_rows_get_nothing()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        _grid.Database[1] = Row(7, "Neu"); // committed in front meanwhile: the database has another row at index 1
        _grid.Database[2] = Row(2, "Paul");

        var result = await Editing.FillAsync(new GridMarks(0, 2, ["c2"], false), CellFill.Value("X"));

        Assert.Equal(GridText.Marks_Shifted, result.Error);
        Assert.False(_grid.Changes!.HasChanges);
    }

    /// <summary>Code review R11 #4: nothing loaded in or next to the marked range could check the read – it gets nothing.</summary>
    [Fact]
    public async Task Marked_cells_with_nothing_loaded_in_or_next_to_them_get_nothing()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Database[5] = Row(6, "Neu");
        _grid.Database[6] = Row(7, "Alt");

        var result = await Editing.FillAsync(new GridMarks(5, 6, ["c2"], false), CellFill.Value("X"));

        Assert.Equal(GridText.Marks_NotLoaded, result.Error);
        Assert.Empty(_grid.Reads);
        Assert.False(_grid.Changes!.HasChanges);
    }

    [Fact]
    public async Task Only_changed_rows_still_at_their_index_are_drawn_and_looked_up()
    {
        _grid.Rows[0] = Row(1, "Peter");
        _grid.Rows[1] = Row(2, "Paul");
        _grid.Rows[2] = Row(3, "Mary");
        _grid.Database[2] = Row(3, "Mary"); // the read joins the range as it was marked
        _grid.Database[3] = Row(4, "Anna");
        _grid.Changes!.Delete(_grid.Rows[1]);
        _grid.DuringRead = () => _grid.Rows[2] = Row(9, "Other"); // sorted while the gap was read

        var result = await Editing.FillAsync(new GridMarks(0, 3, ["c2"], false), CellFill.Value("X"));

        Assert.Null(result.Error);
        Assert.Equal([0], result.Rows.Select(u => u.RowIndex)); // row 2 is deleted, index 2 holds another row, row 4 is not loaded
        Assert.Equal(3, _grid.Queued.Count);
    }

    [Fact]
    public void The_notice_says_what_was_set_and_what_was_left_out()
    {
        var result = new CellFillResult(1_234, [new SkippedColumn(1, "LFD", "Identity-Spalte – Oracle vergibt den Wert.")], 2, 1, null);

        Assert.Equal(
            $"{1_234.ToString("N0", CultureInfo.CurrentCulture)} Zellen gesetzt. 2 Zeilen ausgelassen: zum Löschen markiert. 1 Zelle ausgelassen: eine Zahl mit mehr als 28 Stellen. "
            + "LFD unverändert: Identity-Spalte – Oracle vergibt den Wert.",
            FillNotice.Text(result));
        Assert.Equal("Keine Zelle gesetzt.", FillNotice.Text(new CellFillResult(0, [], 0, 0, null)));
    }

    private sealed class FakeGrid : IEditableGrid
    {
        /// <summary>Rows not loaded, by grid index, as a read returns them; a read returns loaded rows (<see cref="Rows"/>) as they are.</summary>
        public Dictionary<int, RowData> Database { get; } = [];

        public List<(int Start, int Count)> Reads { get; } = [];

        public int? AllRows { get; set; }

        /// <summary>Runs while a read is on its way (a write starting, a reload).</summary>
        public Action? DuringRead { get; set; }

        public Task<IReadOnlyList<RowData>?> RangeRowsAsync(int from, int to, Action<string> refused, bool all) =>
            CellCopies.RowsAsync(RowAt, ReadRowsAsync, from, to, refused, CancellationToken.None, all: all);

        private Task<IReadOnlyList<RowData>?> ReadRowsAsync(int start, int count, CancellationToken cancellationToken)
        {
            Reads.Add((start, count));
            DuringRead?.Invoke();
            return Task.FromResult<IReadOnlyList<RowData>?>([.. Enumerable.Range(start, count).Select(i => Database.GetValueOrDefault(i) ?? Rows.GetValueOrDefault(i)).OfType<RowData>()]);
        }

        public ChangeTracker? Changes { get; set; } = new(Kunden);

        public bool WriteRunning { get; set; }

        public Dictionary<int, RowData> Rows { get; } = [];

        public List<IReadOnlyList<object?>> Queued { get; } = [];

        public List<List<GridRowUpdate>> Updated { get; } = [];

        public List<string> Notices { get; } = [];

        public int ChangesMadeCount { get; private set; }

        public int NewRowsSet { get; private set; }

        public bool Current { get; set; } = true;

        public bool IsCurrent(int rowIndex, RowData row) => Current;

        public RowData? RowAt(int rowIndex) => Rows.GetValueOrDefault(rowIndex);

        public int? IndexOf(RowKey key) => Rows.Where(r => r.Value.Key.Equals(key)).Select(r => (int?)r.Key).FirstOrDefault();

        public Dictionary<string, object?> Draw(RowChange? change, IReadOnlyList<object?>? values) => new() { ["change"] = change, ["values"] = values };

        public Task UpdateRowsAsync(List<GridRowUpdate> updates)
        {
            Updated.Add(updates);
            return Task.CompletedTask;
        }

        public Task SetNewRowsAsync()
        {
            NewRowsSet++;
            return Task.CompletedTask;
        }

        public void QueueDisplayNames(IReadOnlyList<object?> values) => Queued.Add(values);

        public void ChangesMade() => ChangesMadeCount++;

        public void Notify(string text, string? masked = null) 
        {
            Notices.Add(text);
            Masked.Add(masked);
        }

        /// <summary>What the notice history keeps on Prod instead, by notice.</summary>
        public List<string?> Masked { get; } = [];

        public string RowNotLoaded => "Zeile nicht geladen";

        public string? CopiedCell { get; set; }
    }
}
