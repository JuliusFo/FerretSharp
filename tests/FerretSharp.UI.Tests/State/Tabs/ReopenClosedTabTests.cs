using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// "Reopen closed tab" (WP-90, decisions of the user 2026-12-03): the tabs a workspace closed come back, last first, with their
/// saved state and on their place; only while the app runs, up to <see cref="WorkspaceTabs.ClosedLimit"/>.
/// </summary>
public sealed class ReopenClosedTabTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    [Fact]
    public async Task A_closed_tab_comes_back_with_its_state_on_its_place()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        kunden.AppliedFilters = [FilterCondition.Of("ID", FilterOperator.Equals, "4711")];
        kunden.Sorts = [new SortSpec("ID", true)];
        kunden.Mode = TabMode.Structure;
        var sql = _app.Shell.OpenSql("SELECT 1 FROM DUAL")!;
        _app.Shell.SetPinned(sql, true); // [sql, kunden]

        _app.Shell.CloseTab(kunden);
        _app.Shell.CloseTab(sql);
        Assert.Empty(_app.WorkspaceOf(scope).Tabs);

        Assert.Null(_app.Shell.ActiveWorkspace!.Closed[^1].Tab); // its state is enough: the tab holds all rows of its results (R35, LM2)
        var reopenedSql = Assert.IsType<SqlTab>(_app.Shell.ReopenClosedTab());
        Assert.Equal(("SELECT 1 FROM DUAL", true), (reopenedSql.Text, reopenedSql.Pinned));
        var reopened = Assert.IsType<TableTab>(_app.Shell.ReopenClosedTab());
        Assert.Equal([reopenedSql, reopened], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
        Assert.Equal((kunden.AppliedFilters, kunden.Sorts, TabMode.Structure), (reopened.AppliedFilters, reopened.Sorts, reopened.Mode));
        Assert.Same(reopened, _app.Shell.ActiveTab);
        Assert.False(_app.Shell.CanReopenClosedTab);
        Assert.Null(_app.Shell.ReopenClosedTab());
    }

    /// <summary>Several tabs closed at once come back right to left, each on its place; a vanished table's tab is no closed tab.</summary>
    [Fact]
    public async Task Tabs_closed_together_come_back_one_by_one_and_vanished_ones_do_not()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var a = _app.Shell.OpenSql("A")!;
        var b = _app.Shell.OpenSql("B")!;
        var c = _app.Shell.OpenSql("C")!;

        _app.Shell.CloseTabs(a, [b, c]);
        Assert.Equal("C", Assert.IsType<SqlTab>(_app.Shell.ReopenClosedTab()).Text);
        Assert.Equal("B", Assert.IsType<SqlTab>(_app.Shell.ReopenClosedTab()).Text);
        Assert.Equal(["A", "B", "C"], _app.WorkspaceOf(scope).Tabs.OfType<SqlTab>().Select(t => t.Text));

        _app.Shell.OpenTable(TestApp.Kunden);
        _app.Shell.RemoveVanishedTabs(scope.Id, new SchemaCache(Substitute.For<ISchemaReader>(), TestApp.Kunden.Owner)); // KUNDEN is gone
        Assert.Equal(3, _app.WorkspaceOf(scope).Tabs.Count);
        Assert.False(_app.Shell.CanReopenClosedTab);
    }

    /// <summary>
    /// Review of WP-90: a tab and the tab it jumped from, closed together, lead back to each other once reopened – in either
    /// order – not to the old tabs out of the bar.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reopened_tabs_lead_back_to_each_other(bool originFirst)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var jump = _app.Shell.Jump(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")], keepOpen: true)!;

        if (originFirst)
        {
            _app.Shell.CloseTab(jump); // closed first, comes back last
        }

        _app.Shell.CloseAllTabs(_app.Shell.ActiveWorkspace);
        var first = Assert.IsType<TableTab>(_app.Shell.ReopenClosedTab());
        var second = Assert.IsType<TableTab>(_app.Shell.ReopenClosedTab());
        var (origin, reopened) = originFirst ? (first, second) : (second, first);

        Assert.Empty(origin.AppliedFilters);
        Assert.NotSame(kunden, origin);
        Assert.Same(origin, reopened.Origin);
        Assert.Same(origin, reopened.BackTarget(_app.WorkspaceOf(scope).Tabs));
    }

    /// <summary>Review of WP-90, second pass: a replaced preview out of the bar leads back to the reopened tab it came from.</summary>
    [Fact]
    public async Task A_replaced_tab_out_of_the_bar_leads_back_to_its_reopened_origin()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var preview = _app.Shell.Jump(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "1")])!;
        var next = _app.Shell.Jump(TestApp.Kunden, [FilterCondition.Of("ID", FilterOperator.Equals, "2")])!; // replaces the preview
        _app.Shell.CloseTab(kunden);
        var reopened = Assert.IsType<TableTab>(_app.Shell.ReopenClosedTab());

        _app.Shell.ActivateTab(next);
        _app.Shell.GoBack();
        Assert.Same(preview, _app.Shell.ActiveTab);
        _app.Shell.GoBack();

        Assert.Same(reopened, _app.Shell.ActiveTab);
        Assert.Equal([reopened, preview], _app.WorkspaceOf(scope).Tabs.ToList<WorkspaceTab>());
    }

    [Fact]
    public async Task A_workspace_remembers_only_its_last_closed_tabs()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        for (var i = 0; i <= WorkspaceTabs.ClosedLimit; i++)
        {
            _app.Shell.CloseTab(_app.Shell.OpenSql(i.ToString(System.Globalization.CultureInfo.InvariantCulture))!);
        }

        var texts = new List<string>();
        while (_app.Shell.ReopenClosedTab() is SqlTab tab)
        {
            texts.Add(tab.Text);
        }

        Assert.Equal(WorkspaceTabs.ClosedLimit, texts.Count);
        Assert.Equal("1", texts[^1]); // the first one closed is forgotten
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
