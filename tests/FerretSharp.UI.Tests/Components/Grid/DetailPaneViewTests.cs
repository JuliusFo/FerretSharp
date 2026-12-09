using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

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

    private int _auftragLoads;

    public DetailPaneViewTests() => App.Tables = [TestApp.Kunden, AuftragTable];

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

    private IRenderedComponent<DetailPaneView> RenderPane(ConnectionScope scope, DetailPane pane, bool shown) =>
        Render<DetailPaneView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(scope.Presentations)
            .Add(v => v.Pane, pane)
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

    /// <summary>The relationships of the C# model come after the schema, without reloading it: the head offers them then.</summary>
    [Fact]
    public async Task The_head_offers_relationships_that_come_after_the_schema()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var host = App.Shell.OpenTable(TestApp.Kunden)!;
        var view = RenderPane(scope, host.Detail!, shown: false);
        Assert.Empty(view.FindAll("select.detail-relation"));

        scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [AuftragKunde with { Source = FkSource.ClrModel }]);
        view.Render();

        var option = Assert.Single(view.FindAll("select.detail-relation option"), o => o.TextContent.Contains("AUFTRAG", StringComparison.Ordinal));
        Assert.Contains("FK_AUFTRAG_KUNDE", option.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_structure_is_tried_again_when_shown_again_or_reloaded_not_on_every_render()
    {
        var failing = true;
        FailAuftrag(() => failing);
        var (scope, _, pane) = await OpenAsync();
        var view = RenderPane(scope, pane, shown: true);
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".detail-body .tab-error")));
        Assert.Equal(1, _auftragLoads);

        view.Render(); // the tab drew again: the error stays, no new round trip
        Assert.Equal(1, _auftragLoads);

        view.Render(p => p.Add(v => v.Shown, false));
        view.Render(p => p.Add(v => v.Shown, true));
        view.WaitForAssertion(() => Assert.Equal(2, _auftragLoads));

        await view.Find("button[title='Zeilen des Detailbereichs neu laden']").ClickAsync(new MouseEventArgs());
        view.WaitForAssertion(() => Assert.Equal(3, _auftragLoads));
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
        var view = RenderPane(scope, pane, shown: true);
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".detail-body .tab-error")));
        var tab = pane.Tab!;

        FocusKunde(host, 2);
        view.Render();
        Assert.True(tab.RowsStale); // not read on the render: the delay decides
        view.WaitForAssertion(() => Assert.False(tab.RowsStale), TimeSpan.FromSeconds(5));

        view.Render(p => p.Add(v => v.Shown, false));
        FocusKunde(host, 3);
        view.Render();
        Assert.True(tab.RowsStale); // out of view: nothing read

        view.Render(p => p.Add(v => v.Shown, true));
        view.WaitForAssertion(() => Assert.False(tab.RowsStale));
    }
}
