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

        _app.Lifecycle.StopWatch(tab);
        Assert.IsNotType<ReadSessionData>(await TabData.GetAsync(tab, scope.Workspaces, scope.Active, ct));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
