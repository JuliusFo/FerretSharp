using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Grid;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>A field of the form hands on what is typed and shows it, until Esc drops it or the row's value takes its place.</summary>
public sealed class FormFieldViewTests : ComponentTest
{
    /// <summary>A short text is an input, a long one a text area.</summary>
    [Theory]
    [InlineData(50, "input")]
    [InlineData(2000, "textarea")]
    public async Task Typed_text_arrives_as_it_is_and_esc_shows_the_value_again(int length, string element)
    {
        var typed = new List<string>();
        var taken = new List<string>();
        var view = Render<FormFieldView>(p => p
            .Add(c => c.Field, Name("Meier", length))
            .Add(c => c.Id, "name")
            .Add(c => c.OnTyped, (_, text) => typed.Add(text))
            .Add(c => c.OnCommit, (_, text) =>
            {
                taken.Add(text);
                return null;
            })
            .Add(c => c.OnDiscard, _ => { })
            .Add(c => c.OnJump, _ => { })
            .Add(c => c.OnCopy, _ => Task.CompletedTask)
            .Add(c => c.TableLabel, _ => ""));
        string? Shown() => view.Find(element).GetAttribute("value");
        Assert.Equal("Meier", Shown());

        await view.Find(element).InputAsync("Meier ");
        Assert.Equal("Meier ", Shown()); // the blank stays, more follows
        await view.Find(element).InputAsync("Meier & Co");
        Assert.Equal("Meier & Co", Shown());
        Assert.Equal(["Meier ", "Meier & Co"], typed);

        await view.Find(element).KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal("Meier", Shown());

        await view.Find(element).InputAsync("Schulz");
        await view.Find(element).BlurAsync(new FocusEventArgs());
        Assert.Equal(["Schulz"], taken);

        view.Render(p => p.Add(c => c.Field, Name("SCHULZ", length))); // what a trigger or the check made of it
        Assert.Equal("SCHULZ", Shown());
    }

    private static FormField Name(string value, int length)
    {
        var details = new TableDetails(TestApp.Kunden, [new ColumnInfo("NAME", "VARCHAR2", length, true, null, null, false, false, null, 1)], [], [], false);
        return RowForm.Fields(details, TablePresentation.Plain(details), new FormRow(new RowData(RowKey.None.Instance, [value]), null), true, [], null, []).Single();
    }
}
