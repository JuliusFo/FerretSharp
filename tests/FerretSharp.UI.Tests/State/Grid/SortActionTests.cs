using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>"Ascending" and "Descending" in the column menus (feat/sort-direction).</summary>
public sealed class SortActionTests
{
    /// <summary>
    /// Cases: unsorted; sorted by other columns (they go); the column the other way round (turned in one step).
    /// </summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("c0:asc,c2:asc", true)]
    [InlineData("c3:desc", false)]
    [InlineData("c3:asc", true)]
    public void A_direction_not_on_sorts_by_the_column_alone(string sorts, bool descending)
    {
        var action = SortAction.Of(Parse(sorts), "c3", descending);

        Assert.False(action.Active);
        Assert.Equal(descending ? GridText.ColumnMenu_SortDescending : GridText.ColumnMenu_SortAscending, action.Label);
        Assert.Equal([new GridSort("c3", descending ? "desc" : "asc")], action.Next);
    }

    [Fact]
    public void The_direction_it_sorts_in_now_is_on_and_takes_only_it_out_of_the_order()
    {
        var action = SortAction.Of(Parse("c1:asc,c3:desc,c4:asc"), "c3", descending: true);

        Assert.True(action.Active);
        Assert.Equal(GridText.ColumnMenu_Unsort, action.Label);
        Assert.Equal(Parse("c1:asc,c4:asc"), action.Next);
    }

    private static GridSort[] Parse(string sorts) =>
        [.. sorts.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(':')).Select(p => new GridSort(p[0], p[1]))];
}
