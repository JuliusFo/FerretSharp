using FerretSharp.Core.Data;

namespace FerretSharp.Core.Tests.Data;

public sealed class RowBlocksTests
{
    private static IReadOnlyList<RowData> Block(int start, int count) =>
        Enumerable.Range(start, count).Select(i => new RowData(RowKey.None.Instance, [i])).ToList();

    [Fact]
    public void Rows_are_found_by_their_grid_index()
    {
        var blocks = new RowBlocks();
        blocks.Keep(0, Block(0, 500));
        blocks.Keep(500, Block(500, 120));

        Assert.Equal(0, blocks.At(0)!.Values[0]);
        Assert.Equal(499, blocks.At(499)!.Values[0]);
        Assert.Equal(619, blocks.At(619)!.Values[0]);
        Assert.Null(blocks.At(620));
        Assert.Null(blocks.At(-1));
    }

    [Fact]
    public void A_row_read_again_replaces_the_held_one_only_where_its_block_is_kept()
    {
        var blocks = new RowBlocks();
        blocks.Keep(500, Block(500, 10));

        Assert.True(blocks.Replace(503, new RowData(RowKey.None.Instance, [-1])));
        Assert.False(blocks.Replace(3, new RowData(RowKey.None.Instance, [-1])));

        Assert.Equal(-1, blocks.At(503)!.Values[0]);
        Assert.Equal(504, blocks.At(504)!.Values[0]);
    }

    [Fact]
    public void The_block_farthest_from_the_newest_goes_first()
    {
        var blocks = new RowBlocks();
        for (var i = 0; i < RowBlocks.MaxBlocks; i++)
        {
            blocks.Keep(i * 10, Block(i * 10, 10));
        }

        blocks.Keep(5, Block(1000, 1)); // a 41st block near the start: the last one (farthest away) is dropped
        Assert.Null(blocks.At((RowBlocks.MaxBlocks - 1) * 10));
        Assert.NotNull(blocks.At((RowBlocks.MaxBlocks - 2) * 10));
        Assert.Equal(0, blocks.At(0)!.Values[0]);
    }

    [Fact]
    public void Rows_are_found_again_by_their_key()
    {
        var blocks = new RowBlocks();
        blocks.Keep(0, [new RowData(new RowKey.PrimaryKey([1m]), [1]), new RowData(new RowKey.RowId("AAAB"), [2])]);
        blocks.Keep(500, [new RowData(new RowKey.PrimaryKey([new byte[] { 0xCA, 0xFE }]), [3])]);

        Assert.Equal(0, blocks.IndexOf(new RowKey.PrimaryKey([1m])));
        Assert.Equal(1, blocks.IndexOf(new RowKey.RowId("AAAB")));
        Assert.Equal(500, blocks.IndexOf(new RowKey.PrimaryKey([new byte[] { 0xCA, 0xFE }]))); // RAW keys by content
        Assert.Null(blocks.IndexOf(new RowKey.PrimaryKey([2m])));
        Assert.Null(new RowBlocks { }.IndexOf(new RowKey.PrimaryKey([1m])));

        var keyless = new RowBlocks();
        keyless.Keep(0, Block(0, 3));
        Assert.Null(keyless.IndexOf(RowKey.None.Instance)); // views without key: every row has None
    }

    [Fact]
    public void Reading_a_block_again_replaces_it_and_clear_forgets_all()
    {
        var blocks = new RowBlocks();
        blocks.Keep(0, Block(0, 2));
        blocks.Keep(0, Block(7, 2));
        Assert.Equal(7, blocks.At(0)!.Values[0]);

        blocks.Clear();
        Assert.Null(blocks.At(0));
    }

    /// <summary>What is selected by position means other rows once they moved: 1, 2, 3 were held, then read again.</summary>
    [Theory]
    [InlineData("1,2,3", null)]
    [InlineData("1,2,3,4", null)] // added behind
    [InlineData("1,3,4", 501)] // 2 deleted, 4 moved up: what is selected above it stays
    [InlineData("0,1,2,3", 500)]
    [InlineData("1,2", 502)] // the last one is gone
    [InlineData("1,20,3", null)] // the key of 2 was changed to 20
    [InlineData("1,30,3", 501)]
    public void Rows_read_again_moved_from_the_first_held_one_that_is_not_where_it_was(string now, int? from)
    {
        static IReadOnlyList<RowData> Keyed(string ids) => [.. ids.Split(',').Select(id => new RowData(new RowKey.PrimaryKey([id]), [id]))];
        static IReadOnlyList<RowData> Unkeyed(string ids) => [.. ids.Split(',').Select(id => new RowData(RowKey.None.Instance, [id]))];
        // 3 → 30 is a move of before: a row has the key 3 again.
        static RowKey KeyNow(RowKey key) => key is RowKey.PrimaryKey { Values: [string id] } && id is "2" or "3" ? new RowKey.PrimaryKey([id + "0"]) : key;
        var blocks = new RowBlocks();
        blocks.Keep(500, Keyed("1,2,3"));

        Assert.Equal(from, blocks.MovedFrom(500, Keyed(now), KeyNow));
        Assert.Null(blocks.MovedFrom(0, Keyed(now), KeyNow)); // not held: nothing is known

        blocks.Keep(500, Unkeyed("1,2,3")); // a view: by the values
        Assert.Equal(now == "1,20,3" ? 501 : from, blocks.MovedFrom(500, Unkeyed(now), KeyNow));

        // Scrolled far away the block goes; AG Grid still has its rows selected (backlog, E2E 2026-12-25). A changed key counts as moved.
        foreach (var rows in new[] { Keyed("1,2,3"), Unkeyed("1,2,3") })
        {
            blocks.Keep(500, rows);
            for (var i = 0; i < RowBlocks.MaxBlocks; i++)
            {
                blocks.Keep(100_000 + i * 500, Block(i, 1));
            }

            Assert.Null(blocks.Block(500));
            Assert.Equal(now == "1,20,3" ? 501 : from, blocks.MovedFrom(500, rows[0].Key is RowKey.None ? Unkeyed(now) : Keyed(now), key => key));
        }

        blocks.ForgetMoved(501);
        Assert.Equal(500, blocks.MovedFrom(500, Unkeyed("9"), key => key)); // a block before the moved rows is still known
        blocks.ForgetMoved(500);
        Assert.Null(blocks.MovedFrom(500, Unkeyed("9"), key => key)); // nothing is selected there any more
    }
}
