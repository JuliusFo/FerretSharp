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
    private ConnectionScope? _scope;

    public QuickPaletteTests()
    {
        // What the box injects besides the app's services: favorites, scripts and the objects opened last.
        Services.AddSingleton(new FavoriteService(new FavoriteStore(_folder.Combine("favorites.json")), NullLogger<FavoriteService>.Instance));
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
        Services.AddSingleton(new RecentObjects(new RecentObjectStore(_folder.Combine("recent-objects")), NullLogger<RecentObjects>.Instance, App.Time));
    }

    private async Task<IRenderedComponent<QuickPalette>> RenderBoxAsync()
    {
        var scope = _scope = await App.OpenAsync(TestApp.Profile("Test"));
        await TestApp.SettleModelAsync(scope); // its end drops the columns once more, and nothing renders the box here then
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
        box.InvokeAsync(() => box.Find(".popover-search input").InputAsync(new ChangeEventArgs { Value = text })); // the favorites read meanwhile render the box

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

    /// <summary>A failed or cancelled read says so instead of "Loading columns …"; the next opening reads again (review WP-88).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_or_cancelled_read_of_the_columns_says_so_and_the_next_opening_reads_again(bool cancelled)
    {
        App.FailColumns = () => cancelled
            ? new OperationCanceledException()
            : new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
        var box = await RenderBoxAsync();

        await TypeAsync(box, ".id");

        var said = cancelled ? ShellText.Palette_ColumnsCancelled : "ORA-00942";
        await box.WaitForAssertionAsync(() => Assert.Contains(said, box.Find(".palette-note").TextContent, StringComparison.Ordinal));
        App.FailColumns = null;
        App.Shell.ClosePalette();
        App.Shell.TogglePalette(commands: false);
        box.Render();
        await TypeAsync(box, ".id");

        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));
    }

    /// <summary>
    /// The C# model loaded again while the box read (review WP-88): what the box read is out of date, it reads again at once –
    /// "Loading columns …" stays not until the next key.
    /// </summary>
    [Fact]
    public async Task A_read_overtaken_by_a_new_load_of_the_model_is_read_again_at_once()
    {
        var reads = 0;
        var first = new TaskCompletionSource();
        App.OnColumns = () => Interlocked.Increment(ref reads) == 1 ? first.Task : Task.CompletedTask;
        var box = await RenderBoxAsync();
        await TypeAsync(box, "kunden.i");
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 1, "the first read");

        _scope!.Active.Schema!.ForgetColumns();
        first.SetResult();

        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));
        Assert.Equal(2, Volatile.Read(ref reads));
    }

    /// <summary>
    /// A read that ends after a newer one started sets nothing (review WP-88): cancelled, it said "cancelled" over the
    /// columns the newer read had found, until the box opened again.
    /// </summary>
    [Fact]
    public async Task An_older_read_ending_after_a_newer_one_leaves_the_newer_one_s_columns()
    {
        var reads = 0;
        var first = new TaskCompletionSource();
        App.OnColumns = () => Interlocked.Increment(ref reads) == 1 ? first.Task : Task.CompletedTask;
        var box = await RenderBoxAsync();
        await TypeAsync(box, "kunden.");
        await Wait.UntilAsync(() => Volatile.Read(ref reads) == 1, "the first read");

        _scope!.Active.Schema!.ForgetColumns(); // the C# model loads again
        await TypeAsync(box, "kunden.i");
        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));

        first.SetException(new OperationCanceledException()); // the old session went
        await Task.Delay(100, Ct); // time for the old read to say anything
        box.Render();

        Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent);
        Assert.Empty(box.FindAll(".palette-note"));
    }

    /// <summary>
    /// An object found by its quoted name with a dot comes along – without "nothing found" of the columns above it
    /// (review WP-88).
    /// </summary>
    [Fact]
    public async Task An_object_with_a_dot_in_its_name_shows_without_nothing_found_of_the_columns()
    {
        var archiv = new TableSummary(TestApp.Kunden.Owner, "KUNDEN.ARCHIV", TableKind.Table);
        App.Tables = [TestApp.Kunden, archiv];
        var box = await RenderBoxAsync();

        await TypeAsync(box, "kunden.archiv");

        await box.WaitForAssertionAsync(() =>
        {
            Assert.Empty(box.FindAll(".palette-note")); // read the columns: none found
            Assert.Equal("KUNDEN.ARCHIV", box.Find(".palette-row .name").TextContent);
        });
        Assert.Empty(box.FindAll(".palette-column"));
    }

    /// <summary>
    /// A schema shown from the cache is being checked (WP-47): the box waits for the check instead of reading the columns the
    /// check drops right after – on the explorer session, ahead of the check (review WP-88).
    /// </summary>
    [Fact]
    public async Task A_dot_while_the_schema_from_the_cache_is_checked_reads_after_the_check()
    {
        var reads = 0;
        App.OnColumns = () =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };
        var box = await RenderBoxAsync();
        var schema = _scope!.Active.Schema!;
        schema.Fill(schema.State!);
        Assert.True(schema.IsChecking);

        await TypeAsync(box, "kunden.i");
        await box.WaitForAssertionAsync(() => Assert.Contains(ShellText.Palette_ColumnsLoading, box.Find(".palette-note").TextContent, StringComparison.Ordinal));
        await Task.Delay(100, Ct); // time for a read that should not come
        Assert.Equal(0, Volatile.Read(ref reads));

        await schema.LoadAsync(Ct);

        await box.WaitForAssertionAsync(() => Assert.Equal("KUNDEN.ID", box.Find(".palette-column .name").TextContent));
        Assert.Equal(1, Volatile.Read(ref reads));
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

    /// <summary>OT7: searched, the table created, searched again – the hits of the schema before stood there.</summary>
    [Fact]
    public async Task The_same_search_finds_what_a_reload_of_the_schema_brought()
    {
        var box = await RenderBoxAsync();
        await TypeAsync(box, "neu");
        Assert.DoesNotContain("NEUE_TABELLE", box.Markup, StringComparison.Ordinal);
        App.Tables = [TestApp.Kunden, new TableSummary("APP_USER", "NEUE_TABELLE", TableKind.Table)];

        await _scope!.Active.Schema!.RefreshAsync(Ct);
        box.Render();

        await box.WaitForAssertionAsync(() => Assert.Contains("NEUE_TABELLE", box.Markup, StringComparison.Ordinal));
    }
}
