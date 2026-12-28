using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

/// <summary>WP-30: the undo and redo stacks of a transaction (<see cref="WriteLog"/>) and the edit history of a tab.</summary>
public class UndoRedoTests
{
    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [
            new ColumnInfo("ID", "NUMBER", null, true, 10, 0, false, false, null, 0),
            new ColumnInfo("NAME", "VARCHAR2", 20, true, null, null, true, false, null, 0),
            new ColumnInfo("ORT", "VARCHAR2", 20, true, null, null, true, false, null, 0),
        ],
        ["ID"], [], false);

    private static RowData Row(decimal id, string name, string ort = "Bonn") => new(new RowKey.PrimaryKey([id]), [id, name, ort]);

    private static WriteAction Action(string description, WriteActionKind kind = WriteActionKind.Statement, Guid? redoOf = null) =>
        new(Guid.NewGuid(), kind, description, 1, DateTimeOffset.Now) { RedoOf = redoOf, Statements = [new QuerySpec("UPDATE KUNDEN SET NAME = :p0", [])] };

    // ---------- WriteLog ----------

    [Fact]
    public void Taking_back_an_action_takes_every_later_one_along_and_they_become_redoable_oldest_first()
    {
        var log = new WriteLog();
        var (a, b, c) = (Action("a"), Action("b"), Action("c"));
        log.Add(a, "SP1");
        log.Add(b, "SP2");
        log.Add(c, "SP3");

        Assert.Equal("SP2", log.SavepointFor(b.Id, c.Id));
        Assert.Equal([c, b], log.TakeBack(b.Id)); // newest first

        Assert.Equal([a], log.Actions);
        Assert.Equal([b, c], log.Undone); // the next redo first
        Assert.Same(b, log.NextRedo);
    }

    [Fact]
    public void A_later_undo_puts_its_actions_before_the_ones_undone_earlier()
    {
        var log = new WriteLog();
        var (a, b) = (Action("a"), Action("b"));
        log.Add(a, "SP1");
        log.Add(b, "SP2");
        log.TakeBack(b.Id);
        log.TakeBack(a.Id);

        Assert.Empty(log.Actions);
        Assert.Equal([a, b], log.Undone);
    }

    [Fact]
    public void A_redo_keeps_the_later_redos_and_any_other_write_ends_them()
    {
        var log = new WriteLog();
        var (a, b) = (Action("a"), Action("b"));
        log.Add(a, "SP1");
        log.Add(b, "SP2");
        log.TakeBack(a.Id);

        var redoneA = Action("a", redoOf: log.CheckRedo(a.Id).Origin);
        log.Add(redoneA, "SP3");
        Assert.Equal([b], log.Undone);
        Assert.Equal(a.Id, redoneA.Origin);

        log.Add(Action("new"), "SP4");
        Assert.Empty(log.Undone);
    }

    [Fact]
    public void A_write_redone_twice_still_names_the_first_of_its_line()
    {
        var log = new WriteLog();
        var a = Action("a");
        log.Add(a, "SP1");
        log.TakeBack(a.Id);
        var again = Action("a", redoOf: log.CheckRedo(a.Id).Origin);
        log.Add(again, "SP2");
        log.TakeBack(again.Id);
        var third = Action("a", redoOf: log.CheckRedo(again.Id).Origin);

        Assert.Equal(a.Id, third.Origin);
    }

    [Fact]
    public void Only_the_next_redo_is_allowed()
    {
        var log = new WriteLog();
        var (a, b) = (Action("a"), Action("b"));
        log.Add(a, "SP1");
        log.Add(b, "SP2");
        log.TakeBack(a.Id);

        Assert.Throws<RefusedException>(() => log.CheckRedo(b.Id));
        Assert.Same(a, log.CheckRedo(a.Id));
    }

    [Fact]
    public void Taking_back_is_refused_for_an_action_no_longer_open_or_when_something_was_written_unseen()
    {
        var log = new WriteLog();
        var (a, b) = (Action("a"), Action("UPDATE ORDERS"));
        log.Add(a, "SP1");

        Assert.Throws<RefusedException>(() => log.SavepointFor(Guid.NewGuid(), a.Id));
        log.Add(b, "SP2");
        var refused = Assert.Throws<RefusedException>(() => log.SavepointFor(a.Id, a.Id)); // b would go along unseen
        Assert.Contains("UPDATE ORDERS", refused.Message);
    }

    [Fact]
    public void Clear_ends_actions_and_redo()
    {
        var log = new WriteLog();
        var a = Action("a");
        log.Add(a, "SP1");
        log.Add(Action("b"), "SP2");
        log.TakeBack(log.Actions[1].Id);

        log.Clear();

        Assert.Empty(log.Actions);
        Assert.Empty(log.Undone);
    }

    [Fact]
    public void A_write_action_does_not_print_its_bind_values()
    {
        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Statement, "UPDATE KUNDEN", 1, DateTimeOffset.Now)
        {
            Statements = [new QuerySpec("UPDATE KUNDEN SET NAME = :p0", [new QueryParameter("p0", "Geheim", OracleTypeHint.Varchar2)])],
        };

        Assert.DoesNotContain("Geheim", action.ToString());
        Assert.Contains("UPDATE KUNDEN", action.ToString());
    }

    // ---------- ChangeTracker: edit history ----------

    [Fact]
    public void Cell_edits_are_undone_and_redone_one_by_one()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        tracker.SetValue(row, 2, "Köln");
        tracker.SetValue(row, 1, "Schulz");

        tracker.UndoEdit();
        Assert.Equal("Müller", tracker.Find(row.Key)!.ValueOf(1));
        Assert.Equal("Köln", tracker.Find(row.Key)!.ValueOf(2));

        tracker.UndoEdit();
        tracker.UndoEdit();
        Assert.Null(tracker.Find(row.Key)); // nothing pending, the row is not tracked any more
        Assert.False(tracker.CanUndoEdit);

        tracker.RedoEdit();
        Assert.Equal("Müller", tracker.Find(row.Key)!.ValueOf(1));
        Assert.Equal("Bonn", tracker.Find(row.Key)!.ValueOf(2));
        Assert.True(tracker.CanRedoEdit);
    }

    [Fact]
    public void A_new_edit_ends_redo_and_an_edit_that_changes_nothing_is_not_remembered()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        tracker.UndoEdit();
        Assert.True(tracker.CanRedoEdit);

        tracker.SetValue(row, 1, "Meier"); // the loaded value: nothing pending, no step
        Assert.True(tracker.CanRedoEdit);
        Assert.False(tracker.CanUndoEdit);

        tracker.SetValue(row, 2, "Köln");
        Assert.False(tracker.CanRedoEdit);
    }

    [Fact]
    public void New_rows_deletions_and_discards_are_steps_of_the_history()
    {
        var tracker = new ChangeTracker(Kunden);
        var first = tracker.AddRow();
        tracker.SetValue(first, 1, "Neu 1");
        var second = tracker.AddRow();
        var loaded = Row(7, "Alt");
        tracker.Delete(loaded);
        tracker.DiscardPending();
        Assert.Equal(0, tracker.PendingCount);

        tracker.UndoEdit(); // the discard
        Assert.Equal([first, second], tracker.NewRows);
        Assert.Equal(ChangeStage.Pending, tracker.Find(loaded.Key)!.Deleted);
        Assert.Equal("Neu 1", first.ValueOf(1));

        tracker.UndoEdit(); // the deletion
        Assert.Null(tracker.Find(loaded.Key));

        tracker.Delete(second); // a new row that was never inserted disappears – and comes back at its place
        tracker.UndoEdit();
        Assert.Equal([first, second], tracker.NewRows);
    }

    [Fact]
    public void Discarding_one_cell_keeps_the_other_pending_cells_and_is_undone()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        tracker.SetValue(row, 2, "Köln");
        var change = tracker.Find(row.Key)!;

        tracker.Revert(change, 1);
        Assert.Equal([2], change.PendingColumns);

        tracker.UndoEdit();
        Assert.Equal("Müller", change.ValueOf(1));
    }

    [Fact]
    public void A_write_ends_the_edit_history()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier"), 1, "Müller");

        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        Assert.False(tracker.CanUndoEdit);

        tracker.SetValue(Row(2, "Lang"), 1, "Kurz");
        tracker.UndoFlush(batch);
        Assert.False(tracker.CanUndoEdit);
    }

    [Fact]
    public void The_pending_kind_of_a_row()
    {
        var tracker = new ChangeTracker(Kunden);
        var changed = Row(1, "Meier");
        var deleted = Row(2, "Weg");
        tracker.SetValue(changed, 1, "Müller");
        tracker.Delete(deleted);
        var added = tracker.AddRow();

        Assert.Equal(OperationKind.Update, tracker.Find(changed.Key)!.PendingKind);
        Assert.Equal(OperationKind.Delete, tracker.Find(deleted.Key)!.PendingKind);
        Assert.Equal(OperationKind.Insert, added.PendingKind);

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = new RowKey.RowId("AAA") });
        Assert.Null(tracker.Find(changed.Key)!.PendingKind);
    }

    /// <summary>
    /// Review of WP-99 M3: edits made as one (an agent's proposal) that fail – by a problem or by throwing – leave the rows and the
    /// history as they were; discarding afterwards was a step of its own that Ctrl+Z took back into the half-made edits.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Edits_made_all_or_none_that_fail_leave_rows_and_history_as_they_were(bool throws)
    {
        var tracker = new ChangeTracker(Kunden);
        var meier = Row(1, "Meier");
        tracker.SetValue(meier, 1, "Müller"); // the user's own edit before

        var problems = new List<string>();
        var call = () => problems.AddRange(tracker.AllOrNone(t =>
        {
            t.SetValue(meier, 2, "Köln");
            t.Delete(Row(2, "Weg"));
            var added = t.AddRow();
            t.SetValue(added, 0, "3");
            return throws ? throw new InvalidOperationException("half-way") : ["no row with the key 4"];
        }));
        if (throws)
        {
            Assert.Throws<InvalidOperationException>(call);
        }
        else
        {
            call();
            Assert.Equal(["no row with the key 4"], problems);
        }

        Assert.Equal(1, tracker.PendingCount);
        Assert.Empty(tracker.NewRows);
        Assert.Null(tracker.Find(Row(2, "Weg").Key));
        Assert.Equal([1], tracker.Find(meier.Key)!.PendingColumns); // ORT as loaded again
        Assert.Single(tracker.UndoEdit()); // the user's own edit, still undoable
        Assert.Equal(0, tracker.PendingCount);
        Assert.False(tracker.CanUndoEdit);
    }

    [Fact]
    public void Edits_made_all_or_none_without_a_problem_stay_each_its_own_step()
    {
        var tracker = new ChangeTracker(Kunden);

        Assert.Empty(tracker.AllOrNone(t =>
        {
            t.SetValue(Row(1, "Meier"), 1, "Müller");
            t.Delete(Row(2, "Weg"));
            return [];
        }));

        Assert.Equal(2, tracker.PendingCount);
        tracker.UndoEdit();
        Assert.Equal(1, tracker.PendingCount);
    }

    // ---------- ChangeTracker: redo of a grid write ----------

    [Fact]
    public void A_write_taken_back_is_pending_as_undone_until_its_rows_are_edited()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        var added = tracker.AddRow();
        tracker.SetValue(added, 1, "Neu");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = new RowKey.RowId("AAA") });
        tracker.UndoFlush(batch);

        Assert.True(tracker.IsPendingAsUndone(batch));
        Assert.Equal(2, tracker.PendingOperations(batch).Count);

        tracker.SetValue(row, 2, "Köln"); // another cell of the same row: the write would no longer be the same
        Assert.False(tracker.IsPendingAsUndone(batch));

        tracker.UndoEdit(); // Ctrl+Z brings it back
        Assert.True(tracker.IsPendingAsUndone(batch));

        tracker.Delete(added);
        Assert.False(tracker.IsPendingAsUndone(batch));
    }

    /// <summary>Review 3.86.0, C2: nothing noticed when the redo of a written delete left the delete out – the row stayed in the database without a word.</summary>
    [Fact]
    public void A_delete_taken_back_is_among_the_operations_of_its_redo()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.Delete(row);
        tracker.SetValue(Row(2, "Lang"), 1, "Kurz");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(batch);

        var again = tracker.PendingOperations(batch);

        Assert.Equal([(OperationKind.Delete, row.Key), (OperationKind.Update, new RowKey.PrimaryKey([2m]))], again.Select(o => (o.Kind, o.Key)));
        Assert.Equal(new Dictionary<int, object?> { [0] = 1m, [1] = "Meier", [2] = "Bonn" }, again[0].Expected); // the whole row, as the first time
    }

    /// <summary>
    /// R4a: two writes of one row taken back together left both their values pending; the redo of the first compared them
    /// with its own and was refused for good – and would have written the second's values with it.
    /// </summary>
    [Fact]
    public void Two_writes_of_one_row_taken_back_together_are_redone_one_after_the_other()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        var first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(row, 1, "Schmidt");
        tracker.SetValue(row, 2, "Köln");
        var second = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(second);
        tracker.UndoFlush(first);

        Assert.True(tracker.IsPendingAsUndone(first));
        var redoFirst = Assert.Single(tracker.PendingOperations(first));
        Assert.Equal(new Dictionary<int, object?> { [1] = "Müller" }, redoFirst.Values);
        Assert.Equal(new Dictionary<int, object?> { [1] = "Meier", [2] = "Bonn" }, redoFirst.Expected); // also what the second one will change: only now can somebody else have
        tracker.MarkFlushed([redoFirst], new Dictionary<Guid, RowKey>());

        var change = tracker.Find(row.Key)!;
        Assert.Equal(["NAME", "ORT"], change.PendingColumns.Order().Select(c => Kunden.Columns[c].Name)); // the second write's values wait
        Assert.True(tracker.IsPendingAsUndone(second));
        var redoSecond = Assert.Single(tracker.PendingOperations(second));
        Assert.Equal(new Dictionary<int, object?> { [1] = "Schmidt", [2] = "Köln" }, redoSecond.Values);
        Assert.Equal(new Dictionary<int, object?> { [1] = "Müller", [2] = "Bonn" }, redoSecond.Expected);
        tracker.MarkFlushed([redoSecond], new Dictionary<Guid, RowKey>());

        Assert.Equal(0, tracker.PendingCount);
    }

    /// <summary>R4a: undoing a write took back a delete marked after it, silently.</summary>
    [Fact]
    public void Undoing_a_write_keeps_a_delete_marked_after_it()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Meier");
        tracker.SetValue(row, 1, "Müller");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.Delete(row);

        tracker.UndoFlush(batch);

        var change = tracker.Find(row.Key)!;
        Assert.Equal(ChangeStage.Pending, change.Deleted);
        Assert.Equal(OperationKind.Delete, change.PendingKind);
    }

    [Fact]
    public void The_operations_of_a_write_taken_back_leave_other_pending_rows_out()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier"), 1, "Müller");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(Row(2, "Lang"), 1, "Kurz");
        tracker.UndoFlush(batch);

        var operations = tracker.PendingOperations(batch);

        Assert.Equal(new RowKey.PrimaryKey([1m]), Assert.Single(operations).Key);
        Assert.Equal(2, tracker.PendingOperations().Count);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A1: a new row marked for deletion whose INSERT was taken back was shown as deleted, and the next write
    /// inserted it.
    /// </summary>
    [Theory]
    [InlineData(false)] // the delete still pending
    [InlineData(true)] // the delete written, both writes taken back
    public void A_new_row_deleted_and_no_longer_inserted_is_not_written_again(bool deleteWritten)
    {
        var tracker = new ChangeTracker(Kunden);
        var added = tracker.AddRow();
        tracker.SetValue(added, 0, "7");
        tracker.SetValue(added, 1, "Neu");
        var row = Row(7, "Neu");
        var insert = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = row.Key });
        tracker.Delete(row);
        var delete = deleteWritten ? tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>()) : null;
        if (delete is not null)
        {
            tracker.UndoFlush(delete);
        }

        tracker.UndoFlush(insert);

        Assert.Empty(tracker.PendingOperations());
        Assert.Equal(0, tracker.PendingCount);
        Assert.Empty(tracker.PendingRows());
        Assert.Equal(0, tracker.PendingIn([0, 1]));
        Assert.Empty(tracker.NewRows); // nowhere to be seen: neither in the database nor wanted there

        // Both redos still go, one after the other.
        Assert.True(tracker.IsPendingAsUndone(insert));
        var again = tracker.PendingOperations(insert);
        Assert.Equal(OperationKind.Insert, Assert.Single(again).Kind);
        tracker.MarkFlushed(again, new Dictionary<Guid, RowKey> { [added.Id] = row.Key });
        Assert.Equal(OperationKind.Delete, Assert.Single(tracker.PendingOperations()).Kind);
        Assert.True(delete is null || tracker.IsPendingAsUndone(delete));
    }

    [Fact]
    public void A_new_row_deleted_and_no_longer_inserted_goes_once_nothing_can_be_redone()
    {
        var tracker = new ChangeTracker(Kunden);
        var added = tracker.AddRow();
        var row = Row(7, "Neu");
        var insert = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = row.Key });
        tracker.Delete(row);
        tracker.UndoFlush(insert);
        tracker.KeepAsUndone([insert]);
        Assert.True(tracker.HasChanges);

        tracker.KeepAsUndone([]);

        Assert.False(tracker.HasChanges);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A8: taken back, new rows stood in reverse – written again, a row came before the one it points to
    /// (ORA-02291).
    /// </summary>
    [Fact]
    public void New_rows_taken_back_stand_in_the_order_they_were_added()
    {
        var tracker = new ChangeTracker(Kunden);
        var added = Enumerable.Range(1, 3).Select(_ => tracker.AddRow()).ToList();
        var first = Flush();
        added.AddRange([tracker.AddRow(), tracker.AddRow()]);
        var second = Flush();
        var last = tracker.AddRow(); // not written yet

        tracker.UndoFlush(second); // newest first, as the rollback goes
        tracker.UndoFlush(first);

        Assert.Equal([.. added, last], tracker.NewRows);
        Assert.Equal([.. added, last], tracker.PendingOperations().Select(o => o.Change));

        FlushBatch Flush()
        {
            var operations = tracker.PendingOperations();
            return tracker.MarkFlushed(operations, operations.ToDictionary(o => o.Change.Id, _ => (RowKey)new RowKey.PrimaryKey([Guid.NewGuid()])));
        }
    }
}
