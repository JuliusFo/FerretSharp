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
}
