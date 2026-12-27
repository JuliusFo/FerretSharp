using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Display;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// What the detail pane's view decides itself (review WP-114): which relationships its head offers, when it reads the rows
/// it follows, and that a structure that failed to load is tried again. The grid never mounts here – either the pane is not
/// shown or the structure of AUFTRAG fails to load.
/// </summary>
public sealed class DetailPaneViewTests : ComponentTest
{
    private static readonly ForeignKeyInfo AuftragKunde = new(
        "FK_AUFTRAG_KUNDE", new TableRef("APP_USER", "AUFTRAG"), ["KUNDE_ID"], new TableRef("APP_USER", "KUNDEN"), ["ID"], FkSource.Declared);

    private static readonly TableSummary AuftragTable = new("APP_USER", "AUFTRAG", TableKind.Table);

    private readonly TestFolder _folder = new();
    private int _auftragLoads;

    public DetailPaneViewTests()
    {
        App.Tables = [TestApp.Kunden, AuftragTable];
        // What the pane's grid injects, for the one test that mounts it.
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    /// <summary>Every load of AUFTRAG's structure fails (ORA-00942) while <paramref name="fail"/> says so.</summary>
    private void FailAuftrag(Func<bool> fail) => App.FailDetails = name =>
    {
        if (name != "AUFTRAG")
        {
            return null;
        }

        _auftragLoads++;
        return fail() ? new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942") : null;
    };

    private IRenderedComponent<DetailPaneView> RenderPane(ConnectionScope scope, DetailPane pane, bool shown, TimeProvider? time = null) =>
        Render<DetailPaneView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations)
            .Add(v => v.Pane, pane)
            .Add(v => v.Time, time ?? TimeProvider.System)
            .Add(v => v.Shown, shown));

    /// <summary>KUNDEN with the orders of customer 1 in its pane (no focused row yet: the jump's condition).</summary>
    private async Task<(ConnectionScope Scope, TableTab Host, DetailPane Pane)> OpenAsync()
    {
        App.ForeignKeys = [AuftragKunde];
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var host = App.Shell.OpenTable(TestApp.Kunden)!;
        host.Detail!.Show(AuftragTable, new FkLink(AuftragKunde, JumpDirection.Incoming), [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1")]);
        return (scope, host, host.Detail);
    }

    private void FocusKunde(TableTab host, decimal id) =>
        host.Focus.Move(new FocusedTableRow(App.KundenDetails, new FormRow(new RowData(new RowKey.PrimaryKey([id]), [id]), null)), this, moved: true);

    /// <summary>Code review WP-80, 7: a table of the pane's relation filter that could not be read is asked for again by a reload, not only by "Apply".</summary>
    [Fact]
    public async Task A_reload_reads_the_table_of_the_pane_s_relation_filter_again()
    {
        App.Tables = [TestApp.Kunden, AuftragTable, new("APP_USER", "POSITION", TableKind.Table)];
        App.OtherDetails["POSITION"] = App.KundenDetails with { Table = new("APP_USER", "POSITION", TableKind.Table) };
        var fail = true;
        App.FailDetails = name => fail && name == "POSITION" ? new DatabaseException("no answer", "ORA-00942") : null;
        var (scope, host, pane) = await OpenAsync();
        pane.Tab!.AppliedFilters = [FilterCondition.Over(new(RelationMatch.Has, [new(null, "POSITION", true, ["ID"], ["ID"])], []))];
        var view = RenderPane(scope, pane, shown: true);
        await Wait.UntilAsync(async () => await ReloadsAsync("create") == 1, "the pane's grid created");
        Assert.Null(pane.Tab.Related.DetailsOf(new("APP_USER", "POSITION")));

        fail = false;
        await view.InvokeAsync(() => App.Shell.RequestTabCommand(host, TabCommand.Refresh));

        await Wait.UntilAsync(async () => await ReloadsAsync("refresh") > 0, "the pane's rows");
        Assert.NotNull(pane.Tab.Related.DetailsOf(new("APP_USER", "POSITION")));
        Assert.Equal(1, pane.Tab.RelatedAsked); // the hint on a missing index is asked anew here, too (second review, N5)
    }

    /// <summary>The focus moved on in the host: the pane's grid reads the rows of the new one (deep review 3.83.0 read path, C9).</summary>
    [Fact]
    public async Task A_followed_row_is_read_by_the_pane_s_grid()
    {
        var (scope, host, pane) = await OpenAsync();
        var view = RenderPane(scope, pane, shown: true);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .grid-host")));
        await Wait.UntilAsync(async () => await ReloadsAsync("create") == 1, "the pane's grid created");
        pane.Tab!.Error = "ORA-00942"; // of the rows before
        var before = await ReloadsAsync("refresh");

        FocusKunde(host, 2);

        await Wait.UntilAsync(async () => await ReloadsAsync("refresh") == before + 1, "the rows of the followed one");
        Assert.Equal(["2"], Assert.Single(pane.Tab.ReadFilter.Conditions).Values);
        Assert.Null(pane.Tab.Error);
    }

    /// <summary>The relationships of the C# model come after the schema, without reloading it: the head offers them then.</summary>
    [Fact]
    public async Task The_head_offers_relationships_that_come_after_the_schema()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        // The model's relationship is set by hand below; the model load connecting started could take it away late (failed
        // once on Linux CI, 2026-12-10).
        await TestApp.SettleModelAsync(scope);
        var host = App.Shell.OpenTable(TestApp.Kunden)!;
        var view = RenderPane(scope, host.Detail!, shown: false);
        Assert.Empty(view.FindAll("select.detail-relation"));

        scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [AuftragKunde with { Source = FkSource.ClrModel }]);
        await App.Settings.UpdateAsync(s => s with { ClrNames = ClrNameDisplay.Off }, Ct); // the model's presentation changed: nothing renders the tab

        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll("select.detail-relation")));
        var option = Assert.Single(view.FindAll("select.detail-relation option"), o => o.TextContent.Contains("AUFTRAG", StringComparison.Ordinal));
        Assert.Contains("FK_AUFTRAG_KUNDE", option.TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// Choosing a relationship keeps a preview tab (its next jump would take the pane with it): the tab bar draws its title
    /// without italics then.
    /// </summary>
    [Fact]
    public async Task Choosing_a_relationship_in_a_preview_tab_draws_the_tab_bar_again()
    {
        App.ForeignKeys = [AuftragKunde];
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var host = App.Shell.OpenTable(TestApp.Kunden)!;
        host.StartPreview();
        var view = RenderPane(scope, host.Detail!, shown: false);
        var changed = 0;
        App.Shell.Changed += () => changed++;

        await view.Find("select.detail-relation").ChangeAsync(new ChangeEventArgs { Value = "0" });

        Assert.False(host.IsPreview);
        Assert.Equal(1, changed);
    }

    /// <summary>A reload after writing reaches a pane out of view: its rows are read once it is shown.</summary>
    [Fact]
    public async Task A_reload_out_of_view_marks_the_rows_to_read_when_shown()
    {
        var (scope, host, pane) = await OpenAsync();
        var view = RenderPane(scope, pane, shown: false);
        var tab = pane.Tab!;
        Assert.False(tab.RowsStale);

        App.Shell.RequestTabCommand(host, TabCommand.Reload);

        await view.WaitForAssertionAsync(() => Assert.True(tab.RowsStale));
    }

    /// <summary>
    /// The host and a tab of the pane's table are reloaded at once (after writing in the workspace): the pane's grid reads
    /// its rows once, not once for each of them.
    /// </summary>
    [Fact]
    public async Task One_reload_of_several_tabs_reads_the_pane_once()
    {
        var (scope, host, pane) = await OpenAsync();
        App.Shell.OpenTable(AuftragTable);
        var view = Render<DetailPaneView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations)
            .Add(v => v.Pane, pane)
            .Add(v => v.Shown, true));
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .grid-host")));
        var before = await ReloadsAsync();

        await view.InvokeAsync(() => App.Shell.ReloadTableTabs(host.WorkspaceId));

        await Wait.UntilAsync(async () => await ReloadsAsync() == before + 1, "the pane reads its rows");

        // A marker instead of a fixed wait (review WP-87): F5 of the host queues behind a second read of the same reload, if
        // there were one – once it arrived, nothing of the first reload is still to come.
        await view.InvokeAsync(() => App.Shell.RequestTabCommand(host, TabCommand.Refresh));
        await Wait.UntilAsync(async () => await ReloadsAsync("refresh") == 1, "F5 of the host arrives");
        Assert.Equal(before + 1, await ReloadsAsync());
    }

    // On the renderer's thread, which adds to the list: counted beside it "Collection was modified" (seen once, R15).
    private Task<int> ReloadsAsync(string identifier = "reload") => Renderer.Dispatcher.InvokeAsync(() => JSInterop.Invocations.Count(i => i.Identifier == identifier));

    /// <summary>
    /// "Filter" in the head (`feat/detail-pane-filters`) unfolds a filter bar of the pane's own rows, without the tab's tools
    /// (presets, SQL, plan, SQL condition); "Apply" takes valid rows only – an invalid one keeps what is applied – and the head
    /// counts them.
    /// </summary>
    [Fact]
    public async Task Filter_unfolds_the_pane_s_own_bar_and_applies_valid_rows_only()
    {
        var (scope, _, pane) = await OpenAsync();
        var view = Render<DetailPaneView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations)
            .Add(v => v.Pane, pane)
            .Add(v => v.Shown, true));
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .grid-host")));
        Assert.Empty(view.FindAll(".filterbar"));
        Assert.Equal("Filter", view.Find(".detail-filter-toggle").TextContent.Trim());

        await view.Find(".detail-filter-toggle").ClickAsync(new MouseEventArgs());
        Assert.True(pane.FiltersShown);
        var bar = view.Find(".detail-pane > .filterbar");
        Assert.DoesNotContain(bar.QuerySelectorAll("button"), b => b.TextContent.Contains("SQL", StringComparison.Ordinal));
        Assert.Contains("alle verknüpften Zeilen", bar.TextContent, StringComparison.Ordinal);

        var tab = pane.Tab!;
        tab.SetFilterRows([FilterCondition.Of("FEHLT", FilterOperator.Equals, "1")]);
        view.Render();
        await view.Find(".detail-pane > .filterbar .btn.primary").ClickAsync(new MouseEventArgs());
        Assert.Empty(tab.AppliedFilters);
        Assert.Single(view.FindAll(".filter-row.invalid"));

        tab.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "10")]);
        view.Render();
        await view.Find(".detail-pane > .filterbar .btn.primary").ClickAsync(new MouseEventArgs());
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "1")], tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
        await view.WaitForAssertionAsync(() => Assert.Equal("Filter (1)", view.Find(".detail-filter-toggle").TextContent.Trim()));
    }

    [Fact]
    public async Task The_apply_shortcut_in_the_pane_s_bar_applies_the_pane_s_rows()
    {
        var (scope, _, pane) = await OpenAsync();
        var view = Render<DetailPaneView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations)
            .Add(v => v.Pane, pane)
            .Add(v => v.Shown, true));
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .grid-host")));
        await view.Find(".detail-filter-toggle").ClickAsync(new MouseEventArgs());
        var tab = pane.Tab!;
        tab.SetFilterRows([FilterCondition.Of("ID", FilterOperator.Gt, "10")]);
        view.Render();
        // shortcuts.js lets the key through here: the bar, not the host tab, applies it – and shows it on its button.
        Assert.Single(view.Find(".detail-pane > .filterbar .btn.primary").QuerySelectorAll("kbd"));

        // In a value field the key rises to the bar, which applies once – the field's own Enter leaves it alone.
        int Refreshes() => JSInterop.Invocations.Count(i => i.Identifier == "refresh");
        var before = Refreshes();
        await view.Find(".detail-pane > .filterbar input.value").KeyDownAsync(new KeyboardEventArgs { Key = "Enter", CtrlKey = true });
        Assert.Equal([("ID", "10"), ("KUNDE_ID", "1")], tab.ReadFilter.Conditions.Select(f => (f.Column, f.Values[0])));
        await view.WaitForAssertionAsync(() => Assert.Equal(before + 1, Refreshes()));
        await Task.Delay(100, Ct);
        Assert.Equal(before + 1, Refreshes());
    }

    /// <summary>
    /// The tab's own bar has no key handler of its own (second code review pass): there the shortcut never arrives
    /// (shortcuts.js takes it first), and a handler would send every key in the bar to .NET once more.
    /// </summary>
    [Fact]
    public async Task The_tab_s_filter_bar_has_no_key_handler_of_its_own()
    {
        var (scope, host, _) = await OpenAsync();
        ComponentFactories.AddStub<PresetMenu>(); // the tab's tools need services of their own
        ComponentFactories.AddStub<LinqMenu>();
        var bar = Render<FilterBar>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(scope.Presentations)
            .Add(b => b.Tab, host)
            .Add(b => b.Details, App.KundenDetails));

        await Assert.ThrowsAsync<MissingEventHandlerException>(() =>
            bar.Find(".filterbar").KeyDownAsync(new KeyboardEventArgs { Key = "Enter", CtrlKey = true }));
    }

    [Fact]
    public async Task A_failed_structure_is_tried_again_when_shown_again_or_reloaded_not_on_every_render()
    {
        var failing = true;
        FailAuftrag(() => failing);
        var (scope, _, pane) = await OpenAsync();
        var view = RenderPane(scope, pane, shown: true);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .tab-error")));
        Assert.Equal(1, _auftragLoads);
        Assert.True(view.Find(".detail-filter-toggle").HasAttribute("disabled")); // the bar needs the structure

        view.Render(); // the tab drew again: the error stays, no new round trip
        Assert.Equal(1, _auftragLoads);

        view.Render(p => p.Add(v => v.Shown, false));
        view.Render(p => p.Add(v => v.Shown, true));
        // The second load has failed too, not only started: a reload while it runs does nothing (red in the CI of WP-119).
        await view.WaitForAssertionAsync(() =>
        {
            Assert.Equal(2, _auftragLoads);
            Assert.Single(view.FindAll(".detail-body .tab-error"));
        });

        await view.Find("button[title='Zeilen des Detailbereichs neu laden']").ClickAsync(new MouseEventArgs());
        await view.WaitForAssertionAsync(() => Assert.Equal(3, _auftragLoads));
        Assert.True(failing);
    }

    /// <summary>
    /// A row followed while the pane is seen waits for the delay – another render of the tab (a block loaded above, a right
    /// click) does not read it at once; one followed out of view is read as soon as the pane is shown.
    /// </summary>
    [Fact]
    public async Task A_followed_row_waits_for_the_delay_but_is_read_at_once_when_the_pane_comes_into_view()
    {
        FailAuftrag(() => true); // no grid: reading only marks the rows as read
        var (scope, host, pane) = await OpenAsync();
        var time = new CountingTimeProvider(); // with the real clock the 300 ms were over before the check on a busy machine
        var view = RenderPane(scope, pane, shown: true, time);
        await view.WaitForAssertionAsync(() => Assert.Single(view.FindAll(".detail-body .tab-error")));
        var tab = pane.Tab!;

        FocusKunde(host, 2);
        view.Render();
        await Wait.UntilAsync(() => time.Timers > 0, "the delay runs");
        Assert.True(tab.RowsStale); // not read on the render: the delay decides
        time.Advance(FollowDelay.Delay);
        await view.WaitForAssertionAsync(() => Assert.False(tab.RowsStale));

        view.Render(p => p.Add(v => v.Shown, false));
        FocusKunde(host, 3);
        view.Render();
        Assert.True(tab.RowsStale); // out of view: nothing read

        view.Render(p => p.Add(v => v.Shown, true));
        await view.WaitForAssertionAsync(() => Assert.False(tab.RowsStale));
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
