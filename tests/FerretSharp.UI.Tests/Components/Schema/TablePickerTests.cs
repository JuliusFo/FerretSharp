using Bunit;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The table picker (small-fk-target-picker) with its menu (<c>MenuButton</c>): what the keyboard does and where the focus
/// goes. The ranking itself is <c>TablePickList</c>'s (Core tests).
/// </summary>
public sealed class TablePickerTests : ComponentTest
{
    private static readonly TableSummary Kunden = new("APP_USER", "KUNDEN", TableKind.Table);
    private static readonly TableSummary Auftrag = new("APP_USER", "AUFTRAG", TableKind.Table);
    private static readonly TableSummary Position = new("APP_USER", "AUFTRAG_POSITION", TableKind.Table);

    private TableRef? _picked;

    /// <summary>The picker's button (<see cref="ComponentTest.ReferenceOf"/>).</summary>
    private string _button = "";

    private IRenderedComponent<TablePicker> RenderPicker()
    {
        var picker = Render<TablePicker>(p => p
            .Add(t => t.Tables, [Kunden, Auftrag, Position])
            .Add(t => t.ValueChanged, (TableRef? table) => _picked = table));
        _button = ReferenceOf(picker.Find("button.table-pick"));
        return picker;
    }

    private static async Task OpenAsync(IRenderedComponent<TablePicker> picker) => await picker.Find("button.table-pick").ClickAsync(new MouseEventArgs());

    private static Task TypeAsync(IRenderedComponent<TablePicker> picker, string text) =>
        picker.Find(".popover-search input").InputAsync(new ChangeEventArgs { Value = text });

    [Fact]
    public async Task Enter_in_the_field_takes_the_first_match_closes_the_menu_and_focuses_the_button()
    {
        var picker = RenderPicker();
        await OpenAsync(picker);
        await TypeAsync(picker, "posi");

        await picker.Find(".popover-search input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }); // bubbles to the picker's handler

        Assert.Equal(Position.Ref, _picked);
        Assert.Empty(picker.FindAll(".popover"));
        AssertFocused(_button);
    }

    /// <summary>
    /// Escape gives the focus back to the button – it was left on the gone menu, and the keyboard started from the page
    /// (backlog after small-fk-target-picker, fixed in fix/robustness without a test). The next opening starts empty.
    /// </summary>
    [Fact]
    public async Task Escape_closes_the_menu_focuses_the_button_and_the_next_opening_starts_with_an_empty_field()
    {
        var picker = RenderPicker();
        await OpenAsync(picker);
        await TypeAsync(picker, "auf");
        Assert.Equal(2, picker.FindAll(".table-pick-row").Count);

        await picker.Find(".popover").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(picker.FindAll(".popover"));
        Assert.Null(_picked);
        AssertFocused(_button);

        await OpenAsync(picker);
        Assert.Equal("", picker.Find(".popover-search input").GetAttribute("value") ?? "");
        Assert.Equal(3, picker.FindAll(".table-pick-row").Count);
    }
}
