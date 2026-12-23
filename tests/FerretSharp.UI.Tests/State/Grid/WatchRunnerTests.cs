using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Resources;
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
        watch.FlashAfterReload([new WatchedRow(0, Row(7, "Offen"), [1])]); // a reload superseded by scrolling never showed it
        var runner = new WatchRunner(_tab, _grid, _time);

        await runner.RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Null(watch.TakeFlash(new RowKey.PrimaryKey([7]))); // not minutes later either (review WP-109, 14)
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

    /// <summary>
    /// A row appended behind the last one while the tab is scrolled: the end counts from the first row read (deep review 3.83.0 read
    /// path, C6 – the fake never had an end).
    /// </summary>
    [Fact]
    public async Task An_appended_row_reloads_a_scrolled_grid_that_holds_all_rows()
    {
        _grid.Held = [.. Enumerable.Range(0, 120).Select(i => Row(i, "Offen"))];
        _grid.Read = [.. Enumerable.Range(50, 71).Select(i => Row(i, "Offen"))]; // from row 50 on: 70 held ones and one more
        _grid.HeldEnd = 120;
        _grid.Visible = (100, 110);

        await new WatchRunner(_tab, _grid, _time).RoundAsync(Start(), TestContext.Current.CancellationToken);

        Assert.Equal(1, _grid.Reloads);
    }

    /// <summary>
    /// On a read-only profile a round reads in a new snapshot – except from row 0, where the first page starts one itself (review
    /// WP-109, 11: twice per round over the VPN).
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(100, true)]
    public async Task A_round_starts_a_new_snapshot_unless_it_reads_from_row_0(int first, bool newSnapshot)
    {
        _grid.Visible = (first, first + 10);
        var watch = Start();

        await new WatchRunner(_tab, _grid, _time).RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Equal(newSnapshot, Assert.Single(_grid.NewSnapshots));
    }

    /// <summary>
    /// After a round that reloaded the grid the next one waits an interval: between two blocks of the reload the grid is not
    /// loading for a moment, and a round would compare with half reloaded rows (review WP-109, N4).
    /// </summary>
    [Fact]
    public async Task The_round_after_a_reload_waits_one_interval()
    {
        _grid.Held = [Row(1, "Offen")];
        _grid.Read = [Row(9, "Neu"), Row(1, "Offen")]; // moved every round: the fake grid keeps its rows
        Start();
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();
        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _grid.Reloads == 1, "the first round to reload");

        await Wait.UntilAsync(() => _time.Timers >= 2, "the wait after it");
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _time.Timers >= 3, "the interval left out");
        Assert.Single(_grid.Pages);

        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _grid.Pages.Count == 2, "the next round");
    }

    /// <summary>The grid read from row 0 while the round read (F5, filter, sort): the positions no longer match, nothing shows.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the watch ended while the round read (review 3.83.0, C10)
    public async Task A_round_read_before_a_new_query_is_dropped(bool ended)
    {
        _grid.Held = [Row(1, "Offen")];
        _grid.Read = [Row(2, "Offen")];
        _grid.DuringRead = () =>
        {
            if (ended)
            {
                _tab.StopWatch();
            }
            else
            {
                _grid.QueryVersion++;
            }
        };
        var watch = Start();

        await new WatchRunner(_tab, _grid, _time).RoundAsync(watch, TestContext.Current.CancellationToken);

        Assert.Equal(0, _grid.Reloads);
        Assert.Equal(0, watch.Rows.NewRows);
    }

    /// <summary>
    /// No round while the tab is not shown (another tab in front, window minimized: no visible rows) or while the grid still
    /// loads blocks (a round would compare with the rows of before, review WP-109, 6); after the time limit the watch ends by
    /// itself and the footer offers to go on with the same interval.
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
        _grid.IsShown = true;
        _grid.IsLoading = true;
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _time.Timers >= 3, "the wait while loading");
        Assert.Empty(_grid.Pages);

        _grid.IsLoading = false;
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _grid.Pages.Count == 1, "a round once shown and loaded");

        await Wait.UntilAsync(() => _time.Timers >= 4, "the wait after the round");
        _time.Advance(TabWatch.MaxDuration);
        await runner.Loop;
        Assert.Null(_tab.Watch);
        Assert.Equal(new TabWatchEnd(watch.Interval, null), _tab.WatchEnd);
    }

    /// <summary>
    /// A round that fails ends the watch with the reason: a refusal in its own words, a cancellation not of the runner (the
    /// session was given up under the round – the footer went on saying "watching", review WP-109, 1), anything else as a
    /// failure with details in the log (review WP-109, 9), and a structure that turns out to have no row key (review WP-109, 10).
    /// </summary>
    [Theory]
    [InlineData("refused", "Nicht verbunden.")]
    [InlineData("session given up", "Die Session wurde getrennt")]
    [InlineData("bug", "Lesen gescheitert (Details im Log)")]
    [InlineData("no row key", "Kein Schlüssel")]
    public async Task A_round_that_fails_ends_the_watch_with_the_reason(string failure, string reason)
    {
        _grid.Fail = failure switch
        {
            "refused" => new RefusedException("Nicht verbunden."),
            "session given up" => new OperationCanceledException(),
            "bug" => new NullReferenceException(),
            _ => null,
        };
        _grid.Refusal = failure == "no row key" ? "Kein Schlüssel" : null;
        Start();
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();

        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");
        _time.Advance(TabWatch.DefaultInterval);
        await runner.Loop;

        Assert.Null(_tab.Watch);
        Assert.Equal(reason, _tab.WatchEnd?.Error);
    }

    /// <summary>
    /// A round hanging over a silent VPN ends after its interval and <see cref="WatchRunner.RoundGrace"/>: the session is given
    /// up, which ends the read, and the footer says why – instead of "watching" forever (review WP-109, 2).
    /// </summary>
    [Fact]
    public async Task A_round_that_hangs_gives_up_the_session_and_ends_the_watch()
    {
        _grid.Hang = true;
        var watch = Start();
        using var runner = new WatchRunner(_tab, _grid, _time);
        runner.Follow();
        await Wait.UntilAsync(() => _time.Timers >= 1, "the first wait");
        _time.Advance(TabWatch.DefaultInterval);
        await Wait.UntilAsync(() => _time.DueTimes.Contains(WatchRunner.RoundLimit(watch)), "the limit of the round");

        _time.Advance(WatchRunner.RoundLimit(watch));
        await runner.Loop;

        Assert.Equal(1, _grid.SessionsGivenUp);
        Assert.Equal(GridText.Watch_NotResponding, _tab.WatchEnd?.Error);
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

        public List<bool> NewSnapshots { get; } = [];

        public List<(int First, IReadOnlyList<WatchedRow> Rows)> Redraws { get; } = [];

        public int Reloads { get; private set; }

        public int Changes { get; private set; }

        public bool IsShown { get; set; } = true;

        public bool IsLoading { get; set; }

        public string? Refusal { get; set; }

        public bool Hang { get; set; }

        public int SessionsGivenUp { get; private set; }

        public void GiveUpSession() => SessionsGivenUp++;

        public int QueryVersion { get; set; }

        public int? HeldEnd { get; set; }

        public Task<(int First, int Last)?> VisibleRowsAsync() => Task.FromResult(Visible);

        public RowData? RowAt(int index) => index < Held.Count ? Held[index] : null;

        public Task<RowPage> ReadAsync(PageSpec page, bool newSnapshot, CancellationToken cancellationToken)
        {
            lock (Pages)
            {
                Pages.Add(page);
                NewSnapshots.Add(newSnapshot);
            }

            if (Fail is { } fail)
            {
                throw fail;
            }

            DuringRead?.Invoke();
            return Hang ? new TaskCompletionSource<RowPage>().Task : Task.FromResult(new RowPage(Read, true, TimeSpan.Zero));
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
