using Bunit;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Sql;

/// <summary>"Ascending" and "Descending" in the header menu of a query result (feat/sort-direction).</summary>
public sealed class ResultColumnMenuTests : ComponentTest
{
    public ResultColumnMenuTests()
    {
        ComponentFactories.AddStub<ColumnMenuHead>();
        ComponentFactories.AddStub<AllValueChips>();
    }

    /// <summary>
    /// The reason went through as the literal text "Unavailable" (a string parameter without @): both actions were always
    /// disabled – found in the E2E.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("Erst wenn alle Zeilen geladen sind")]
    public async Task Sorting_is_offered_unless_the_result_gives_a_reason(string? reason)
    {
        IReadOnlyList<GridSort>? sorted = null;
        var closed = false;
        var menu = Render<ResultColumnMenu>(p => p
            .AddCascadingValue(App.Shell)
            .Add(m => m.Request, new ColumnMenuRequest(2, 10, 10, 1000, 800))
            .Add(m => m.Column, App.KundenDetails.Columns[0])
            .Add(m => m.Presented, null!)
            .Add(m => m.All, null!)
            .Add(m => m.Sorts, [new GridSort("c0", "asc")])
            .Add(m => m.SortUnavailable, reason)
            .Add(m => m.OnClose, () => closed = true)
            .Add(m => m.OnSort, s => sorted = s));

        var descending = menu.FindAll("button.quick-btn").Single(b => b.GetAttribute("aria-label") == "Absteigend sortieren");

        if (reason is not null)
        {
            Assert.True(descending.HasAttribute("disabled"));
            Assert.Contains(reason, descending.GetAttribute("title"));
            return;
        }

        Assert.False(descending.HasAttribute("disabled"));
        await descending.ClickAsync();
        Assert.True(closed);
        Assert.Equal([new GridSort("c2", "desc")], sorted);
    }
}
