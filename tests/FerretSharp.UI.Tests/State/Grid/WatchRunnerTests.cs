using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>The rounds of a watched tab (WP-109): what a round shows, when rounds pause and why a watch ends.</summary>
public sealed class WatchRunnerTests
{
    private readonly CountingTimeProvider _time = new();
    private readonly ReadSession _reads = new(new ConnectionManager(Substitute.For<IConnectionStore>(), new InMemorySecretStore()), Substitute.For<IDatabaseConnector>());
    private readonly TableTab _tab = new(Guid.NewGuid(), new TableSummary("APP", "AUFTRAG", TableKind.Table));
    private readonly FakeGrid _grid = new();

    private static RowData Row(int id, string status) => new(new RowKey.PrimaryKey([id]), [id, status]);

    private TabWatch Start()
    {
        _tab.StartWatch(TabWatch.DefaultInterval, _time.GetUtcNow(), _reads);
        return _tab.Watch!;
    }

    [Fact]
    public async Task Changed_values_are_redrawn_in_place_with_the_positions_of_the_grid()
    {
        _grid.Held = [Row(1, "Offen"), Row(2, "Offen"), Row(3, "Offen")];
        _grid.Read = [Row(1, "Offen"), Row(2, "Geliefert"), Row(3, "Offen")];
        _grid.Visible = (1, 2);
        var watch = Start();
        var runner = new WatchRunner(_tab, _grid, _time);

        await runner.RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Equal(new PageSpec(0, 2 + 1 + WatchRunner.Margin), Assert.Single(_grid.Pages)); // from row 0: the margin above is cut
        var (first, rows) = Assert.Single(_grid.Redraws);
        Assert.Equal(0, first);
        Assert.Equal(1, Assert.Single(rows).Position);
        Assert.Equal(0, _grid.Reloads);
        Assert.Equal(1, _grid.Changes);
    }

    /// <summary>A row inserted moves the others: the grid reloads, and the changed cells light up when their rows arrive again.</summary>
    [Fact]
    public async Task Moved_rows_reload_the_grid_and_flash_by_key_afterwards()
    {
        _grid.Held = [Row(1, "Offen"), Row(2, "Offen")];
        _grid.Read = [Row(9, "Neu"), Row(1, "Offen"), Row(2, "Storniert")];
        var watch = Start();

        await new WatchRunner(_tab, _grid, _time).RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Equal(1, _grid.Reloads);
        Assert.Empty(_grid.Redraws);
        Assert.Equal([1], watch.TakeFlash(new RowKey.PrimaryKey([2])));
        Assert.True(watch.Rows.IsNew(new RowKey.PrimaryKey([9])));
    }

    /// <summary>The grid read from row 0 while the round read (F5, filter, sort): the positions no longer match, nothing shows.</summary>
    [Fact]
    public async Task A_round_read_before_a_new_query_is_dropped()
    {
        _grid.Held = [Row(1, "Offen")];
        _grid.Read = [Row(2, "Offen")];
        _grid.DuringRead = () => _grid.QueryVersion++;
        var watch = Start();

        await new WatchRunner(_tab, _grid, _time).RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Equal(0, _grid.Reloads);
        Assert.Equal(0, watch.Rows.NewRows);
    }

    /// <summary>
    /// No round while the tab is not shown (another tab in front, window minimized: no visible rows); after the time limit the
    /// watch ends by itself and the footer offers to go on with the same interval.
    /// </summary>
    [Fact]
    public async Task Rounds_pause_while_the_tab_is_hidden_and_the_watch_ends_after_its_time()
    {
        _grid.Held = [Row(1, "Offen")];
        _grid.Read = [Row(1, "Offen")];
        _grid.IsShown = false;
        var watch = Start();
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();

        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _time.Timers >= 2, "the next wait");
        Assert.Empty(_grid.Pages);

        _grid.IsShown = true;
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _grid.Pages.Count == 1, "a round once shown");

        await Wait.UntilAsync(() => _time.Timers >= 3, "the wait after the round");
        _time.Advance(TabWatch.MaxDuration);
        await runner.Loop;
        Assert.Null(_tab.Watch);
        Assert.Equal(new TabWatchEnd(watch.Interval, null), _tab.WatchEnd);
    }

    [Fact]
    public async Task A_read_that_fails_ends_the_watch_with_the_reason()
    {
        _grid.Fail = new RefusedException("Nicht verbunden.");
        Start();
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();

        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");
        _time.Advance(TabWatch.DefaultInterval);
        await runner.Loop;

        Assert.Null(_tab.Watch);
        Assert.Equal("Nicht verbunden.", _tab.WatchEnd?.Error);
    }

    /// <summary>A new interval starts the wait anew: from 30 s down to 5 s the next round does not wait out the 30 s.</summary>
    [Fact]
    public async Task A_new_interval_starts_the_wait_anew()
    {
        _grid.Held = [Row(1, "Offen")];
        _grid.Read = [Row(1, "Offen")];
        _tab.StartWatch(TimeSpan.FromSeconds(30), _time.GetUtcNow(), _reads);
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();
        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");

        _tab.Watch!.SetInterval(TimeSpan.FromSeconds(5));
        await Wait.UntilAsync(() => _time.DueTimes.Contains(TimeSpan.FromSeconds(5)), "the wait with the new interval");
        _time.Advance(TimeSpan.FromSeconds(5));

        await Wait.UntilAsync(() => _grid.Pages.Count == 1, "a round after five seconds");
    }

    /// <summary>Closing a watched tab stops its watch; stopped, not ended by itself, it leaves no notice in the footer.</summary>
    [Fact]
    public void Closing_a_watched_tab_stops_the_watch_without_a_notice()
    {
        Start();

        _tab.StopWork();

        Assert.Null(_tab.Watch);
        Assert.Null(_tab.WatchEnd);
    }

    private sealed class FakeGrid : IWatchedGrid
    {
        public IReadOnlyList<RowData?> Held { get; set; } = [];

        public IReadOnlyList<RowData> Read { get; set; } = [];

        public (int First, int Last)? Visible { get; set; } = (0, 0);

        public Exception? Fail { get; set; }

        public Action? DuringRead { get; set; }

        public List<PageSpec> Pages { get; } = [];

        public List<(int First, IReadOnlyList<WatchedRow> Rows)> Redraws { get; } = [];

        public int Reloads { get; private set; }

        public int Changes { get; private set; }

        public bool IsShown { get; set; } = true;

        public int QueryVersion { get; set; }

        public int? HeldEnd => null;

        public Task<(int First, int Last)?> VisibleRowsAsync() => Task.FromResult(Visible);

        public RowData? RowAt(int index) => index < Held.Count ? Held[index] : null;

        public Task<RowPage> ReadAsync(PageSpec page, CancellationToken cancellationToken)
        {
            lock (Pages)
            {
                Pages.Add(page);
            }

            if (Fail is { } fail)
            {
                throw fail;
            }

            DuringRead?.Invoke();
            return Task.FromResult(new RowPage(Read, true, TimeSpan.Zero));
        }

        public Task RedrawAsync(int first, IReadOnlyList<WatchedRow> rows)
        {
            Redraws.Add((first, rows));
            return Task.CompletedTask;
        }

        public Task ReloadAsync()
        {
            Reloads++;
            return Task.CompletedTask;
        }

        public void Changed() => Changes++;
    }
}
