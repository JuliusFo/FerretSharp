using FerretSharp.Core.Data;

namespace FerretSharp.Core.Tests.Data;

/// <summary>The rounds of a watched tab (WP-109).</summary>
public sealed class RowWatchTests
{
    private static RowData Row(int id, params object?[] values) => new(new RowKey.PrimaryKey([id]), [id, .. values]);

    private static RowWatch Watching(IEnumerable<RowData> held)
    {
        var watch = new RowWatch();
        watch.Saw(held);
        return watch;
    }

    [Fact]
    public void Same_rows_with_other_values_redraw_only_the_changed_cells()
    {
        RowData[] before = [Row(1, "Offen", 10m), Row(2, "Offen", 20m), Row(3, "Offen", 30m)];
        var watch = Watching(before);

        var round = watch.Compare(before, [Row(1, "Offen", 10m), Row(2, "Geliefert", 25m), Row(3, "Offen", 30m)], Range.All);

        Assert.False(round.Moved);
        var changed = Assert.Single(round.Changed);
        Assert.Equal(1, changed.Position);
        Assert.Equal([1, 2], changed.Columns);
        Assert.Empty(round.NewKeys);
        Assert.Equal(0, round.Gone);
        Assert.Equal(2, watch.ChangedCells);
    }

    [Fact]
    public void Nothing_changed_is_an_empty_round_also_for_raw_values_read_anew()
    {
        RowData[] before = [Row(1, new byte[] { 1, 2 }, new LobValue("abc", 3))];
        var watch = Watching(before);

        var round = watch.Compare(before, [Row(1, new byte[] { 1, 2 }, new LobValue("abc", 3))], Range.All);

        Assert.True(round.IsEmpty);
    }

    /// <summary>
    /// A row inserted above moves the others down: the grid reloads, the row is new, the row pushed out of the read is not
    /// gone – it is only outside the visible part.
    /// </summary>
    [Fact]
    public void An_inserted_row_moves_the_others_and_is_new_once()
    {
        RowData[] before = [Row(1), Row(2), Row(3), Row(4)];
        var watch = Watching(before);

        var round = watch.Compare(before, [Row(1), Row(9), Row(2), Row(3)], 1..3);

        Assert.True(round.Moved);
        Assert.Equal([new RowKey.PrimaryKey([9])], round.NewKeys);
        Assert.Equal(0, round.Gone);
        Assert.True(watch.IsNew(new RowKey.PrimaryKey([9])));

        var again = watch.Compare([Row(1), Row(9), Row(2), Row(3)], [Row(9), Row(1), Row(2), Row(3)], Range.All);
        Assert.True(again.Moved); // reordered
        Assert.Empty(again.NewKeys);
        Assert.Equal(1, watch.NewRows);
    }

    [Fact]
    public void A_visible_row_no_longer_read_is_gone_a_row_of_the_margin_does_not_count()
    {
        RowData[] before = [Row(1), Row(2), Row(3), Row(4)];
        var watch = Watching(before);

        var round = watch.Compare(before, [Row(2), Row(4)], 1..3);

        Assert.True(round.Moved);
        Assert.Equal(1, round.Gone); // 3; 1 left the margin above the visible rows
        Assert.Equal(1, watch.GoneRows);
    }

    /// <summary>
    /// A row the grid has not loaded yet (no block held there) is no change and not new – unless all rows are held, then it
    /// was appended.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_row_beyond_the_held_ones_is_new_only_if_the_grid_holds_all_rows(bool allHeld)
    {
        RowData?[] before = [Row(1), Row(2), null];
        var watch = Watching(before.OfType<RowData>());

        var round = watch.Compare(before, [Row(1), Row(2), Row(3)], Range.All, heldEnd: allHeld ? 2 : null);

        Assert.Equal(allHeld, round.Moved);
        Assert.Equal(allHeld ? 1 : 0, round.NewKeys.Count);
    }

    /// <summary>Review 3.83.0, C10: with all rows held and none new, each round would have loaded the grid again.</summary>
    [Fact]
    public void A_round_that_reads_exactly_the_held_rows_moves_nothing()
    {
        RowData?[] before = [Row(1), Row(2)];

        var round = Watching(before.OfType<RowData>()).Compare(before, [Row(1), Row(2)], Range.All, heldEnd: 2);

        Assert.True(round.IsEmpty);
    }

    [Fact]
    public void A_row_the_grid_loaded_by_scrolling_is_not_new()
    {
        RowData[] before = [Row(1), Row(2)];
        var watch = Watching(before);
        watch.Saw([Row(3)]); // a block further down

        var round = watch.Compare(before, [Row(3), Row(1)], Range.All);

        Assert.True(round.Moved);
        Assert.Empty(round.NewKeys);
    }

    /// <summary>The same instant with another offset is another value: the cell went on showing the old one (deep review 3.83.0 read path, A19).</summary>
    [Fact]
    public void Another_offset_is_a_change()
    {
        var key = new RowKey.PrimaryKey([1m]);
        var at = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));
        var round = new RowWatch().Compare([new RowData(key, [1m, at])], [new RowData(key, [1m, at.ToUniversalTime()])], ..1);
        Assert.Equal([1], Assert.Single(round.Changed).Columns);
    }
}
