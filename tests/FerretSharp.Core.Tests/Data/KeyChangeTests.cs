using FerretSharp.Testing;
using System.Text.RegularExpressions;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

/// <summary>Changing the primary key of loaded rows (ADR 0007 addendum): the write, the tracker, undo and redo, the references.</summary>
public class KeyChangeTests
{
    private static ColumnInfo Col(string name, string type, int? precision = null, bool nullable = true) =>
        new(name, type, type == "VARCHAR2" ? 20 : null, true, precision, precision is null ? null : 0, nullable, false, null, 0);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [Col("ID", "NUMBER", 10, nullable: false), Col("NAME", "VARCHAR2"), Col("ORT", "VARCHAR2")],
        ["ID"], [], false);

    private static readonly TableRef KundenRef = new("APP", "KUNDEN");

    private static readonly ForeignKeyInfo AuftragKunde =
        new("FK_AUFTRAG_KUNDE", new TableRef("APP", "AUFTRAG"), ["KUNDE_ID"], KundenRef, ["ID"], FkSource.Declared);

    private static readonly ForeignKeyInfo NotizKunde =
        new("NOTIZ_KUNDE", new TableRef("APP", "NOTIZ"), ["KUNDE"], KundenRef, ["ID"], FkSource.ClrModel);

    /// <summary>A relationship into another column than the key: a change of the key alone does not concern it.</summary>
    private static readonly ForeignKeyInfo ByName =
        new("BRIEF_NAME", new TableRef("APP", "BRIEF"), ["EMPFAENGER"], KundenRef, ["NAME"], FkSource.ClrModel);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name, "Bonn"]);

    private static RowKey Key(decimal id) => new RowKey.PrimaryKey([id]);

    // ---------- tracker ----------

    [Fact]
    public void The_key_of_a_loaded_row_can_be_edited_and_is_written_by_the_old_key()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");

        var result = tracker.SetValue(row, 0, "7");

        Assert.True(result.IsValid);
        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal(Key(1), update.Key);
        Assert.Equal(7m, update.Values[0]);
        Assert.Equal(1m, update.Expected[0]);
    }

    [Fact]
    public void After_the_write_the_row_goes_on_with_its_new_key()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");
        tracker.SetValue(row, 0, "7");
        var change = tracker.Find(row.Key)!;

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });

        Assert.Null(tracker.Find(Key(1)));
        Assert.Same(change, tracker.Find(Key(7)));
        Assert.Equal(1, tracker.FlushedCount);
        Assert.Equal(7m, change.ValueOf(0));

        // The reloaded row (found by its new key) is edited further: written by the new key, compared with the new value.
        tracker.SetValue(new RowData(Key(7), [7m, "Müller", "Bonn"]), 1, "Meier");
        var next = Assert.Single(tracker.PendingOperations());
        Assert.Equal(Key(7), next.Key);
        Assert.Same(change, next.Change);
    }

    /// <summary>
    /// Review WP-94, second pass B: after a PL/SQL block ended the transaction, nobody knows whether the row has its new key
    /// (committed) or its old one (rolled back) – its pending edits would hang on a key the reloaded row may not have.
    /// </summary>
    [Fact]
    public void A_written_key_change_with_pending_edits_is_dropped_when_the_transaction_ended_outside()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");
        tracker.SetValue(row, 0, "7");
        var change = tracker.Find(row.Key)!;
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });
        tracker.SetValue(new RowData(Key(7), [7m, "Müller", "Bonn"]), 1, "Meier");
        tracker.SetValue(Row(2, "Schulz"), 1, "Schultz");

        var dropped = tracker.ForgetFlushed();

        Assert.Equal(1, dropped);
        Assert.Null(tracker.Find(Key(7)));
        Assert.Null(tracker.Find(Key(1)));
        Assert.Equal(1, tracker.PendingCount); // row 2
        Assert.Equal(0, tracker.FlushedCount);
    }

    [Fact]
    public void Undoing_the_write_gives_the_row_its_old_key_back_and_a_redo_writes_the_change_again()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");
        tracker.SetValue(row, 0, "7");
        var change = tracker.Find(row.Key)!;
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });

        tracker.UndoFlush(batch);

        Assert.Null(tracker.Find(Key(7)));
        Assert.Same(change, tracker.Find(Key(1)));
        Assert.Equal(0, tracker.FlushedCount);
        Assert.True(tracker.IsPendingAsUndone(batch));
        var redo = Assert.Single(tracker.PendingOperations(batch));
        Assert.Equal(Key(1), redo.Key);
        Assert.Equal(7m, redo.Values[0]);

        tracker.MarkFlushed([redo], new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });
        Assert.Same(change, tracker.Find(Key(7)));
        Assert.Null(tracker.Find(Key(1)));
    }

    [Fact]
    public void Two_writes_of_the_key_are_taken_back_newest_first()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Müller"), 0, "7");
        var change = tracker.Find(Key(1))!;
        var first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });
        tracker.SetValue(new RowData(Key(7), [7m, "Müller", "Bonn"]), 0, "9");
        var second = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(9) });

        tracker.UndoFlush(second);
        Assert.Same(change, tracker.Find(Key(7)));
        Assert.Null(tracker.Find(Key(9)));

        tracker.UndoFlush(first);
        Assert.Same(change, tracker.Find(Key(1)));
        Assert.Null(tracker.Find(Key(7)));
        Assert.Equal(9m, Assert.Single(tracker.PendingOperations()).Values[0]); // the newest value stays pending
    }

    /// <summary>
    /// Review of `small-pk-edit`, 5: a row deleted and its key taken by another row in the same write (or inserted again) pushed
    /// the written delete out of the tracker – one written change too few, missing in the change overview.
    /// </summary>
    [Fact]
    public void A_written_delete_whose_key_another_row_takes_stays_counted_and_comes_back_on_undo()
    {
        var tracker = new ChangeTracker(Kunden);
        var gone = Row(3, "Weg");
        tracker.Delete(gone);
        tracker.SetValue(Row(1, "Müller"), 0, "3");
        var moved = tracker.Find(Key(1))!;
        var deleted = tracker.Find(Key(3))!;

        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [moved.Id] = Key(3) });

        Assert.Equal(2, tracker.FlushedCount);
        Assert.Contains(deleted, tracker.Changes);
        Assert.Same(moved, tracker.Find(Key(3))); // the row the grid shows under that key

        tracker.UndoFlush(batch);
        Assert.Same(deleted, tracker.Find(Key(3)));
        Assert.Same(moved, tracker.Find(Key(1)));
        Assert.Equal(2, tracker.PendingCount);

        // The same for a new row with the deleted row's key.
        tracker.DiscardPending();
        tracker.Delete(gone);
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        var added = tracker.AddRow();
        tracker.SetValue(added, 0, "3");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = Key(3) });
        Assert.Equal(2, tracker.FlushedCount);
    }

    /// <summary>Review of `small-pk-edit`, 11: a new row that takes a key some row moved away from is that key's row now.</summary>
    [Fact]
    public void A_key_a_row_moved_away_from_belongs_to_a_row_inserted_with_it()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Müller"), 0, "3");
        var moved = tracker.Find(Key(1))!;
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [moved.Id] = Key(3) });
        Assert.Equal(Key(3), tracker.KeyNow(Key(1)));
        tracker.Clear(); // committed

        var added = tracker.AddRow();
        tracker.SetValue(added, 0, "1");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = Key(1) });
        tracker.Clear();

        Assert.Equal(Key(1), tracker.KeyNow(Key(1)));
    }

    [Fact]
    public void A_value_for_many_rows_may_go_into_the_key_too()
    {
        var tracker = new ChangeTracker(Kunden);

        var result = tracker.SetCells([Row(1, "A"), Row(2, "B")], [0], CellFill.Value("5"));

        Assert.Null(result.Error);
        Assert.Empty(result.Columns);
        Assert.Equal(2, result.Cells); // Oracle refuses the second one as a duplicate key when it is written
        Assert.Null(ChangeTracker.FillUnavailable(Kunden, Kunden.Columns[0]));
    }

    // ---------- DML ----------

    [Fact]
    public void An_update_of_the_key_returns_the_rowid_to_read_the_new_key_by()
    {
        var spec = DmlBuilder.Update(Kunden, Key(1), new Dictionary<int, object?> { [0] = 7m, [1] = "Meier" });

        Assert.Equal(
            "UPDATE \"APP\".\"KUNDEN\"\n   SET \"ID\" = :v0,\n       \"NAME\" = :v1\n WHERE \"ID\" = :k0\nRETURNING ROWID INTO :p_rowid",
            spec.Sql);
        var output = spec.Parameters.Single(p => p.Output);
        Assert.Equal((DmlBuilder.RowIdOutput, OracleTypeHint.RowId), (output.Name, output.Type));
        Assert.Equal(spec.Parameters.Select(p => p.Name).Order(), Regex.Matches(spec.Sql, @":(\w+)").Select(m => m.Groups[1].Value).Order());
        Assert.True(OracleSession.IsWriteStatement(spec.Sql));
    }

    [Fact]
    public void Other_updates_return_nothing()
    {
        Assert.DoesNotContain("RETURNING", DmlBuilder.Update(Kunden, Key(1), new Dictionary<int, object?> { [1] = "Meier" }).Sql);

        // A key that is not enforced does not find the rows (ROWID does): changing it changes no row's identity.
        var notEnforced = Kunden with { PrimaryKeyEnforced = false };
        Assert.False(DmlBuilder.ChangesKey(notEnforced, [0]));
    }

    [Fact]
    public void Edits_taken_back_as_a_whole_leave_a_written_key_with_the_row_that_took_it_over()
    {
        // Review 3.76.0 structure, B1: a failed agent proposal put every row back – also the written delete kept aside, and
        // it took the key back from the row that has it now in the database.
        var tracker = new ChangeTracker(Kunden);
        tracker.Delete(Row(3, "C"));
        tracker.SetValue(Row(1, "A"), 0, "3");
        var moved = tracker.Find(Key(1))!;
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [moved.Id] = Key(3) });
        Assert.Same(moved, tracker.Find(Key(3)));

        var problems = tracker.AllOrNone(t =>
        {
            t.SetValue(Row(2, "B"), 1, "X");
            return ["no row with the key 4"];
        });

        Assert.Single(problems);
        Assert.Same(moved, tracker.Find(Key(3)));
        Assert.Equal(2, tracker.Changes.Distinct().Count());
        Assert.Equal(2, tracker.Changes.Count());
    }

    // ---------- references ----------

    [Fact]
    public void Only_updates_of_the_key_are_key_changes()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "A"), 0, "7");
        tracker.SetValue(Row(2, "B"), 1, "C");
        tracker.Delete(Row(3, "D"));

        var change = Assert.Single(KeyChanges.Of(Kunden, tracker.PendingOperations()));
        Assert.Equal(Key(1), change.Key);
    }

    [Fact]
    public void References_look_for_the_old_keys_along_every_relationship_into_the_changed_columns()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "A"), 0, "7");
        tracker.SetValue(Row(2, "B"), 0, "8");
        var changes = KeyChanges.Of(Kunden, tracker.PendingOperations());

        var jumps = KeyChanges.References(Kunden, changes, [AuftragKunde, ByName, NotizKunde]);

        Assert.Equal(["FK_AUFTRAG_KUNDE", "NOTIZ_KUNDE"], jumps.Select(j => j.ForeignKey.Name));
        var filter = Assert.Single(jumps[0].Filters);
        Assert.Equal(("KUNDE_ID", FilterOperator.In), (filter.Column, filter.Op));
        Assert.Equal(["1", "2"], filter.Values); // the keys the rows still have in the database
        Assert.Equal(new TableRef("APP", "NOTIZ"), jumps[1].Table);
    }

    [Fact]
    public void A_key_written_before_is_looked_for_as_written()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "A"), 0, "7");
        var change = tracker.Find(Key(1))!;
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(7) });
        tracker.SetValue(new RowData(Key(7), [7m, "A", "Bonn"]), 0, "9");

        var jump = Assert.Single(KeyChanges.References(Kunden, KeyChanges.Of(Kunden, tracker.PendingOperations()), [AuftragKunde]));

        Assert.Equal("KUNDE_ID = 7", jump.Condition);
    }

    /// <summary>
    /// Review of `small-pk-edit`, 2: a key that is not enforced finds no row (ROWID does), but relationships without a constraint
    /// point to it all the same – its change was written without a look at them.
    /// </summary>
    [Fact]
    public void A_key_that_is_not_enforced_is_a_key_change_too()
    {
        var notEnforced = Kunden with { PrimaryKeyEnforced = false };
        var tracker = new ChangeTracker(notEnforced);
        tracker.SetValue(new RowData(new RowKey.RowId("AAA"), [1m, "A", "Bonn"]), 0, "7");

        var jump = Assert.Single(KeyChanges.References(notEnforced, KeyChanges.Of(notEnforced, tracker.PendingOperations()), [NotizKunde]));

        Assert.Equal("KUNDE = 1", jump.Condition);
    }

    /// <summary>
    /// Review of `small-pk-edit`, 6: a row inserted in this transaction is looked for by the key Oracle stored (a trigger filled
    /// it), not by what was typed (nothing).
    /// </summary>
    [Fact]
    public void A_row_inserted_in_the_transaction_is_looked_for_by_its_stored_key()
    {
        var tracker = new ChangeTracker(Kunden);
        var added = tracker.AddRow();
        tracker.SetValue(added, 1, "Neu"); // the key is left to the trigger
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = Key(9) });
        tracker.SetValue(new RowData(Key(9), [9m, "Neu", null]), 0, "10");

        var jump = Assert.Single(KeyChanges.References(Kunden, KeyChanges.Of(Kunden, tracker.PendingOperations()), [AuftragKunde]));

        Assert.True(jump.IsAvailable, jump.Unavailable);
        Assert.Equal("KUNDE_ID = 9", jump.Condition);
    }

    // Deep review 3.84.0 write path, A4: the LOB editor followed a key that had moved before it opened, or was another row's by then.

    [Fact]
    public void A_key_is_followed_only_through_what_was_written_since()
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        Write(tracker, 1, "5");
        tracker.Clear(); // committed

        Assert.Equal(Key(5), tracker.KeySince(Key(1), opened));
        Assert.Equal(Key(1), tracker.KeySince(Key(1), ChangeTracker.Now)); // another row has key 1 by now

        Write(tracker, 5, "7"); // and moved on, in the next transaction
        Assert.Equal(Key(7), tracker.KeySince(Key(1), opened));
    }

    [Fact]
    public void After_a_rollback_a_row_is_found_under_the_key_it_was_loaded_with()
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        Write(tracker, 1, "5");
        tracker.Clear(rolledBack: true);

        Assert.Equal(Key(1), tracker.KeySince(Key(1), opened));
        Assert.Equal(Key(1), tracker.KeyNow(Key(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_key_another_row_took_over_leads_to_the_row_that_had_it(bool takenBack)
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        tracker.SetValue(Row(1, "A"), 0, "9");
        tracker.SetValue(Row(2, "B"), 0, "1");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>
        {
            [tracker.Find(Key(1))!.Id] = Key(9),
            [tracker.Find(Key(2))!.Id] = Key(1),
        });
        if (takenBack)
        {
            tracker.UndoFlush(batch);
        }

        Assert.Equal(Key(takenBack ? 1 : 9), tracker.KeySince(Key(1), opened));
        Assert.Equal(Key(takenBack ? 2 : 1), tracker.KeySince(Key(2), opened));
    }

    /// <summary>A deferred primary key lets two rows swap: what one write moved happened at once, not one after the other.</summary>
    [Fact]
    public void Rows_that_swap_their_keys_are_both_followed()
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        tracker.SetValue(Row(1, "A"), 0, "2");
        tracker.SetValue(Row(2, "B"), 0, "1");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>
        {
            [tracker.Find(Key(1))!.Id] = Key(2),
            [tracker.Find(Key(2))!.Id] = Key(1),
        });

        Assert.Equal((Key(2), Key(1)), (tracker.KeySince(Key(1), opened), tracker.KeySince(Key(2), opened)));

        tracker.UndoFlush(batch);
        Assert.Equal((Key(1), Key(2)), (tracker.KeySince(Key(1), opened), tracker.KeySince(Key(2), opened)));
    }

    [Fact]
    public void A_deleted_row_is_gone_also_when_another_took_its_key()
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        tracker.Delete(Row(1, "A"));
        tracker.SetValue(Row(2, "B"), 0, "1");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [tracker.Find(Key(2))!.Id] = Key(1) });
        Assert.Null(tracker.KeySince(Key(1), opened));

        tracker.UndoFlush(batch);
        Assert.Equal(Key(1), tracker.KeySince(Key(1), opened));
    }

    private static void Write(ChangeTracker tracker, decimal id, string newId)
    {
        tracker.SetValue(Row(id, "Müller"), 0, newId);
        var change = tracker.Find(Key(id))!;
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [change.Id] = Key(decimal.Parse(newId, System.Globalization.CultureInfo.InvariantCulture)) });
    }

    /// <summary>Code review R24, 3: rows that handed their keys on in one write stand elsewhere, although each key is still there.</summary>
    [Theory]
    [InlineData("3")]
    [InlineData("2")] // a deferred primary key: they swap
    public void Rows_that_hand_their_keys_on_count_as_moved(string first)
    {
        var tracker = new ChangeTracker(Kunden);
        var blocks = new RowBlocks();
        blocks.Keep(0, [Row(1, "X"), Row(2, "Y")]);
        tracker.SetValue(Row(1, "X"), 0, first);
        tracker.SetValue(Row(2, "Y"), 0, "1");
        var to = decimal.Parse(first, System.Globalization.CultureInfo.InvariantCulture);
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [tracker.Find(Key(1))!.Id] = Key(to), [tracker.Find(Key(2))!.Id] = Key(1) });

        Assert.Equal(0, blocks.MovedFrom(0, [Row(1, "Y"), Row(to, "X")], tracker.KeysSince));
        Assert.Equal(Key(to), tracker.KeySince(Key(1), blocks.CameAt(0))); // an editor opened before the rows are read again

        blocks.Keep(0, [Row(1, "Y"), Row(to, "X")]);
        Assert.Null(blocks.MovedFrom(0, [Row(1, "Y"), Row(to, "X")], tracker.KeysSince));
    }

    /// <summary>Code review R24, 6: past what is remembered a row counts as gone – never as the one that has its key now.</summary>
    [Fact]
    public void Moves_are_remembered_only_so_far()
    {
        var tracker = new ChangeTracker(Kunden);
        var before = ChangeTracker.Now;
        for (var i = 0; i <= RowIndex.MaxMoves; i++)
        {
            tracker.SetValue(tracker.AddRow(), 0, (100 + i).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var rows = tracker.PendingOperations();
        tracker.MarkFlushed(rows, rows.Select((o, i) => (o.Change.Id, Key(100 + i))).ToDictionary(r => r.Id, r => r.Item2));
        tracker.Clear();
        Assert.Equal(Key(1), tracker.KeySince(Key(1), before));

        Write(tracker, 1, "5");
        Assert.Null(tracker.KeySince(Key(1), before));
        Assert.Equal(Key(5), tracker.KeySince(Key(5), ChangeTracker.Now));
    }

    /// <summary>Second code review R24, N1: each held row looked through every move – seconds on the UI thread after thousands of deletes.</summary>
    [Fact]
    public void Blocks_are_compared_in_a_moment_after_thousands_of_deletes()
    {
        Growth.AssertLinear(
            1000,
            n =>
            {
                var tracker = new ChangeTracker(Kunden);
                var blocks = new RowBlocks();
                var kept = Enumerable.Range(1_000_000, n).Select(i => Row(i, "x")).ToList();
                blocks.Keep(0, kept);
                tracker.Delete([.. Enumerable.Range(1, n).Select(i => Row(i, "x"))]);
                tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
                return (tracker, blocks, kept);
            },
            input => Assert.Null(input.blocks.MovedFrom(0, input.kept, input.tracker.KeysSince)));
    }
}
