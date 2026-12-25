using Bunit;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Filter;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>
/// The column list of the filter bar grows with its longest row, up to the window's right edge, which the picker measures
/// before the list shows (dom.js roomBeside). After Escape the field keeps the focus, and typing opens the list again: the
/// window may have shrunk or the dock opened since, so that opening measures too (review fix-column-list-names) – but it
/// opens at once, so a Tab right after the typing takes the match even while the measuring has not answered yet.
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

    [Fact]
    public async Task Tab_right_after_typing_takes_the_match_while_the_room_is_still_being_measured()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var details = App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        };
        var measuring = Dom.Setup<int?>("roomBeside", _ => true); // no answer yet: a busy page
        string? picked = null;

        var picker = Render<ColumnPicker>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations)
            .Add(c => c.Details, details)
            .Add(c => c.Value, "ID")
            .Add(c => c.OnChange, (string name) => picked = name));

        var typing = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "NAME" });
        await picker.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Tab" });

        Assert.Equal("NAME", picked);
        measuring.SetResult(400);
        await typing;
    }

    /// <summary>The field shows the typed text while the list is open, the column's name otherwise.</summary>
    [Fact]
    public async Task The_field_shows_what_was_typed_and_after_escape_the_column_again()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        Dom.Setup<int?>("roomBeside", _ => true).SetResult(500);
        var picker = Render<ColumnPicker>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Presentations)
            .Add(c => c.Details, App.KundenDetails)
            .Add(c => c.Value, "ID"));
        string? Shown() => picker.Find("input").GetAttribute("value");
        await picker.Find("input").FocusAsync(new FocusEventArgs());
        Assert.Equal("ID", Shown());

        await picker.Find("input").InputAsync("na");
        Assert.Equal("na", Shown());
        await picker.Find("input").InputAsync("nam ");
        Assert.Equal("nam ", Shown());

        await picker.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal("ID", Shown());

        await picker.Find("input").InputAsync("x"); // typed again: the list opens with it
        Assert.Equal("x", Shown());
        Assert.NotEmpty(picker.FindAll(".colpick-pop"));
    }
}
