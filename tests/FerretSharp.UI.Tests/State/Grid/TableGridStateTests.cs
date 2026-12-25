using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.76.0 structure, A15: what the table grid decided in the component, untested – the columns for grid.js, the
/// values its cell editors start from and check (one flags lookup for stored and typed values, B17), and which held rows it
/// draws again.
/// </summary>
public sealed class TableGridStateTests
{
    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [
            new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new ColumnInfo("NOTE", "VARCHAR2", 500, true, null, null, true, false, null, 2),
            new ColumnInfo("DOC", "CLOB", null, false, null, null, true, false, null, 3),
        ],
        ["ID"], [], false);

    private static readonly TablePresentation Plain = TablePresentation.Plain(Kunden);

    private static RowData Row(decimal id, string? note = null) => new(new RowKey.PrimaryKey([id]), [id, note, null]);

    private static RowBlocks Blocks(params RowData[] rows)
    {
        var blocks = new RowBlocks();
        blocks.Keep(0, rows);
        return blocks;
    }

    [Fact]
    public void A_column_says_key_number_long_text_lob_and_pin_as_the_table_has_them()
    {
        var columns = new TableGridColumns(Kunden, Plain, ColumnHeaderLines.All, [], DisplayNames.None, DisplayColumns.Empty, ["NOTE"]).All();

        Assert.Equal(["c0", "c1", "c2"], columns.Select(c => c.Id));
        Assert.True(columns[0] is { Pk: true, Numeric: true, Pinned: true, Lob: false }); // the key stays pinned
        Assert.True(columns[1] is { Pk: false, Numeric: false, Multiline: true, Pinned: true, Editable: true });
        Assert.True(columns[2] is { Lob: true, Editable: false, Pinned: false }); // LOBs open the LOB editor, also to read them whole
    }

    [Fact]
    public void An_editor_starts_from_the_pending_value_a_new_rows_own_and_not_at_all_on_a_row_gone()
    {
        var row = Row(1m, "Meier");
        var changes = new ChangeTracker(Kunden);
        Assert.True(changes.SetValue(row, 1, "Müller").IsValid);
        var added = changes.AddRow();
        Assert.True(changes.SetValue(added, 1, "Neu").IsValid);
        var edits = new TableCellEdits(Kunden, Plain, Blocks(row, Row(2m, "Huber")), changes);

        Assert.Equal("Müller", edits.EditText(0, null, 1));
        Assert.Equal("Huber", edits.EditText(1, null, 1));
        Assert.Equal("Neu", edits.EditText(-1, GridRows.NewRowId(added), 1));
        Assert.Null(edits.EditText(600, null, 1));

        Assert.True(changes.SetValue(row, 1, "").IsValid); // a pending NULL: the editor showed the old value, and leaving it dropped the change
        Assert.Equal("", edits.EditText(0, null, 1));
        Assert.Null(edits.FlagsEdit(0, null, 1)); // no flags column: no flags editor
    }

    [Theory]
    [InlineData(0, false, "abc", true)] // a loaded row: the text is checked
    [InlineData(0, false, "12", false)]
    [InlineData(600, false, "12", true)] // a row gone meanwhile: the reason
    [InlineData(-1, true, "", false)] // empty stays allowed while filling a new row
    [InlineData(-1, true, "abc", true)]
    public void Enter_in_an_editor_is_refused_with_a_reason(int rowIndex, bool newRow, string text, bool refused)
    {
        var changes = new ChangeTracker(Kunden);
        var added = changes.AddRow();
        var edits = new TableCellEdits(Kunden, Plain, Blocks(Row(1m)), changes);

        var error = edits.Validate(rowIndex, newRow ? GridRows.NewRowId(added) : null, 0, text, "not loaded");

        Assert.Equal(refused, error is not null);
        Assert.Equal(rowIndex == 600, error == "not loaded");
    }

    [Fact]
    public void Changes_made_elsewhere_redraw_each_held_row_once_and_leave_new_rows_to_the_grid()
    {
        var (first, second, third) = (Row(1m), Row(2m), Row(3m));
        var changes = new ChangeTracker(Kunden);
        Assert.True(changes.SetValue(second, 1, "x").IsValid);
        changes.Delete(third);
        Assert.True(changes.SetValue(Row(9m), 1, "not held").IsValid);
        var added = changes.AddRow();
        var touched = new[] { changes.Find(second.Key)!, changes.Find(second.Key)!, changes.Find(third.Key)!, changes.Find(new RowKey.PrimaryKey([9m]))!, added };

        var updates = GridRedraw.OfChanges(Blocks(first, second, third), touched, r => new() { ["id"] = r.Values[0] });

        Assert.Equal([1, 2], updates.Select(u => u.RowIndex));
        Assert.Equal(2m, updates[0].Row["id"]);
    }
}
