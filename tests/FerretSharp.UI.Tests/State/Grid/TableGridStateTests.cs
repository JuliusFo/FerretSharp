using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using NSubstitute;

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

    private static PropertyExport Enum(string column, bool flags, string? converter, params ValueMapping[] values) =>
        new(column, column, true, false, column, null, converter, null, flags, values);

    /// <summary>
    /// The other half of the round trip in tests/js/cellEditors.test.mjs (backlog R24): a list and flags give back the very text they were
    /// loaded with, the form too. That is no change, of any type that can be edited – nor a step for Ctrl+Z.
    /// </summary>
    [Fact]
    public async Task A_cell_left_as_it_was_loaded_stays_as_it_is()
    {
        (string Type, int? Length, int? Precision, int? Scale, object? Value, string? Name)[] cells =
        [
            ("NUMBER", null, 10, 2, 1234.50m, null),
            ("NUMBER", null, null, null, 0.0000001m, null), // no exponent
            ("NUMBER", null, null, null, -7922816251426433759354395033m, null), // 28 digits, as many as can be typed
            ("NUMBER", null, 5, -2, 12300m, null),
            ("FLOAT", null, 126, null, 1.5m, null),
            ("VARCHAR2", 50, null, null, " mit Rand ", null),
            ("VARCHAR2", 50, null, null, "a\r\nb\r\nc", null),
            ("CHAR", 5, null, null, "AB   ", null),
            ("CHAR", 3, null, null, "   ", null),
            ("NVARCHAR2", 50, null, null, "Ünï \U0001F600", null),
            ("DATE", null, null, null, new DateTime(2026, 1, 2, 3, 4, 5), null),
            ("DATE", null, null, null, new DateTime(2026, 1, 2), null),
            ("DATE", null, null, null, new DateTime(1, 1, 1), null),
            ("TIMESTAMP(6)", null, null, 6, new DateTime(2026, 1, 2, 3, 4, 5).AddTicks(1234560), null),
            ("TIMESTAMP(6) WITH TIME ZONE", null, null, 6, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(-5.5)), null),
            ("TIMESTAMP(6) WITH LOCAL TIME ZONE", null, null, 6, new DateTime(2026, 7, 2, 3, 4, 5), null),
            ("RAW", 4, null, null, new byte[] { 0, 0xAB }, null),
            ("VARCHAR2", 50, null, null, null, null),
            // Through the C# model: a member, a value without one, blanks that pad a CHAR, flags with bits of no member.
            ("NUMBER", null, 10, 0, 2m, "ART"),
            ("NUMBER", null, 10, 0, 99m, "ART_FREMD"),
            ("CHAR", 3, null, null, "O  ", "STATUS"),
            ("CHAR", 3, null, null, "X  ", "STATUS_FREMD"),
            ("NUMBER", null, 10, 0, 17m, "RECHTE"),
        ];
        var kind = new ValueMapping[] { new("Privat", "1", "1"), new("Gewerbe", "2", "2") };
        var status = new ValueMapping[] { new("Offen", "0", "O"), new("Zu", "1", "Z") };
        PropertyExport[] model =
        [
            Enum("ART", false, null, kind), Enum("ART_FREMD", false, null, kind), Enum("STATUS", false, "StatusConverter", status),
            Enum("STATUS_FREMD", false, "StatusConverter", status), Enum("RECHTE", true, null, new("Lesen", "1", "1"), new("Schreiben", "2", "2")),
        ];
        var details = new TableDetails(Kunden.Table,
            [Kunden.Columns[0], .. cells.Select((c, i) => new ColumnInfo(c.Name ?? $"WERT{i}", c.Type, c.Length, true, c.Precision, c.Scale, true, false, null, i + 2))],
            ["ID"], [], false);
        var presentation = TablePresentation.Create(details, await MappingAsync(details, model), ClrNameDisplay.Off);
        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m, .. cells.Select(c => c.Value)]);

        var written = new List<string>();
        for (var column = 1; column < details.Columns.Count; column++)
        {
            Assert.Equal(cells[column - 1].Name is not null, presentation.ValuesOf(column) is not null);
            var changes = new ChangeTracker(details);
            var edits = new TableCellEdits(details, presentation, Blocks(row), changes);
            var text = edits.FlagsEdit(0, null, column)?.Text ?? edits.EditText(0, null, column)!;

            // A text box of the page keeps line breaks as LF; .NET puts those of the value back (FerretGrid.FromBox).
            var result = changes.SetValue(row, column, LineBreaks.Keep(text, text.ReplaceLineEndings("\n")));

            if (!result.IsValid || changes.PendingCount > 0 || changes.UndoEdit().Count > 0)
            {
                written.Add($"{details.Columns[column].Name} {details.Columns[column].DisplayType} {row.Values[column]}: '{text}' {result.Error}");
            }
        }

        Findings.AssertNone(written);
    }

    private static async Task<ClrModelMapping> MappingAsync(TableDetails details, PropertyExport[] properties)
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([details.Table]);
        reader.GetSynonymTargetsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns([]);
        reader.GetColumnsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, IReadOnlyList<ColumnInfo>> { [details.Table.Name] = details.Columns });
        var schema = new SchemaCache(reader, details.Table.Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        var entity = new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, details.Table.Name, null, null, null, properties, [], []);
        return await ClrModelMapping.BuildAsync(
            new ModelExport(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null, [entity]), schema, TestContext.Current.CancellationToken);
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
