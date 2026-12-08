using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

/// <summary>
/// Review 3.76.0 structure, A6: while its workspace writes, a tracker refuses every edit of the user with one text – before,
/// 17 callers checked this themselves, one forgot (B12). What the write itself does stays open.
/// </summary>
public class WriteGateTests
{
    private static ColumnInfo Col(string name, string type, int? precision = null, bool nullable = true) =>
        new(name, type, type == "VARCHAR2" ? 20 : null, true, precision, precision is null ? null : 0, nullable, false, null, 0);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [Col("ID", "NUMBER", 10, nullable: false), Col("NAME", "VARCHAR2")],
        ["ID"], [], false);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name]);

    public static TheoryData<string> Edits =>
    [
        "SetValue", "SetValue of a new row", "SetContent", "SetContent of a new row", "AddRow", "Delete", "Delete of a new row",
        "SetCells", "Revert", "Revert a cell", "DiscardPending", "AllOrNone", "UndoEdit", "RedoEdit", "Restore",
    ];

    [Theory]
    [MemberData(nameof(Edits))]
    public void Every_edit_of_the_user_is_refused_while_the_workspace_writes(string edit)
    {
        var writing = false;
        var tracker = new ChangeTracker(Kunden, new WriteGate(() => writing));
        var added = tracker.AddRow();
        tracker.SetValue(Row(1, "Meier"), 1, "Müller");
        var before = (tracker.PendingCount, tracker.NewRows.Count);
        writing = true;

        var refused = Assert.Throws<RefusedException>(() => Run(tracker, edit, added));

        Assert.Equal(DataText.WorkspaceWriting, refused.Message);
        Assert.Equal(before, (tracker.PendingCount, tracker.NewRows.Count));
    }

    [Fact]
    public void What_the_write_does_stays_open_and_edits_go_on_once_it_is_done()
    {
        var writing = false;
        var tracker = new ChangeTracker(Kunden, new WriteGate(() => writing));
        tracker.SetValue(Row(1, "Meier"), 1, "Müller");
        var operations = tracker.PendingOperations();
        writing = true;

        var batch = tracker.MarkFlushed(operations, new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(batch);
        writing = false;

        Assert.Equal(1, tracker.PendingCount);
        Assert.True(tracker.SetValue(Row(2, "Lang"), 1, "Kurz").IsValid);
    }

    private static void Run(ChangeTracker tracker, string edit, RowChange added)
    {
        var row = Row(1, "Meier");
        _ = edit switch
        {
            "SetValue" => tracker.SetValue(Row(2, "Lang"), 1, "Kurz"),
            "SetValue of a new row" => tracker.SetValue(added, 1, "Neu"),
            "SetContent" => tracker.SetContent(Row(2, "Lang"), 1, "Lang", "Kurz"),
            "SetContent of a new row" => tracker.SetContent(added, 1, "Neu"),
            "AddRow" => tracker.AddRow(),
            "Delete" => Do(() => tracker.Delete([Row(2, "Lang")])),
            "Delete of a new row" => Do(() => tracker.Delete(added)),
            "SetCells" => tracker.SetCells([Row(2, "Lang")], [1], CellFill.Value("Kurz")),
            "Revert" => Do(() => tracker.Revert([row.Key])),
            "Revert a cell" => Do(() => tracker.Revert(tracker.Find(row.Key)!, 1)),
            "DiscardPending" => Do(tracker.DiscardPending),
            "AllOrNone" => tracker.AllOrNone(_ => []),
            "UndoEdit" => tracker.UndoEdit(),
            "RedoEdit" => tracker.RedoEdit(),
            "Restore" => tracker.Restore([new RestoreRow(DiffStatus.Changed, Row(2, "Lang"), Row(2, "Kurz"))]),
            _ => throw new ArgumentOutOfRangeException(nameof(edit)),
        };
    }

    private static object Do(Action action)
    {
        action();
        return true;
    }
}
