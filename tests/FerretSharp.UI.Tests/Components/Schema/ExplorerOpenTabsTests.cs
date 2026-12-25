using Bunit;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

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
