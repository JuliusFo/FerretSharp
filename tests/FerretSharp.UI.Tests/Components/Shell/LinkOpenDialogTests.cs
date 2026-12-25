using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>What the confirmation of a link from outside shows, and where it lies (deep review 3.84.0 outside-input, OL4, OL5, OL8, OL11).</summary>
public sealed class LinkOpenDialogTests : ComponentTest
{
    private IRenderedComponent<LinkOpenDialog> Open(string parameters, params ConnectionProfile[] profiles) => Render<LinkOpenDialog>(p => p
        .AddCascadingValue(App.Shell)
        .Add(d => d.Lifecycle, App.Lifecycle)
        .Add(d => d.Request, IncomingLink.Read("ferretsharp://open?s=APP_USER&t=KUNDEN&" + parameters, profiles)));

    private static IEnumerable<string> Filters(IRenderedComponent<LinkOpenDialog> dialog) => dialog.FindAll(".link-facts dd:nth-of-type(2) code").Select(c => c.TextContent);

    /// <summary>OL4: a link that comes while another question is open lay under it and took its focus – Enter answered what nobody saw.</summary>
    [Fact]
    public void A_link_lies_above_a_question_already_open()
    {
        App.Shell.ShowError(new DatabaseException("the other question"), maskValues: false);
        App.Shell.ShowIncomingLink(IncomingLink.Read("ferretsharp://open?v=1&s=APP_USER&t=KUNDEN", []));

        var host = Render<DialogHost>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Editing).Add(h => h.Lifecycle, App.Lifecycle));

        var dialogs = host.FindAll(".modal.dialog");
        Assert.Equal(2, dialogs.Count);
        Assert.Contains("link-dialog", dialogs[^1].ClassList);
    }

    /// <summary>OL5: OF(U+200B)FEN read like OFFEN and finds nothing; so do a line break and a blank at the end.</summary>
    [Theory]
    [InlineData("OF%E2%80%8BFEN", "STATUS = OF[U+200B]FEN")]
    [InlineData("OFFEN%20", "STATUS = OFFEN\u2423")]
    [InlineData("A%0D%0AB", "STATUS = A\u21b5B")]
    [InlineData("A%C2%A0B%20C", "STATUS = A[U+00A0]B C")]
    public void Characters_nobody_sees_are_shown_in_values(string value, string shown)
    {
        Assert.Equal([shown], Filters(Open($"v=1&f=STATUS,equals,{value}")));
        Assert.Equal([$"hat AUFTRAG [KUNDE_ID] ({shown})"], Filters(Open($"v=3&r=1,has,child,,AUFTRAG,1,ID,KUNDE_ID&h=1,1,STATUS,equals,{value}")));
    }

    /// <summary>OL11: invoice and delivery address are two relationships to one table; both links read alike.</summary>
    [Fact]
    public void A_relation_filter_names_its_foreign_key_columns() =>
        Assert.Equal(["hat ADRESSE [LIEFER_MANDANT, LIEFER_ID] \u203a LAND [LAND_ID]"],
            Filters(Open("v=3&r=1,has,parent,,ADRESSE,2,LIEFER_MANDANT,MANDANT,LIEFER_ID,ID,parent,,LAND,1,LAND_ID,ID")));

    /// <summary>OL8: the port cannot be read, but the link named an address – and it is not the receiver's.</summary>
    [Fact]
    public void An_address_nobody_can_read_is_named_in_the_warning()
    {
        var dialog = Open("v=1&c=Test&a=db01%3A99999%2FX", TestApp.Profile("Test"));

        Assert.Contains("db01:99999/X", dialog.Find("p.field-error").TextContent, StringComparison.Ordinal);
    }
}
