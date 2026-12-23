using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>What the grid of a query result knows of its rows (deep review 3.83.0 SQL run, B3; A1, A8, A24).</summary>
public sealed class ResultRowsTests
{
    private const int Block = 500;
    private static readonly DateTimeOffset Ten = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<ResultSort> Down = [new ResultSort(0, true)];

    private static SqlColumn Column(string name) => new(name, new ColumnInfo(name, "NUMBER", null, false, null, null, false, false, null, 1));

    private static SqlPage Page(int start, int rows, bool last = false, DateTimeOffset? asOf = null, params string[] columns) =>
        new([.. (columns.Length == 0 ? ["ID"] : columns).Select(Column)], [.. Enumerable.Range(start, rows).Select(i => (IReadOnlyList<object?>)[(decimal)i])],
            last, TimeSpan.FromMilliseconds(3), asOf);

    private static ResultRows Of(SqlPage first) => new(new QuerySpec("select ID from KUNDEN", []), first.Columns, first);

    private static RowData? Nothing(int index) => null;

    private static (int, bool) Known(ResultRows rows) => (rows.Count, rows.AllLoaded);

    [Fact]
    public void The_first_page_is_handed_out_once_and_only_in_the_query_s_own_order()
    {
        var first = Page(0, Block);
        var rows = Of(first);
        Assert.Null(rows.TakeFirst(Block));
        Assert.Same(first, rows.TakeFirst(0));
        Assert.Null(rows.TakeFirst(0));

        var sorted = Of(first);
        Assert.True(sorted.Apply(Down));
        Assert.Null(sorted.TakeFirst(0));
    }

    /// <summary>A24: the first block read again after scrolling far made "1,010 rows" a "≥ 500" again.</summary>
    [Fact]
    public void A_block_read_again_takes_nothing_back_another_order_starts_over()
    {
        var rows = Of(Page(0, Block));
        rows.Arrived(0, Page(0, Block));
        rows.Arrived(1000, Page(1000, 10, last: true));
        Assert.Equal((1010, true), Known(rows));

        rows.Arrived(0, Page(0, Block));
        Assert.Equal((1010, true), Known(rows));

        Assert.True(rows.Apply(Down));
        Assert.Equal((0, false), Known(rows));
        Assert.False(rows.Apply(Down));
    }

    /// <summary>A1: "Load all rows" put the sorted rest behind the first page of the unsorted query.</summary>
    [Fact]
    public void Load_all_starts_at_the_first_row_when_nothing_of_the_order_is_loaded_keeping_takes_the_first_page()
    {
        var rows = Of(Page(0, Block));
        Assert.Equal(Block, rows.ToLoadAll(Nothing, 10_000).Loaded.Rows.Count);

        rows.Apply(Down);
        var (loaded, query) = rows.ToLoadAll(Nothing, 10_000);
        Assert.Empty(loaded.Rows);
        Assert.Contains("DESC", query.Sql, StringComparison.Ordinal);
        Assert.Equal(Block, rows.Hold(Nothing, 10_000).Rows.Count);
    }

    /// <summary>A8: another column, another order of them or one more stood under the headers of the first page.</summary>
    [Fact]
    public void A_page_with_other_columns_is_refused()
    {
        var rows = Of(Page(0, Block, columns: ["ID", "NAME"]));
        var same = Page(Block, 1, columns: ["ID", "NAME"]);

        Assert.Same(same, rows.Fitting(same));
        Assert.Throws<RefusedException>(() => rows.Fitting(Page(Block, 1, columns: ["NAME", "ID"])));
        Assert.Throws<RefusedException>(() => rows.Fitting(Page(Block, 1, columns: ["ID"])));
        Assert.Throws<RefusedException>(() => rows.Fitting(Page(Block, 1, columns: ["ID", "NAME", "FAX"])));
    }

    [Fact]
    public void A_later_page_of_another_snapshot_is_said_the_first_of_a_new_order_begins_one()
    {
        var rows = Of(Page(0, Block, asOf: Ten));
        rows.Arrived(0, Page(0, Block, asOf: Ten));
        rows.Arrived(Block, Page(Block, Block, asOf: Ten.AddMinutes(1)));
        Assert.Equal((Ten, true), (rows.DataAsOf, rows.SnapshotMoved));

        rows.Apply(Down);
        rows.Arrived(0, Page(0, Block, asOf: Ten.AddMinutes(2)));
        Assert.Equal((Ten.AddMinutes(2), false), (rows.DataAsOf, rows.SnapshotMoved));
    }

    /// <summary>Held rows are all the grid can show, but not all there are.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Held_rows_say_whether_they_are_the_whole_result(bool complete)
    {
        var held = new HeldRows([Column("ID")], [new RowData(RowKey.None.Instance, [1m])], complete, Ten);
        var rows = new ResultRows(new QuerySpec("select ID from KUNDEN", []), held.Columns, null, held);
        rows.InMemory(1);

        Assert.True(rows.AllLoaded);
        Assert.Equal(complete, rows.IsWhole);
        Assert.Equal(complete, rows.Hold(Nothing, 10_000).Complete);
        Assert.Equal(Ten, rows.Status(null).DataAsOf);
    }
}
