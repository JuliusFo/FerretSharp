using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The row format grid.js reads (column ids, display text, markers) – a contract that had no test before R3b.</summary>
public sealed class GridRowsTests
{
    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [
            new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2),
            new ColumnInfo("GROSS", "NUMBER", null, false, 38, 0, true, false, null, 3),
        ],
        ["ID"], [], false);

    private static readonly TablePresentation Plain = TablePresentation.Plain(Kunden);

    private static RowData Row(decimal id, string? name, object? gross = null) =>
        new(new RowKey.PrimaryKey([id]), [id, name, gross]);

    [Fact]
    public void Loaded_row_has_display_text_by_column_id_and_null_for_NULL()
    {
        var cells = GridRows.Build(Plain, null, Row(4711m, null).Values);

        Assert.Equal("4.711", cells["c0"]);
        Assert.Null(cells["c1"]);
        Assert.False(cells.ContainsKey("__s"));
        Assert.False(cells.ContainsKey("__new"));
    }

    [Fact]
    public void Numbers_beyond_decimal_cannot_be_edited_in_the_cell()
    {
        var cells = GridRows.Build(Plain, null, Row(1m, "x", new BigNumber("123456789012345678901234567890123")).Values);

        Assert.Equal(["c2"], Assert.IsType<List<string>>(cells["__ro"]));
    }

    [Fact]
    public void Changed_and_deleted_rows_carry_their_stage()
    {
        var changes = new ChangeTracker(Kunden);
        var row = Row(1m, "Meier");
        Assert.True(changes.SetValue(row, 1, "Müller").IsValid);

        var changed = GridRows.Build(Plain, changes.Find(row.Key), row.Values);

        Assert.Equal("Müller", changed["c1"]);
        Assert.Equal(new Dictionary<string, string> { ["c1"] = "p" }, changed["__s"]);

        changes.Delete(row);
        Assert.Equal("p", GridRows.Build(Plain, changes.Find(row.Key), row.Values)["__d"]);
    }

    [Fact]
    public void New_rows_are_found_by_their_id()
    {
        var changes = new ChangeTracker(Kunden);
        changes.AddRow();
        var second = changes.AddRow();

        var cells = GridRows.Build(Plain, second, null);
        var id = Assert.IsType<string>(cells["__new"]);

        Assert.Same(second, GridRows.NewRow(changes, id));
        Assert.Equal(1, GridRows.NewRowIndex(changes, id));
        Assert.Null(GridRows.NewRow(changes, "unknown"));
        Assert.Equal(-1, GridRows.NewRowIndex(null, id));
    }

    [Fact]
    public void Foreign_key_values_carry_the_name_of_their_target_or_not_found()
    {
        // KUNDEN.GROSS stands in for a foreign key column here: its values are looked up in a table "GROSSKUNDE".
        var target = new TableDetails(new TableSummary("APP", "GROSSKUNDE", TableKind.Table), Kunden.Columns, ["ID"], [], false);
        var link = new DisplayLink(2, new ForeignKeyInfo("FK", Kunden.Table.Ref, ["GROSS"], target.Table.Ref, ["ID"], FkSource.Declared), target, 0, [new DisplayPart(1)]);
        var names = new DisplayNames([link], (_, _, value) => value as string);
        var lookup = Assert.Single(names.Missing([Row(1m, "a", 10m).Values, Row(2m, "b", 20m).Values]));
        names.Found(lookup, [new LookupRow(10m, ["PetersPizza"])]);

        var found = GridRows.Build(Plain, null, Row(1m, "a", 10m).Values, names);
        var missing = GridRows.Build(Plain, null, Row(2m, "b", 20m).Values, names);
        var unknown = GridRows.Build(Plain, null, Row(3m, "c", 30m).Values, names);

        Assert.Equal(new Dictionary<string, string> { ["c2"] = "PetersPizza" }, found["__n"]);
        Assert.False(found.ContainsKey("__nm"));
        Assert.Equal(["c2"], Assert.IsType<List<string>>(missing["__nm"]));
        Assert.False(missing.ContainsKey("__n"));
        Assert.False(unknown.ContainsKey("__n") || unknown.ContainsKey("__nm")); // not looked up yet
    }

    /// <summary>
    /// A watched tab (WP-109) marks a row that appeared and names the cells to light up – once: a later reload of the same row
    /// (scrolling back) must not flash it again.
    /// </summary>
    [Fact]
    public void A_watched_row_is_marked_new_and_its_changed_cells_flash_once()
    {
        var tab = new TableTab(Guid.NewGuid(), Kunden.Table);
        tab.StartWatch(TabWatch.DefaultInterval, DateTimeOffset.UtcNow,
            new FerretSharp.Core.Connections.ReadSession(new FerretSharp.Core.Connections.ConnectionManager(
                NSubstitute.Substitute.For<FerretSharp.Core.Connections.IConnectionStore>(), new FerretSharp.Testing.InMemorySecretStore()),
                NSubstitute.Substitute.For<FerretSharp.Core.Connections.IDatabaseConnector>()));
        var watch = tab.Watch!;
        RowData[] held = [Row(1m, "a")];
        watch.Rows.Saw(held);
        watch.Rows.Compare(held, [Row(2m, "b"), Row(1m, "x")], Range.All); // 2 appeared, 1 changed and moved
        watch.FlashAfterReload([new WatchedRow(1, Row(1m, "x"), [1])]);

        var appeared = GridRows.MarkWatched(GridRows.Build(Plain, null, Row(2m, "b").Values), watch, Row(2m, "b").Key);
        var changed = GridRows.MarkWatched(GridRows.Build(Plain, null, Row(1m, "x").Values), watch, Row(1m, "x").Key);
        var again = GridRows.MarkWatched(GridRows.Build(Plain, null, Row(1m, "x").Values), watch, Row(1m, "x").Key);

        Assert.Equal("n", appeared["__w"]);
        Assert.Equal(["c1"], Assert.IsType<List<string>>(changed["__wf"]));
        Assert.False(changed.ContainsKey("__w"));
        Assert.False(again.ContainsKey("__wf"));
    }
}
