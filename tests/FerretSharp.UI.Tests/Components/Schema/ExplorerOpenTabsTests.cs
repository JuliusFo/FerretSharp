using Bunit;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// Review 3.76.0 structure, B6: the explorers of all open connections stay mounted; each marks the open and the active tab of
/// its own connection, not those of the connection shown.
/// </summary>
public sealed class ExplorerOpenTabsTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public ExplorerOpenTabsTests()
    {
        Services.AddSingleton(new FavoriteService(new FavoriteStore(_folder.Combine("favorites.json")), NullLogger<FavoriteService>.Instance));
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
    }

    [Fact]
    public async Task An_explorer_in_the_background_marks_the_tabs_of_its_own_connection()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        var dev = await App.OpenAsync(TestApp.Profile("Dev")); // shown
        Assert.NotNull(App.Shell.OpenTable(TestApp.Kunden)); // a tab in the connection shown only

        var background = Render(test);
        var shown = Render(dev);

        Assert.Empty(background.FindAll(".table-item.open"));
        Assert.Empty(background.FindAll(".table-item.active"));
        Assert.Single(shown.FindAll(".table-item.open.active"));
    }

    /// <summary>"Reload schema" from the palette reads as the ↻ does – once, and only for the connection shown.</summary>
    [Fact]
    public async Task Reload_schema_reads_the_shown_connection_again()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        var dev = await App.OpenAsync(TestApp.Profile("Dev"));
        var background = Render(test);
        var shown = Render(dev);
        App.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "NEU", TableKind.Table)];

        await shown.InvokeAsync(App.Shell.RequestSchemaReload);

        await shown.WaitForAssertionAsync(() =>
        {
            Assert.Contains("NEU", shown.Markup, StringComparison.Ordinal);
            Assert.False(shown.Find(".sidebar-head button.icon-btn").HasAttribute("disabled")); // free again, nothing else renders it
        });
        Assert.DoesNotContain("NEU", background.Markup, StringComparison.Ordinal);
    }

    /// <summary>
    /// Deep review 3.84.0 schema-objects, A7: cancelled, the search said "no source contains …" for a text never searched to the end, or
    /// showed the hits of the search before.
    /// </summary>
    [Fact]
    public async Task A_cancelled_source_search_shows_no_result_of_another_text()
    {
        App.Dictionary = reader => reader.SearchSourceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (call.ArgAt<string>(1) == "langsam")
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
            }

            return (IReadOnlyList<SourceHit>)[new SourceHit(TestApp.Rechnung.Ref, PlSqlPart.Spec, 3, "  schnell := 1;")];
        });
        var explorer = Render(await App.OpenAsync(TestApp.Profile("Test")));
        await FireAsync(explorer, ".explorer-sections .seg:nth-child(2)", e => e.ClickAsync());
        await FireAsync(explorer, ".source-toggle", e => e.ClickAsync());

        async Task SearchAsync(string text)
        {
            await FireAsync(explorer, ".explorer-search input", e => e.InputAsync(text));
            _ = FireAsync(explorer, ".explorer-search", e => e.KeyDownAsync("Enter"));
        }

        await SearchAsync("schnell");
        await explorer.WaitForElementAsync(".source-hit");

        await SearchAsync("langsam");
        await explorer.WaitForElementAsync(".source-hits .spinner");
        await FireAsync(explorer, ".source-hits .btn.ghost", e => e.ClickAsync());

        await explorer.WaitForAssertionAsync(() => Assert.Equal("Die Suche nach „langsam“ wurde abgebrochen.", explorer.Find(".source-hits .sidebar-empty").TextContent.Trim()));
        Assert.Empty(explorer.FindAll(".source-hit"));
    }

    /// <summary>A3: in a schema that is not the login user's an empty list says that only visible objects are in it.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("ERP", true)]
    public async Task An_empty_list_of_another_schema_says_that_rights_may_be_missing(string? schema, bool said)
    {
        App.Tables = [];
        var explorer = Render(await App.OpenAsync(TestApp.Profile("Test") with { DefaultSchema = schema }));

        Assert.Equal(said, explorer.Find(".sidebar-empty").TextContent.Contains("nicht dein eigenes Schema", StringComparison.Ordinal));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }

    private IRenderedComponent<Explorer> Render(ConnectionScope scope) => Render<Explorer>(p => p
        .AddCascadingValue(scope.Active)
        .AddCascadingValue(scope)
        .AddCascadingValue(scope.Presentations)
        .AddCascadingValue(App.Shell)
        .AddCascadingValue(App.Lifecycle));
}
