using FerretSharp.Core.Data;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>What a tab knows of its rows (deep review 3.83.0 read path, B1; A1, A2, A4–A6).</summary>
public sealed class LoadedRowsTests
{
    private const int Block = 500;
    private readonly LoadedRows _loaded = new();

    private static RowPage Rows(int count, DateTimeOffset? asOf = null) =>
        new([.. Enumerable.Repeat(new RowData(RowKey.None.Instance, []), count)], count < Block, TimeSpan.FromMilliseconds(3), asOf);

    private int Page(int start, int rows, long? counted = null) => _loaded.Page(start, Block, Rows(rows), counted);

    private (int, bool) Known => (_loaded.Count, _loaded.AllLoaded);

    [Fact]
    public void Blocks_raise_the_number_until_one_is_not_full()
    {
        Assert.True(_loaded.Waiting);
        Assert.Equal(-1, Page(0, Block));
        Assert.False(_loaded.Waiting);
        Assert.Equal(-1, Page(1000, Block)); // scrolled past 500
        Assert.Equal((1500, false), Known);
        Assert.Equal(-1, Page(500, Block));
        Assert.Equal(1520, Page(1500, 20));
        Assert.Equal((1520, true), Known);
        Assert.Equal(1520, Page(0, Block)); // the first block read again changes nothing (A6)
    }

    [Fact]
    public void An_empty_block_is_the_end_only_behind_a_full_one()
    {
        Page(0, Block);
        Assert.False(_loaded.NeedsCount(500, Block));
        Assert.Equal(500, Page(500, 0));

        _loaded.Begin();
        Page(0, Block);
        Assert.True(_loaded.NeedsCount(2500, Block)); // the scrollbar of a longer result
        Assert.Equal(700, Page(2500, 0, counted: 700));
        Assert.Equal((700, true), Known);
        Assert.False(_loaded.NeedsCount(2500, Block)); // known now
        Assert.Equal(700, Page(2500, 0));
    }

    [Fact]
    public void An_empty_table_ends_at_its_first_block()
    {
        Assert.False(_loaded.NeedsCount(0, Block));
        Assert.Equal(0, Page(0, 0));
        Assert.Equal((0, true), Known);
    }

    [Theory]
    [InlineData(10, 500, -1, 500, false)] // a script inserted 1,000 rows: more may come
    [InlineData(500, 500, -1, 500, false)]
    [InlineData(400, 300, 300, 300, true)] // rows deleted
    public void A_reload_takes_the_end_from_its_blocks(int before, int after, int answer, int count, bool all)
    {
        Page(0, before);
        _loaded.Reload([0], endHeld: true);
        Assert.Equal(answer, Page(0, after));
        Assert.Equal((count, all), Known);
    }

    [Fact]
    public void A_reload_keeps_an_end_further_on_unless_nobody_reads_it()
    {
        Page(0, Block);
        Page(500, 200);
        _loaded.Reload([0, 500], endHeld: true);
        Assert.Equal(700, Page(0, Block));
        Assert.Equal(650, Page(500, 150));

        _loaded.Reload([0], endHeld: false); // its block was dropped after scrolling far
        Assert.Equal(-1, Page(0, Block));
        Assert.Equal((650, false), Known);
    }

    [Fact]
    public void The_count_goes_with_every_query_and_reload()
    {
        var version = _loaded.Version;
        _loaded.Counted(10_000);
        _loaded.Reload([], endHeld: true);
        Assert.Null(_loaded.Total);
        Assert.NotEqual(version, _loaded.Version); // a count under way is of the rows before

        _loaded.Counted(9_700);
        _loaded.Begin();
        Assert.Null(_loaded.Total);
    }

    [Fact]
    public void A_failed_block_stays_known_until_it_arrives_or_a_new_query_begins()
    {
        Page(0, Block);
        _loaded.Failed(500, byUser: false);
        Page(1000, Block);
        Assert.True(_loaded.HasFailed);
        Assert.True(_loaded.IsFailed(500));

        Page(500, Block);
        Assert.False(_loaded.HasFailed);

        _loaded.Failed(0, byUser: true);
        _loaded.Begin();
        Assert.False(_loaded.HasFailed);
    }

    [Fact]
    public void Cancelling_a_reload_ends_its_other_blocks_too_but_only_once()
    {
        Page(0, Block);
        Page(500, Block);
        Page(1000, 100);
        _loaded.Reload([0, 500, 1000], endHeld: true);
        Page(0, Block);
        _loaded.Failed(500, byUser: true);

        Assert.True(_loaded.Skips(1000));
        Assert.True(_loaded.IsFailed(1000));
        Assert.False(_loaded.Skips(1000)); // shown again: read
        Assert.False(_loaded.Skips(0)); // it came
        Assert.False(_loaded.Skips(1500)); // scrolled to: no part of the reload
    }

    /// <summary>AG Grid drops blocks waiting for a reload when the user scrolls on: a cancel minutes later meant them (review R16, 2).</summary>
    [Fact]
    public void Cancelling_another_block_leaves_the_blocks_of_an_old_reload_alone()
    {
        Page(0, Block);
        Page(500, Block);
        Page(1000, Block);
        _loaded.Reload([0, 500, 1000], endHeld: true);
        Page(0, Block);
        Page(500, Block); // 1000 is never asked for
        _loaded.Failed(5000, byUser: true);
        Assert.False(_loaded.Skips(1000));
    }

    [Fact]
    public void A_block_the_grid_dropped_after_a_cancel_is_read_once_another_was_asked_for()
    {
        _loaded.Reload([0, 500, 1000], endHeld: true);
        _loaded.Failed(0, byUser: true);
        Assert.True(_loaded.Skips(500));
        Assert.False(_loaded.Skips(5000)); // scrolled on
        Assert.False(_loaded.Skips(1000));
    }

    /// <summary>The footer said "cancelled" for a block that no longer exists, until F5 (review R16, 3).</summary>
    [Fact]
    public void A_failed_block_behind_the_new_end_is_forgotten()
    {
        Page(0, Block);
        Page(500, Block);
        Page(1000, 200);
        _loaded.Reload([0, 500, 1000], endHeld: true);
        Page(0, Block);
        _loaded.Failed(500, byUser: true);
        Assert.True(_loaded.Skips(1000));

        Assert.Equal(700, Page(500, 200));
        Assert.False(_loaded.HasFailed);
    }

    [Fact]
    public void Rows_of_before_a_reload_are_not_current_until_their_block_came()
    {
        Page(0, Block);
        Page(500, Block);
        Assert.True(_loaded.IsCurrent(500));

        _loaded.Reload([0, 500], endHeld: true);
        Page(0, Block);
        Assert.Equal((true, false), (_loaded.IsCurrent(0), _loaded.IsCurrent(500)));

        _loaded.Failed(0, byUser: false);
        Assert.False(_loaded.IsCurrent(0));
    }

    [Fact]
    public void Another_order_keeps_the_count()
    {
        _loaded.Counted(10_000);
        var version = _loaded.Version;
        _loaded.Begin(sameRows: true);
        Assert.Equal((10_000L, version, true), (_loaded.Total, _loaded.Version, _loaded.Waiting));
    }

    [Fact]
    public void Another_snapshot_is_said_unless_a_query_starts_it()
    {
        var then = DateTimeOffset.UnixEpoch;
        _loaded.Page(0, Block, Rows(Block, then), first: true);
        _loaded.Page(500, Block, Rows(Block, then));
        Assert.False(_loaded.SnapshotMoved);
        _loaded.Page(0, Block, Rows(Block, then.AddMinutes(5))); // the first block read again: the others are of before
        Assert.Equal((then, true), (_loaded.AsOf, _loaded.SnapshotMoved));

        _loaded.Reload([0, 500], endHeld: false);
        _loaded.Page(0, Block, Rows(Block, then.AddMinutes(6)), first: true);
        Assert.Equal((then.AddMinutes(6), false), (_loaded.AsOf, _loaded.SnapshotMoved));
    }
}
