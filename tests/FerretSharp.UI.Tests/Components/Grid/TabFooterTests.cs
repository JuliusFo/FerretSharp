using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.UI.Resources;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>What the footer of a table tab offers for watching it (WP-109).</summary>
public sealed class TabFooterTests : ComponentTest
{
    public TabFooterTests() => ComponentFactories.AddStub<SelectionCount>();

    private async Task<(IRenderedComponent<TabFooter> Footer, TableTab Tab)> RenderAsync(Action<TableTab>? before = null)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        before?.Invoke(tab);
        var footer = Render<TabFooter>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(f => f.Tab, tab)
            .Add(f => f.Details, App.KundenDetails));
        return (footer, tab);
    }

    private static RowPage Rows(int count, DateTimeOffset? asOf = null) =>
        new([.. Enumerable.Repeat(new RowData(RowKey.None.Instance, []), count)], count < 500, TimeSpan.Zero, asOf);

    private static Task ClickAsync(IRenderedComponent<TabFooter> footer, string text) =>
        footer.FindAll("button").Single(b => b.TextContent.Trim() == text).ClickAsync();

    /// <summary>
    /// Watched, the footer shows no snapshot time and no "several snapshots" warning: on Prod every round reads in a new snapshot,
    /// on purpose (review WP-109, 7).
    /// </summary>
    [Fact]
    public async Task Watching_starts_shows_its_counts_and_stops_from_the_footer()
    {
        var (footer, tab) = await RenderAsync(t =>
        {
            t.Loaded.Page(0, 500, Rows(500, DateTimeOffset.Now), first: true);
            t.Loaded.Page(500, 500, Rows(500, DateTimeOffset.Now.AddMinutes(1)));
        });
        Assert.Contains("Stand ", footer.Markup);
        Assert.Single(footer.FindAll(".warn")); // the second block came from another snapshot (C4)

        await ClickAsync(footer, "Beobachten");

        Assert.NotNull(tab.Watch);
        Assert.Contains("Beobachtet", footer.Markup);
        Assert.Contains("+0 neu · −0 weg · 0 geändert", footer.Markup);
        Assert.DoesNotContain("Stand ", footer.Markup);
        Assert.Empty(footer.FindAll(".warn"));
        await ClickAsync(footer, "Beobachten beenden");
        Assert.Null(tab.Watch);
        Assert.Null(tab.WatchEnd);
    }

    /// <summary>
    /// A cell still being edited: "Watch" leaves it open and says to finish it first – its value would otherwise arrive pending
    /// in the watched tab, or be lost (review WP-109, 4).
    /// </summary>
    [Fact]
    public async Task Watching_waits_for_a_cell_being_edited()
    {
        JSInterop.SetupModule("./_content/FerretSharp.UI/js/shortcuts.js").Setup<bool>("typing").SetResult(true);
        var (footer, tab) = await RenderAsync();

        await ClickAsync(footer, "Beobachten");

        Assert.Null(tab.Watch);
        Assert.Equal("Erst die Zelleingabe abschließen (Enter oder Esc), dann beobachten.", App.Shell.Notice?.Text);
    }

    /// <summary>A watch that ended by itself says why and goes on with the interval it had.</summary>
    [Fact]
    public async Task An_ended_watch_offers_to_go_on_with_its_interval()
    {
        var (footer, tab) = await RenderAsync(t =>
        {
            App.Lifecycle.StartWatch(t, TimeSpan.FromSeconds(30));
            t.StopWatch(new TabWatchEnd(TimeSpan.FromSeconds(30), null)); // what the rounds do when the time runs out
        });

        Assert.Contains("Beobachten nach 15 Minuten beendet.", footer.Markup);
        await ClickAsync(footer, "Weiter");

        Assert.Equal(TimeSpan.FromSeconds(30), tab.Watch?.Interval);
    }

    /// <summary>
    /// Review 3.83.0, A5: over a silent VPN a cancelled count never returned, and the footer went on counting with a "Cancel" that
    /// did nothing.
    /// </summary>
    [Fact]
    public async Task A_cancelled_count_lets_go_of_the_footer_at_once()
    {
        var hang = new TaskCompletionSource<long>();
        App.OnCount = () => hang.Task;
        var (footer, tab) = await RenderAsync(t => t.Loaded.Page(0, 500, Rows(500)));
        _ = ClickAsync(footer, GridText.Footer_CountRows);
        await footer.WaitForAssertionAsync(() => Assert.Contains(GridText.Footer_Counting, footer.Markup, StringComparison.Ordinal));

        await ClickAsync(footer, CommonText.Cancel);

        Assert.DoesNotContain(GridText.Footer_Counting, footer.Markup, StringComparison.Ordinal);
        Assert.Contains(footer.FindAll("button"), b => b.TextContent.Trim() == GridText.Footer_CountRows);
        hang.SetResult(12345);
        await Task.Delay(50, Ct);
        Assert.Null(tab.Loaded.Total);
    }

    /// <summary>The count is of what the grid reads – the SQL condition, not the filter rows behind it (deep review 3.83.0 read path, C4).</summary>
    [Fact]
    public async Task The_count_takes_the_filter_the_grid_reads()
    {
        var (footer, tab) = await RenderAsync(t =>
        {
            t.Loaded.Page(0, 500, Rows(500));
            t.StartCondition("");
            t.EditCondition("ID > 3");
            t.ApplyCondition();
        });

        await ClickAsync(footer, GridText.Footer_CountRows);

        var data = await App.Hub.ScopeOfWorkspace(tab.WorkspaceId).Workspaces.GetDataAsync(tab.WorkspaceId, Ct);
        await data.Received(1).CountAsync(Arg.Any<Core.Schema.TableDetails>(), Core.Query.RowFilter.Where("ID > 3"), Arg.Any<CancellationToken>());
        Assert.NotNull(tab.Loaded.Total);
    }

    /// <summary>Rows read again while counting – by a watch round, a new C# model – and nobody told the footer (A4).</summary>
    [Fact]
    public async Task A_count_of_the_rows_before_a_reload_is_dropped()
    {
        var count = new TaskCompletionSource<long>();
        var asked = new TaskCompletionSource();
        App.OnCount = () => { asked.TrySetResult(); return count.Task; };
        var (footer, tab) = await RenderAsync(t => t.Loaded.Page(0, 500, Rows(500)));
        var click = ClickAsync(footer, GridText.Footer_CountRows);
        await asked.Task.WaitAsync(Ct);

        tab.Loaded.Reload([0], endHeld: true);
        count.SetResult(10_000);
        await click;

        Assert.Null(tab.Loaded.Total);
    }

    /// <summary>A new query just began: the number is another one's, until its first block says its own (A7).</summary>
    [Fact]
    public async Task No_number_shows_before_the_first_block()
    {
        var (footer, tab) = await RenderAsync(t => t.Loaded.Page(0, 500, Rows(7)));
        Assert.Contains("7", footer.Find("footer span strong").TextContent, StringComparison.Ordinal);
        tab.Loaded.Begin();
        footer.Render();
        Assert.Empty(footer.FindAll("footer span strong"));
    }
}
