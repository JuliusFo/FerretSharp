using Bunit;
using FerretSharp.UI.Components.Schema;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The grantee filter of the schema's privileges takes a known name while it is typed. It wrote the name as Oracle spells it
/// into the field at once: letters typed meanwhile were gone, and a blank at the end never stayed.
/// </summary>
public sealed class GrantListViewTests : ComponentTest
{
    [Fact]
    public async Task The_field_keeps_what_was_typed_until_it_is_left_although_the_filter_applies()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenGrantList()!;
        var view = Render<GrantListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).Add(c => c.Tab, tab));
        string? Shown() => view.Find(".grant-filter").GetAttribute("value");

        await FireAsync(view, ".grant-filter", e => e.InputAsync("public")); // PUBLIC is always a known grantee
        Assert.Equal("PUBLIC", tab.Grantee);
        Assert.Equal("public", Shown());

        await FireAsync(view, ".grant-filter", e => e.InputAsync("public_ro")); // typed on: no known name, the filter stays until it is taken
        Assert.Equal("PUBLIC", tab.Grantee);
        Assert.Equal("public_ro", Shown());

        await FireAsync(view, ".grant-filter", e => e.ChangeAsync("public_ro")); // left
        Assert.Equal("PUBLIC_RO", tab.Grantee);
        Assert.Equal("PUBLIC_RO", Shown());

        await FireAsync(view, ".grant-filter", e => e.InputAsync(""));
        Assert.Null(tab.Grantee);
        Assert.Equal("", Shown() ?? "");
    }
}
