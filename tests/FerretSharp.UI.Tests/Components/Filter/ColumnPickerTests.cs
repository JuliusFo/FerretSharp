using Bunit;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Filter;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>
/// The column list of the filter bar grows with its longest row, up to the window's right edge, which the picker measures
/// before the list shows (dom.js roomBeside). After Escape the field keeps the focus, and typing opens the list again: the
/// window may have shrunk or the dock opened since, so that opening measures too (review fix-column-list-names).
/// </summary>
public sealed class ColumnPickerTests : ComponentTest
{
    [Fact]
    public async Task Typing_after_escape_opens_the_list_with_the_room_measured_anew()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        Dom.Setup<int?>("roomBeside", _ => true).SetResult(500);

        var picker = Render<ColumnPicker>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations)
            .Add(c => c.Details, App.KundenDetails)
            .Add(c => c.Value, App.KundenDetails.Columns[0].Name));

        await picker.Find("input").FocusAsync(new FocusEventArgs());
        Assert.Contains("--room: 500px", picker.Find(".colpick-pop").GetAttribute("style"));

        await picker.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(picker.FindAll(".colpick-pop"));

        Dom.Setup<int?>("roomBeside", _ => true).SetResult(300); // the dock opened: the field moved to the right
        await picker.Find("input").InputAsync(new ChangeEventArgs { Value = "N" });

        Assert.Contains("--room: 300px", picker.Find(".colpick-pop").GetAttribute("style"));
        Dom.VerifyInvoke("roomBeside", calledTimes: 2);
    }
}
