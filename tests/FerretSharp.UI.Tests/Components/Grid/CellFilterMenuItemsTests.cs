using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>The cell menu's "Filter" group (WP-106): which entries it shows for a cell, and what a pick hands over.</summary>
public sealed class CellFilterMenuItemsTests : ComponentTest
{
    private static readonly ColumnInfo Status = new("STATUS", "VARCHAR2", null, false, null, null, true, false, null, 0);
    private static readonly ColumnInfo Measure = new("WERT", "BINARY_DOUBLE", null, false, null, null, true, false, null, 0);

    private readonly List<string> _events = [];

    private IRenderedComponent<CellFilterMenuItems> Menu(object? raw, string? shown, ChangeStage? stage = null, MarksMenu? marks = null, ColumnInfo? column = null) =>
        Render<CellFilterMenuItems>(p => p
            .Add(m => m.Column, column ?? Status)
            .Add(m => m.Raw, raw)
            .Add(m => m.CellText, shown)
            .Add(m => m.Stage, stage)
            .Add(m => m.Marks, marks)
            .Add(m => m.OnClose, () => _events.Add("close"))
            .Add(m => m.OnFilter, (CellFilterPick pick) =>
                _events.Add(string.Join(" | ", pick.Rows.Select(r => $"{r.Op} {r.Value}".TrimEnd())) + (pick.OrGroup ? " or" : ""))));

    private static List<string> Labels(IRenderedComponent<CellFilterMenuItems> menu) => [.. menu.FindAll("button").Select(b => b.TextContent.Trim())];

    private static Task PickAsync(IRenderedComponent<CellFilterMenuItems> menu, string label, bool shift) =>
        menu.FindAll("button").Single(b => b.TextContent.Trim() == label).ClickAsync(new MouseEventArgs { ShiftKey = shift });

    [Fact]
    public async Task A_value_offers_equals_and_not_equals_as_shown_and_hands_over_its_database_text()
    {
        var menu = Menu("O", "Offen"); // an enum by its name; the filter row holds the value

        Assert.Equal(["= Offen", "≠ Offen"], Labels(menu));
        await PickAsync(menu, "= Offen", shift: false);
        await PickAsync(menu, "≠ Offen", shift: true);

        Assert.Equal(["close", "Equals O", "close", "NotEquals O"], _events); // closed first; "≠" ignores Shift (review WP-106)
    }

    [Fact]
    public async Task A_null_cell_offers_is_null_and_is_not_null()
    {
        var menu = Menu(null, null);

        Assert.Equal(["ist NULL", "ist nicht NULL"], Labels(menu));
        await PickAsync(menu, "ist nicht NULL", shift: false);
        Assert.Equal(["close", "IsNotNull"], _events);
    }

    [Fact]
    public void A_pending_value_is_offered_disabled_with_the_reason()
    {
        var menu = Menu("O", "Offen", ChangeStage.Pending);

        Assert.All(menu.FindAll("button"), b =>
        {
            Assert.True(b.HasAttribute("disabled"));
            Assert.Equal(GridText.CellFilter_Pending, b.GetAttribute("title"));
        });
    }

    [Fact]
    public async Task Marked_cells_of_one_column_offer_their_values_read_after_the_menu_closed()
    {
        Assert.DoesNotContain(GridText.CellFilter_InMarked, Labels(Menu("O", "Offen", marks: Marks(null)))); // several columns, whole columns

        var menu = Menu("O", "Offen", marks: Marks(() =>
        {
            _events.Add("read");
            return Task.FromResult<IReadOnlyList<FilterRow>?>([new FilterRow { Column = "STATUS", Op = FilterOperator.In, Value = "O; G" }]);
        }));
        await PickAsync(menu, GridText.CellFilter_InMarked, shift: true);

        Assert.Equal(["close", "read", "In O; G or"], _events);
    }

    [Fact]
    public void Marked_cells_of_a_column_without_exact_values_are_offered_disabled_before_anything_is_read()
    {
        var menu = Menu(1.5d, "1,5", marks: Marks(() => throw new InvalidOperationException("read")), column: Measure);

        var entry = menu.FindAll("button").Single(b => b.TextContent.Trim() == GridText.CellFilter_InMarked);
        Assert.True(entry.HasAttribute("disabled"));
        Assert.Equal(GridText.CellFilter_NotComparable, entry.GetAttribute("title"));
    }

    private static MarksMenu Marks(Func<Task<IReadOnlyList<FilterRow>?>>? filterRow) =>
        new(new GridMarks(0, 1, ["c0"], false), _ => Task.CompletedTask, null, null, filterRow);
}
