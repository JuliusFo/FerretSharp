using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Filter;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>
/// The key of "apply filters" (Ctrl+Enter) reaches the open value list in the detail pane's filter bar (shortcuts.js lets it
/// through there). It is no pick: in "in" Enter toggles the highlighted value, so Ctrl+Enter after picking A and B took B
/// out again and applied only A (second pass of the code review of small-detail-pane-filters).
/// </summary>
public sealed class ValuePickerTests : ComponentTest
{
    private static readonly ColumnInfo Kundenart = new("KUNDENART", "NUMBER", null, false, 2, 0, false, false, null, 1);

    private static readonly PropertyExport KundenartEnum = new("Kundenart", "Kundenart", false, false, "KUNDENART", null, null, null, false,
        [new("Privat", "1", "1"), new("Gewerbe", "2", "2")]);

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Enter_picks_the_highlighted_value_the_apply_shortcut_does_not(bool ctrl, int picks)
    {
        var changes = new List<IReadOnlyList<string>>();
        var picker = Render<ValuePicker>(p => p
            .Add(c => c.Values, ValueTable.For(KundenartEnum, Kundenart)!)
            .Add(c => c.Chosen, ["1"])
            .Add(c => c.Multiple, true)
            .Add(c => c.OnChange, v => changes.Add(v)));
        await picker.Find(".valpick-field").ClickAsync(new MouseEventArgs());

        await picker.Find(".valpick-pop").KeyDownAsync(new KeyboardEventArgs { Key = "Enter", CtrlKey = ctrl });

        Assert.Equal(picks, changes.Count);
    }

    /// <summary>A member stored as a blank (deep review 3.84.0 clr-model, MD7): shown as chosen, and picking another keeps it.</summary>
    [Fact]
    public async Task A_member_stored_as_a_blank_can_be_chosen()
    {
        var changes = new List<IReadOnlyList<string>>();
        var picker = Render<ValuePicker>(p => p
            .Add(c => c.Values, ValueTable.For(
                new("Gesperrt", "bool", false, false, "GESPERRT", null, "KreuzConverter", "string", false, [new("false", "False", " "), new("true", "True", "X")]),
                new("GESPERRT", "CHAR", 1, false, null, null, false, false, null, 1))!)
            .Add(c => c.Chosen, [" "])
            .Add(c => c.Multiple, true)
            .Add(c => c.OnChange, v => changes.Add(v)));
        Assert.Equal("false", picker.Find(".valpick-text").TextContent);
        await picker.Find(".valpick-field").ClickAsync(new MouseEventArgs());

        await picker.FindAll(".valpick-item")[1].MouseDownAsync(new MouseEventArgs());

        Assert.Equal([" ", "X"], Assert.Single(changes));
    }
}
