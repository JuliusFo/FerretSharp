using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Which table tabs can be watched (WP-109) and where a watched tab reads.</summary>
public sealed class WatchedTabTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static readonly TableDetails WithoutKey = new(
        new TableSummary("APP_USER", "V_KUNDEN", TableKind.View),
        [new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 1)],
        [], [], false);

    /// <summary>A time travel tab and a detail pane show a fixed point or follow another tab; rows are compared by their key.</summary>
    [Theory]
    [InlineData("time travel", "Ein Zeitreise-Tab oder Detailbereich lässt sich nicht beobachten.")]
    [InlineData("detail", "Ein Zeitreise-Tab oder Detailbereich lässt sich nicht beobachten.")]
    [InlineData("no key", "Beobachten braucht einen Zeilenschlüssel, über den sich die Zeilen vergleichen lassen.")]
    [InlineData("table", null)]
    public void Only_a_table_tab_of_now_with_a_row_key_can_be_watched(string kind, string? refusal)
    {
        var tab = kind switch
        {
            "time travel" => new TableTab(Guid.NewGuid(), TestApp.Kunden) { TimeTravel = new FerretSharp.Core.Workspaces.TimeTravelState(4711, DateTimeOffset.UtcNow, "FREE") },
            "detail" => new TableTab(Guid.NewGuid(), TestApp.Kunden) { IsDetail = true },
            _ => new TableTab(Guid.NewGuid(), TestApp.Kunden),
        };

        Assert.Equal(refusal, tab.WatchUnavailable(kind == "no key" ? WithoutKey : _app.KundenDetails));
    }

    /// <summary>
    /// A watched tab reads on the connection's watch session, the committed state – not on its workspace's session, whose
    /// uncommitted work it would show – and on the workspace's again once the watch stops.
    /// </summary>
    [Fact]
    public async Task A_watched_tab_reads_on_the_watch_session_until_it_stops()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        var ct = TestContext.Current.CancellationToken;

        Assert.True(_app.Lifecycle.StartWatch(tab));
        Assert.IsType<ReadSessionData>(await TabData.GetAsync(tab, scope.Workspaces, scope.Active, ct));
        Assert.Equal(scope.Active.WatchReads.Reset, TabData.ResetOf(tab, scope.Active)); // a hanging read gives up this one (review WP-101, 4)

        _app.Lifecycle.StopWatch(tab);
        Assert.IsNotType<ReadSessionData>(await TabData.GetAsync(tab, scope.Workspaces, scope.Active, ct));
        Assert.Null(TabData.ResetOf(tab, scope.Active));
    }

    /// <summary>
    /// Rows set back from a data diff or proposed by an agent go to the table's tab as pending changes – never to a watched one,
    /// which is read only: the next commit would write them unseen (review WP-109, 3).
    /// </summary>
    [Fact]
    public async Task Rows_set_back_go_to_a_tab_of_their_own_not_to_the_watched_one()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var watched = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.True(_app.Lifecycle.StartWatch(watched));

        var target = _app.Shell.OpenTableIn(watched.WorkspaceId, TestApp.Kunden);

        Assert.NotNull(target);
        Assert.NotSame(watched, target);
        Assert.Same(target, _app.Shell.OpenTableIn(scope.Workspaces.Active!.Id, TestApp.Kunden)); // the next one finds it
    }

    /// <summary>
    /// Watching drops the tab's empty change tracker at once, not when the grid follows: a cell value arriving meanwhile is
    /// refused (no tracker), not kept pending in the watched tab (review WP-109, 4).
    /// </summary>
    [Fact]
    public async Task Watching_drops_the_empty_change_tracker_at_once()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.NotNull(tab.TrackerFor(_app.KundenDetails, _app.Lifecycle.Editing.GateOf(tab.WorkspaceId)));

        _app.Lifecycle.StartWatch(tab);

        Assert.Null(tab.Changes);
    }

    /// <summary>
    /// A watched preview tab (from an FK jump) stays: the next jump would replace it and the watch would be gone without a word
    /// (review WP-109, 8).
    /// </summary>
    [Fact]
    public async Task Watching_keeps_a_preview_tab()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        tab.StartPreview();

        _app.Lifecycle.StartWatch(tab);

        Assert.False(tab.IsPreview);
    }

    /// <summary>
    /// Review 2026-12-21 (M1): connected again after a loss, a watched tab came back unwatched without a word, and the old tab
    /// kept its hold on the watch session. The restored tab says that the watch ended, with the interval to go on with.
    /// </summary>
    [Fact]
    public async Task Connected_again_after_a_loss_a_watched_tab_says_that_its_watch_ended()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.OpenSql(); // the watched tab is not the first one of the saved list
        var tab = _app.Shell.OpenTable(TestApp.Kunden)!;
        Assert.True(_app.Lifecycle.StartWatch(tab, TabWatch.Intervals[2]));
        Assert.True(scope.Active.ReportLost(TestApp.LostError()));

        await _app.Lifecycle.ReconnectInPlaceAsync(scope);
        _app.Pump();

        Assert.Null(tab.Watch); // its hold ended
        var restored = Assert.Single(_app.WorkspaceOf(scope).TableTabs);
        Assert.NotSame(tab, restored);
        Assert.Null(restored.Watch);
        Assert.Equal(new TabWatchEnd(TabWatch.Intervals[2], FerretSharp.UI.Resources.GridText.Watch_ConnectionGone), restored.WatchEnd);
        Assert.Empty(_app.Shell.Work.EndedWatches);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
