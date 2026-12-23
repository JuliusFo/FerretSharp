using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// WP-106: the filter rows the cell menu offers – = and ≠ (IS [NOT] NULL), the values of marked cells as an IN list – and
/// when it offers none. The types that cannot be compared are those of the inspector (<c>ColumnInspectionTests</c>).
/// </summary>
public sealed class CellFiltersTests
{
    private static ColumnInfo Col(string name, string type) => new(name, type, null, false, null, null, true, false, null, 0);

    private static readonly ColumnInfo Status = Col("STATUS", "VARCHAR2");
    private static readonly ColumnInfo Betrag = Col("BETRAG", "NUMBER");

    private static string? Text(FilterRow? row) => row is null ? null : $"{row.Column} {row.Op} {row.Value}".TrimEnd();

    private static string? Text(IReadOnlyList<FilterRow>? rows) => rows is null ? null : string.Join(" | ", rows.Select(r => Text(r)));

    [Fact]
    public void A_value_filters_by_its_exact_text_and_its_opposite_keeps_the_nulls()
    {
        var equal = CellFilters.Of(Betrag, 12.5m, null);
        Assert.Equal("BETRAG Equals 12,5", Text(equal)); // German decimal comma, as the filter bar parses it
        Assert.Equal("BETRAG NotEquals 12,5", Text(CellFilters.Opposite(equal!))); // "≠" says OR IS NULL (QueryBuilder)

        var isNull = CellFilters.Of(Betrag, null, null);
        Assert.Equal("BETRAG IsNull", Text(isNull));
        Assert.Equal("BETRAG IsNotNull", Text(CellFilters.Opposite(isNull!)));
        Assert.Equal("BETRAG IsNull", Text(CellFilters.Of(Betrag, DBNull.Value, ChangeStage.Flushed))); // the session sees a written value
    }

    [Theory]
    [InlineData("O", null, null)]
    [InlineData("O", ChangeStage.Pending, "pending")] // the database does not have it yet
    [InlineData(null, ChangeStage.Pending, "pending")] // also a pending NULL
    [InlineData(" O", null, "blanks")] // the filter bar trims a row's value: it would look for "O"
    [InlineData("O ", null, "blanks")]
    public void A_value_the_filter_bar_cannot_hold_is_offered_disabled_with_the_reason(string? value, ChangeStage? stage, string? reason)
    {
        var expected = reason switch
        {
            "pending" => GridText.CellFilter_Pending,
            "blanks" => GridText.CellFilter_Blanks,
            _ => null,
        };

        Assert.Equal(expected, CellFilters.Refusal(Status, value, stage));
        Assert.Equal(expected is null, CellFilters.Of(Status, value, stage) is not null);
    }

    [Fact]
    public void A_value_that_cannot_be_compared_is_refused()
    {
        Assert.Equal(GridText.CellFilter_NotComparable, CellFilters.Refusal(Col("WERT", "BINARY_DOUBLE"), 1e20, null));
        Assert.Null(CellFilters.Of(Col("WERT", "BINARY_DOUBLE"), 1e20, null));
    }

    [Fact]
    public void The_group_is_offered_in_a_table_tab_filtering_by_rows_and_not_for_a_lob()
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        Assert.True(CellFilters.Offered(tab, Status));
        Assert.False(CellFilters.Offered(tab, Col("NOTIZ", "CLOB")));

        tab.StartCondition("1 = 1");
        Assert.False(CellFilters.Offered(tab, Status)); // SQL mode: a condition, no filter rows
    }

    private static CellInList InList(params object?[] values) => CellFilters.InList(Status, values.Select(v => (v, (ChangeStage?)null)));

    [Fact]
    public void Marked_values_become_an_in_list_each_once_in_the_order_marked()
    {
        var list = InList("O", "G", null, "O", "X");

        Assert.Equal("STATUS In O; G; X | STATUS IsNull", Text(list.Rows)); // IN cannot hold NULL: "is NULL" beside it, for an OR group
        Assert.Null(list.Refusal);
        Assert.Equal(["O", "G", "X"], list.Rows[0].ToCondition().Values); // the filter bar splits it back into the values
    }

    [Theory]
    [InlineData("O,O", "STATUS Equals O")]
    [InlineData(",", "STATUS IsNull")] // only NULLs (and DBNull)
    [InlineData("O,", "STATUS Equals O | STATUS IsNull")] // one value beside NULL: no list, still both (review WP-106)
    [InlineData("A;B", "STATUS Equals A;B")] // one value: no list the filter bar could split
    public void One_marked_value_is_an_equals_and_null_is_is_null(string marked, string expected)
    {
        object?[] values = [.. marked.Split(',').Select((v, i) => v.Length > 0 ? v : i == 0 ? null : (object)DBNull.Value)];
        Assert.Equal(expected, Text(InList(values).Rows));
    }

    [Theory]
    [InlineData("VARCHAR2", true)]
    [InlineData("NUMBER", true)]
    [InlineData("DATE", true)]
    [InlineData("TIMESTAMP", true)] // TIMESTAMP(6)
    [InlineData("RAW", true)]
    [InlineData("BINARY_DOUBLE", false)] // read as double: no exact text
    [InlineData("INTERVAL DAY TO SECOND", false)]
    [InlineData("TIMESTAMP WITH TIME ZONE", false)]
    [InlineData("TIMESTAMP(9)", false)] // cells read as DateTime without the last two digits, also in a key column
    public void A_column_whose_values_have_no_exact_text_refuses_before_rows_are_read(string type, bool comparable)
    {
        var column = type == "TIMESTAMP(9)" ? Col("C", "TIMESTAMP") with { Scale = 9 } : Col("C", type);
        var refusal = CellFilters.ColumnRefusal(column);
        Assert.Equal(comparable ? null : GridText.CellFilter_NotComparable, refusal);
    }

    [Fact]
    public void Marked_values_are_refused_if_one_is_pending_cannot_be_held_or_there_are_too_many()
    {
        var pending = CellFilters.InList(Status, [("O", null), ("G", ChangeStage.Pending)]);
        Assert.Equal(GridText.CellFilter_PendingInMarks, pending.Refusal);
        Assert.Empty(pending.Rows);

        Assert.Equal(GridText.CellFilter_Blanks, InList("O", "G ").Refusal);
        Assert.Contains(";", InList("O", "A;B").Refusal); // the filter bar would split the value
        Assert.Empty(InList("O", "A;B").Rows);

        var many = InList([.. Enumerable.Range(0, FkNavigation.MaxValues + 1).Select(i => (object?)$"V{i}")]);
        Assert.Empty(many.Rows);
        Assert.StartsWith((FkNavigation.MaxValues + 1).ToString("N0", System.Globalization.CultureInfo.CurrentCulture), many.Refusal);
        Assert.NotEmpty(InList([.. Enumerable.Range(0, FkNavigation.MaxValues).Select(i => (object?)$"V{i}")]).Rows);
    }
    /// <summary>Rows 0–2 loaded, 3–5 only in the database; STATUS is column 1, row 4's is NULL.</summary>
    private static MarkedCells Grid(List<(int Start, int Count)> reads)
    {
        static RowData Row(int i) => new(new RowKey.PrimaryKey([(decimal)i]), [(decimal)i, i == 4 ? null : $"S{i % 3}"]);
        return new MarkedCells(
            c => new ExportColumn(c == 0 ? "ID" : "STATUS", c, c == 0 ? Betrag : Status),
            i => i <= 2 ? Row(i) : null,
            (start, count, _) =>
            {
                reads.Add((start, count));
                return Task.FromResult<IReadOnlyList<RowData>?>([.. Enumerable.Range(start, count).Where(i => i <= 5).Select(Row)]);
            },
            null,
            _ => 0,
            Guid.NewGuid());
    }

    [Theory]
    [InlineData(-1, "STATUS In S0; S1; S2 | STATUS IsNull")] // the rows not loaded are read first; row 4's NULL as "is NULL"
    [InlineData(1, null)] // a pending value in a loaded row
    [InlineData(5, null)] // a pending value in a row read: the tracker has it, not the block
    public async Task Marked_cells_are_read_with_the_rows_not_loaded_and_refused_with_a_pending_value(int pendingRow, string? expected)
    {
        var shell = new ShellState();
        var reads = new List<(int, int)>();

        var rows = await CellFilters.MarkedAsync(shell, new ListLogger(), null, Grid(reads), new GridMarks(0, 5, ["c1"], false), Status, 1,
            r => r.Key == new RowKey.PrimaryKey([(decimal)pendingRow]) ? ChangeStage.Pending : null);

        Assert.Equal(expected, Text(rows));
        Assert.Equal([(2, 4)], reads); // the gap with the loaded row before it, which checks the read lines up
        Assert.Equal(expected is null ? GridText.CellFilter_PendingInMarks : null, shell.Notice?.Text);
    }

    /// <summary>A time travel tab filters by what it was opened with, a SQL condition has no rows to add to (C9).</summary>
    [Fact]
    public void Only_a_tab_of_now_that_filters_by_rows_takes_them()
    {
        var table = new Core.Schema.TableSummary("APP", "T", Core.Schema.TableKind.Table);
        var now = new TableTab(Guid.NewGuid(), table);
        Assert.True(CellFilters.Accepts(now));
        now.StartCondition("");
        Assert.False(CellFilters.Accepts(now));
        Assert.False(CellFilters.Accepts(new TableTab(Guid.NewGuid(), table) { TimeTravel = new Core.Workspaces.TimeTravelState(1, DateTimeOffset.UnixEpoch, "DB") }));
    }
}
