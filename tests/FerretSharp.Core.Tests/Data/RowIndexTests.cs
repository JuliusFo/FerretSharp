using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

/// <summary>
/// Review 3.76.0 structure, A12: the key book of the tracker (<see cref="RowIndex"/>) holds every change exactly once – keys
/// move with written key changes, a deleted row's key is taken over and given back. Before, the dictionary was written at
/// eleven places of the tracker, and one of them took a key back from the row that had it (B1).
/// </summary>
public class RowIndexTests
{
    private static ColumnInfo Col(string name, string type, int? precision = null, bool nullable = true) =>
        new(name, type, type == "VARCHAR2" ? 20 : null, true, precision, precision is null ? null : 0, nullable, false, null, 0);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [Col("ID", "NUMBER", 10, nullable: false), Col("NAME", "VARCHAR2")],
        ["ID"], [], false);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name]);

    private static RowKey Key(decimal id) => new RowKey.PrimaryKey([id]);

    [Fact]
    public void Every_change_is_counted_once_through_key_moves_writes_taken_back_and_edits_taken_back()
    {
        var tracker = new ChangeTracker(Kunden);
        var steps = new List<string>();

        void Step(string what, Action action)
        {
            action();
            steps.Add(what);
            var changes = tracker.Changes.ToList();
            Assert.True(changes.Count == changes.Distinct().Count(), $"a change counted twice after: {string.Join(" → ", steps)}");
            Assert.All(changes.Where(c => !c.IsNew || c.IsInserted), c => Assert.True(tracker.Tracks(c)));
        }

        Step("delete row 3, move row 1 onto key 3", () =>
        {
            tracker.Delete([Row(3, "C")]);
            tracker.SetValue(Row(1, "A"), 0, "3");
        });
        var moved = tracker.Find(Key(1))!;
        FlushBatch? first = null;
        Step("write both", () => first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [moved.Id] = Key(3) }));
        Assert.Same(moved, tracker.Find(Key(3)));

        Step("edit the moved row and a new row", () =>
        {
            tracker.SetValue(Row(3, "A"), 1, "AA");
            tracker.SetValue(tracker.AddRow(), 0, "9");
        });
        Step("edits made as one that fail", () => tracker.AllOrNone(t =>
        {
            t.SetValue(Row(2, "B"), 1, "X");
            return ["no row with the key 4"];
        }));
        Step("take the edits back and apply them again", () =>
        {
            tracker.UndoEdit();
            tracker.UndoEdit();
            tracker.RedoEdit();
        });
        FlushBatch? second = null;
        Step("write the rest", () => second = tracker.MarkFlushed(
            tracker.PendingOperations(), tracker.NewRows.ToDictionary(n => n.Id, _ => Key(9))));
        Step("take both writes back", () =>
        {
            tracker.UndoFlush(second!);
            tracker.UndoFlush(first!);
        });
        Assert.Same(moved, tracker.Find(Key(1)));
        Step("revert the moved row", () => tracker.Revert([moved.Key]));
        Step("the transaction ended outside the grid", () => tracker.ForgetFlushed());
        Step("commit", () => tracker.Clear(committed: true));

        Assert.False(tracker.HasChanges);
    }
}
