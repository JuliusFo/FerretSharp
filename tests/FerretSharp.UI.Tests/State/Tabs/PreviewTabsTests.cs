using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Preview tabs of FK jumps (WP-90, decisions of the user 2026-12-03): a jump out of an untouched preview tab takes its place,
/// "Back", "Forward" and the trail put the replaced tabs back; touching a tab, Ctrl+click and the setting keep tabs.
/// </summary>
public sealed class PreviewTabsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static readonly TableSummary Auftraege = new("APP_USER", "AUFTRAEGE", TableKind.Table);

    private static readonly TableSummary Positionen = new("APP_USER", "AUFTRAG_POSITIONEN", TableKind.Table);

    private static IReadOnlyList<FilterCondition> Id(int id) => [FilterCondition.Of("ID", FilterOperator.Equals, id.ToString(System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The browsed schema after a refresh that found these tables.</summary>
    private static async Task<SchemaCache> SchemaWithAsync(params TableSummary[] tables)
    {
        var schema = new SchemaCache(FakeDatabase.Reader(tables), TestApp.Kunden.Owner);
        await schema.LoadAsync(null, TestContext.Current.CancellationToken);
        return schema;
    }

    private List<WorkspaceTab> Tabs(ConnectionScope scope) => [.. _app.WorkspaceOf(scope).Tabs];

    [Fact]
    public async Task A_jump_out_of_an_untouched_preview_takes_its_place_and_back_and_forward_swap_it()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var preview = _app.Shell.Jump(Auftraege, Id(113))!;
        Assert.True(preview.IsPreview);
        Assert.Equal([kunden, preview], Tabs(scope));

        var next = _app.Shell.Jump(Positionen, Id(12))!;
        Assert.Equal([kunden, next], Tabs(scope));
        Assert.Same(preview, next.Origin);
        Assert.False(_app.Shell.CanReopenClosedTab); // replaced, not closed: "Back" brings it

        _app.Shell.GoBack();
        Assert.Equal([kunden, preview], Tabs(scope));
        Assert.Same(preview, _app.Shell.ActiveTab);

        _app.Shell.GoForward();
        Assert.Equal([kunden, next], Tabs(scope));
        Assert.Same(next, _app.Shell.ActiveTab);

        _app.Shell.GoBack();
        _app.Shell.GoBack(); // from the preview to the open tab it came from
        Assert.Equal([kunden, preview], Tabs(scope));
        Assert.Same(kunden, _app.Shell.ActiveTab);
    }

    /// <summary>What "touched" means (decision of the user): each keeps the tab, the next jump opens beside it.</summary>
    [Theory]
    [InlineData("filter")]
    [InlineData("condition")]
    [InlineData("sort")]
    [InlineData("view")]
    [InlineData("invisible columns")] // WP-119
    [InlineData("edit")]
    [InlineData("pin")]
    [InlineData("double click")]
    [InlineData("typed value")] // in the form, not confirmed: the jump out of the form took its place (review 3.76.0 structure, B14)
    public async Task A_touched_preview_stays_and_the_next_jump_opens_beside_it(string touch)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var preview = _app.Shell.Jump(Auftraege, Id(113))!;

        switch (touch)
        {
            case "filter":
                preview.AppliedFilters = Id(114);
                break;
            case "condition":
                preview.StartCondition(""); // switched to the SQL condition (WP-79)
                preview.EditCondition("ID > 3");
                preview.ApplyCondition();
                break;
            case "sort":
                preview.Sorts = [new SortSpec("ID", true)];
                break;
            case "invisible columns":
                preview.ShowInvisible = true;
                break;
            case "view":
                preview.Mode = TabMode.Structure;
                break;
            case "edit":
                preview.TrackerFor(_app.KundenDetails, _app.Editing.GateOf(preview.WorkspaceId))!.AddRow();
                break;
            case "pin":
                _app.Shell.SetPinned(preview, true);
                break;
            case "double click":
                _app.Shell.KeepTab(preview);
                break;
            case "typed value":
                _app.Shell.TypedValuesOf += tab => tab == preview;
                break;
        }

        _app.Shell.MarkDirty(); // what the grid says after sorting, the tab view after applying
        Assert.Equal(touch == "typed value", preview.IsPreview);

        var next = _app.Shell.Jump(Positionen, Id(12))!;
        Assert.Equal([preview, next], Tabs(scope));
        Assert.True(next.IsPreview);
    }

    [Fact]
    public async Task Ctrl_click_and_the_setting_off_open_tabs_that_stay()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var preview = _app.Shell.Jump(Auftraege, Id(113))!;

        var kept = _app.Shell.Jump(Positionen, Id(12), keepOpen: true)!;
        Assert.False(kept.IsPreview);
        Assert.Equal([preview, kept], Tabs(scope));

        await _app.Settings.UpdateAsync(s => s with { PreviewTabs = false }, TestContext.Current.CancellationToken);
        _app.Shell.ActivateTab(preview);
        var off = _app.Shell.Jump(Positionen, Id(13))!;
        Assert.False(off.IsPreview);
        Assert.Equal([preview, off, kept], Tabs(scope)); // after the active tab, the preview not replaced

        var timeNow = _app.Shell.OpenFiltered(Auftraege, Id(1), now: true)!; // "Open now" of a time travel tab: no jump
        Assert.False(timeNow.IsPreview);
    }

    /// <summary>"Back" never throws a tab out of the bar that the user touched: the replaced one opens before it.</summary>
    [Fact]
    public async Task Back_from_a_touched_tab_opens_the_replaced_one_beside_it()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var preview = _app.Shell.Jump(Auftraege, Id(113))!;
        var next = _app.Shell.Jump(Positionen, Id(12))!;
        next.Sorts = [new SortSpec("ID", false)];
        _app.Shell.MarkDirty();

        _app.Shell.GoBack();

        Assert.Equal([kunden, preview, next], Tabs(scope));
        Assert.Same(preview, _app.Shell.ActiveTab);
        Assert.Same(next, _app.Shell.ForwardTarget()); // open now: "Forward" activates it
    }

    /// <summary>
    /// Review of WP-90 (reproduced in the E2E): "Back" out of a preview with a value typed but not confirmed – in the form, or
    /// in a grid cell being edited (from the shortcut) – does not replace it; the replaced tab opens beside it, the value stays.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Back_from_a_preview_with_a_typed_value_opens_the_replaced_tab_beside_it(bool cellEditing)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var preview = _app.Shell.Jump(Auftraege, Id(113))!;
        var next = _app.Shell.Jump(Positionen, Id(12))!;
        if (!cellEditing)
        {
            _app.Shell.TypedValuesOf += tab => tab == next;
        }

        _app.Shell.GoBack(cellEditing);

        Assert.Equal([kunden, preview, next], Tabs(scope));
        Assert.Same(preview, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// The trail lists the whole chain; a link two steps back goes back on the tab's place, and "Forward" then walks the chain
    /// again step by step. A link replaced on another tab's place goes back there; a link whose tab was closed is shown but leads nowhere.
    /// </summary>
    [Fact]
    public async Task The_trail_brings_back_a_replaced_link_and_shows_a_closed_one_as_unreachable()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var auftrag = _app.Shell.Jump(Auftraege, Id(113))!;
        var position = _app.Shell.Jump(Positionen, Id(12))!;
        var back = _app.Shell.Jump(Auftraege, Id(114))!;
        Assert.Equal([kunden, back], Tabs(scope));
        Assert.Equal([kunden, auftrag, position, back], back.Trail());
        Assert.All(back.Trail(), link => Assert.True(back.IsReachable(link, Tabs(scope))));

        _app.Shell.GoToTrailLink(back, auftrag);
        Assert.Equal([kunden, auftrag], Tabs(scope));
        _app.Shell.GoForward();
        Assert.Same(position, _app.Shell.ActiveTab);
        _app.Shell.GoForward();
        Assert.Equal([kunden, back], Tabs(scope));

        // E2E: from the tab the jumps started at, a link replaced on another tab's place goes back there
        _app.Shell.GoBack();
        _app.Shell.GoBack();
        _app.Shell.GoBack();
        Assert.Equal([kunden, auftrag], Tabs(scope));
        Assert.Same(auftrag, kunden.PlaceOf(position, Tabs(scope)));
        _app.Shell.GoToTrailLink(kunden, position);
        Assert.Equal([kunden, position], Tabs(scope));
        Assert.Same(position, _app.Shell.ActiveTab);

        _app.Shell.CloseTab(kunden);
        Assert.False(position.IsReachable(kunden, Tabs(scope)));
        Assert.True(position.IsReachable(auftrag, Tabs(scope)));
        Assert.True(position.IsReachable(back, Tabs(scope)));
    }

    /// <summary>
    /// Review of WP-90: a refresh of the schema looked at the tabs of the bar only – "Back" brought back a replaced tab whose table had
    /// been dropped, and the error came with its first load. The links beyond it stay reachable, and so does the tab once its
    /// table is there again.
    /// </summary>
    [Fact]
    public async Task A_replaced_link_whose_table_is_gone_leads_nowhere()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var first = _app.Shell.Jump(Positionen, Id(12))!;
        var auftrag = _app.Shell.Jump(Auftraege, Id(113))!;
        var last = _app.Shell.Jump(Positionen, Id(13))!;
        bool[] Reachable() => [.. new[] { first, auftrag, last }.Select(link => last.IsReachable(link, Tabs(scope)))];
        Assert.Equal([true, true, true], Reachable());

        _app.Shell.RemoveVanishedTabs(scope.Id, await SchemaWithAsync(TestApp.Kunden, Positionen));
        Assert.Equal([kunden, last], Tabs(scope));
        Assert.Equal([true, false, true], Reachable());

        _app.Shell.RemoveVanishedTabs(scope.Id, await SchemaWithAsync(TestApp.Kunden, Positionen, Auftraege));
        Assert.Equal([true, true, true], Reachable());

        _app.Shell.RemoveVanishedTabs(scope.Id, await SchemaWithAsync(TestApp.Kunden, Positionen));
        _app.Shell.GoBack();
        Assert.Same(kunden, _app.Shell.ActiveTab);
    }

    /// <summary>
    /// Review of WP-90: after a click on the first link of the trail, "Forward" walks the chain again – the replaced tabs come
    /// back on the place of the open preview, the same place the trail knows.
    /// </summary>
    [Fact]
    public async Task Forward_after_a_click_on_the_first_link_brings_the_replaced_tabs_back_on_their_place()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var auftrag = _app.Shell.Jump(Auftraege, Id(113))!;
        var position = _app.Shell.Jump(Positionen, Id(12))!;
        var back = _app.Shell.Jump(Auftraege, Id(114))!;

        _app.Shell.GoToTrailLink(back, kunden);
        Assert.Same(kunden, _app.Shell.ActiveTab);
        Assert.Same(auftrag, _app.Shell.ForwardTarget());

        _app.Shell.GoForward();
        Assert.Equal([kunden, auftrag], Tabs(scope));
        _app.Shell.GoForward();
        Assert.Same(position, _app.Shell.ActiveTab);
        _app.Shell.GoForward();
        Assert.Equal([kunden, back], Tabs(scope));
        Assert.Same(back, _app.Shell.ActiveTab);
    }

    /// <summary>Review of WP-90, second pass: "Back" over a closed tab of the chain, then "Forward" returns (as before WP-90).</summary>
    [Fact]
    public async Task Forward_after_back_over_a_closed_tab_returns()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var kunden = _app.Shell.OpenTable(TestApp.Kunden)!;
        var auftrag = _app.Shell.Jump(Auftraege, Id(113), keepOpen: true)!;
        var position = _app.Shell.Jump(Positionen, Id(12), keepOpen: true)!;
        _app.Shell.CloseTab(auftrag);

        _app.Shell.GoBack();
        Assert.Same(kunden, _app.Shell.ActiveTab);
        Assert.Same(position, _app.Shell.ForwardTarget());

        _app.Shell.GoForward();
        Assert.Same(position, _app.Shell.ActiveTab);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
