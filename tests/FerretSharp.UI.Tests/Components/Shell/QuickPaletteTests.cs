using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The column search of the quick open box (WP-88): a dot reads the columns once and says so meanwhile, a failed read says
/// why and a new opening tries again, and Enter on a column opens the table's data view with the jump to the column.
/// </summary>
public sealed class QuickPaletteTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public QuickPaletteTests()
    {
        // What the box injects besides the app's services: favorites, scripts and the objects opened last.
        Services.AddSingleton(new FavoriteService(new FavoriteStore(_folder.Combine("favorites.json")), NullLogger<FavoriteService>.Instance));
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
        Services.AddSingleton(new RecentObjects(new RecentObjectStore(_folder.Combine("recent-objects")), NullLogger<RecentObjects>.Instance, App.Time));
    }

    private async Task<IRenderedComponent<QuickPalette>> RenderBoxAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        App.Shell.TogglePalette(commands: false);
        return Render<QuickPalette>(p => p
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Window)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Presentations)
            .Add(b => b.ActionState, () => new ShellActionContext(
                InExplorer: false, Connected: true, ActiveTab: null, Writable: true, LinkedProject: false, CanGoBack: false, CanGoForward: false,
                PreviousConnection: false)));
    }

    private static Task TypeAsync(IRenderedComponent<QuickPalette> box, string text) =>
        box.Find(".popover-search input").InputAsync(new ChangeEventArgs { Value = text });

    [Fact]
    public async Task A_dot_reads_the_columns_and_enter_opens_the_data_view_with_the_jump_to_the_column()
    {
        var read = new TaskCompletionSource();
        App.OnColumns = () => read.Task;
        var box = await RenderBoxAsync();

        await TypeAsync(box, "kunden.i");

        await box.WaitForAssertionAsync(() => Assert.Contains(ShellText.Palette_ColumnsLoading, box.Find(".palette-note").TextContent, StringComparison.Ordinal));
        read.SetResult();
        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));

        await box.Find(".palette-pop").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        var tab = Assert.IsType<TableTab>(App.Shell.ActiveTab);
        Assert.Equal(TestApp.Kunden, tab.Table);
        Assert.Equal(TabMode.Data, tab.Mode);
        Assert.Equal("ID", tab.JumpToColumn);
        Assert.Null(App.Shell.Palette);
    }

    [Fact]
    public async Task A_failed_read_of_the_columns_says_why_and_the_next_opening_reads_again()
    {
        App.FailColumns = () => new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
        var box = await RenderBoxAsync();

        await TypeAsync(box, ".id");

        await box.WaitForAssertionAsync(() => Assert.Contains("ORA-00942", box.Find(".palette-note").TextContent, StringComparison.Ordinal));
        App.FailColumns = null;
        App.Shell.ClosePalette();
        App.Shell.TogglePalette(commands: false);
        box.Render();
        await TypeAsync(box, ".id");

        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));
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
}
