using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>What the data diff tab shows of a comparison and hands on to be set back (deep review 3.83.0 copy-export-restore, C9).</summary>
public sealed class DataDiffViewTests : ComponentTest
{
    private static ColumnInfo Col(string name, string type) => new(name, type, 50, false, null, null, true, false, null, 1);

    private static readonly TableDetails Kunden = new(TestApp.Kunden, [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2"), Col("ALT", "LONG")], ["ID"], [], false);

    private static RowData Row(decimal id, string name) => new(new RowKey.PrimaryKey([id]), [id, name, null]);

    private ConnectionScope _scope = null!;

    /// <summary>The diff tab after a comparison of KUNDEN that found <paramref name="sides"/>.</summary>
    private async Task<IRenderedComponent<DataDiffView>> RenderAsync(bool prod, bool more, params DiffSideRow[] sides)
    {
        App.KundenDetails = Kunden;
        _scope = await App.OpenAsync(prod ? TestApp.Profile("Prod", ConnectionKind.Prod) : TestApp.Profile("Test"));
        App.Shell.OpenTable(TestApp.Kunden);
        var id = _scope.Workspaces.Active!.Id;
        App.ReadDiff = (_, _, _, _) => prod
            ? Task.FromException<DiffRead>(new DatabaseException("lost", "ORA-00600"))
            : Task.FromResult(new DiffRead(sides, more, new HashSet<int> { 2 }, RowKeyKind.PrimaryKey, false));
        await App.Lifecycle.StartDataDiffAsync(id);
        await App.Lifecycle.CompareDataDiffAsync(id);
        return Render<DataDiffView>(p => p
            .AddCascadingValue(_scope.Active).AddCascadingValue(_scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(v => v.Tab, App.WorkspaceOf(_scope).Tabs.OfType<DataDiffTab>().Single()));
    }

    private static DiffSideRow[] Changed(params decimal[] ids) => [.. ids.SelectMany(id => new[] { new DiffSideRow(false, Row(id, "alt")), new DiffSideRow(true, Row(id, "neu")) })];

    private static AngleSharp.Dom.IElement RestoreButton(IRenderedComponent<DataDiffView> view) =>
        view.FindAll("button").Single(b => b.TextContent.Contains("zurücksetzen", StringComparison.Ordinal));

    [Fact]
    public async Task Only_ticked_rows_are_set_back_and_ticks_stay_until_that_was_done()
    {
        var view = await RenderAsync(false, false, Changed(1, 2));
        Assert.True(RestoreButton(view).HasAttribute("disabled")); // nothing ticked
        await view.InvokeAsync(() => view.FindAll("tbody input[type=checkbox]")[1].ChangeAsync(true));
        App.ByKeys = (_, _, _) => throw new OperationCanceledException(); // cancelled while it reads

        await view.InvokeAsync(() => RestoreButton(view).ClickAsync());
        Assert.True(view.FindAll("tbody input[type=checkbox]")[1].HasAttribute("checked"));

        App.ByKeys = (scn, _, keys) => [.. keys.Select(k => Row((decimal)k[0], scn is null ? "neu" : "alt"))];
        await view.InvokeAsync(() => RestoreButton(view).ClickAsync());

        var change = Assert.Single(App.WorkspaceOf(_scope).TableTabs.Single().Changes!.PendingOperations());
        Assert.Equal((new RowKey.PrimaryKey([2m]), "alt"), (change.Key, change.Values[1]));
        await view.InvokeAsync(() => App.Shell.OpenDataDiff(App.WorkspaceOf(_scope))); // the table's tab is shown now; back to this one
        await view.WaitForAssertionAsync(() => Assert.DoesNotContain(view.FindAll("tbody input[type=checkbox]"), c => c.HasAttribute("checked")));
    }

    [Fact]
    public async Task A_changed_cell_names_its_value_at_the_start_and_what_was_not_compared_or_cut_off_is_said()
    {
        var view = await RenderAsync(false, true, [.. Changed(1), new DiffSideRow(false, Row(2, "halb"))]);

        Assert.Equal(TextFormat.Format(ShellText.DataDiff_Before, "alt"), view.Find("td.cell-changed").GetAttribute("title"));
        Assert.DoesNotContain(view.FindAll("th"), th => th.TextContent.Contains("ALT", StringComparison.Ordinal));
        Assert.Contains(TextFormat.Format(ShellText.DataDiff_Omitted, "ALT"), view.Markup, StringComparison.Ordinal);
        Assert.Contains(TextFormat.Format(ShellText.DataDiff_Truncated, DataDiff.MaxRows), view.Find(".diff-notice.warn").TextContent, StringComparison.Ordinal);
        Assert.Contains("…", view.Find(".diff-counts").TextContent, StringComparison.Ordinal);
    }

    /// <summary>WP-124: from here a deleted row has its history; a row known only by its ROWID has none.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_with_a_primary_key_offers_its_history(bool withKey)
    {
        RowKey.PrimaryKey? read = null;
        App.ReadRowVersions = (key, _, _) =>
        {
            read = key;
            return Task.FromResult(new RowVersionsRead([], false));
        };
        var row = withKey ? Row(2, "weg") : new RowData(new RowKey.RowId("AAA"), [2m, "weg", null]);
        var view = await RenderAsync(false, false, new DiffSideRow(false, row));
        Assert.Equal(withKey ? 1 : 0, view.FindAll(".diff-history").Count);
        if (!withKey)
        {
            return;
        }

        await FireAsync(view, ".diff-history", e => e.ClickAsync());

        await view.WaitForAssertionAsync(() => Assert.NotNull(view.Find(".row-history-dialog .row-history-none")));
        Assert.Equal(new RowKey.PrimaryKey([2m]), read);
        await FireAsync(view, ".row-history-dialog footer .btn.primary", e => e.ClickAsync());
        Assert.Empty(view.FindAll(".row-history-dialog"));
    }

    [Fact]
    public async Task The_details_of_an_error_on_prod_hide_its_values()
    {
        var view = await RenderAsync(true, false);

        await view.InvokeAsync(() => view.Find(".diff-error .link-btn").ClickAsync());

        Assert.True(App.Shell.ErrorMasked);
    }
}
