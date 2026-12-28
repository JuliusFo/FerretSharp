using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>What the frame of a form decides itself: how it shows the rows referencing the shown one.</summary>
public sealed class FormPanelFrameTests : ComponentTest
{
    private static readonly TableSummary AuftragTable = new("APP_USER", "AUFTRAG", TableKind.Table);

    private static readonly ForeignKeyInfo AuftragKunde = new(
        "FK_AUFTRAG_KUNDE", AuftragTable.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared);

    /// <summary>The footprints below "Referenced by" say where they lead: the detail pane or a linked tab, as the setting says.</summary>
    [Theory]
    [InlineData(LinkTarget.DetailPane)]
    [InlineData(LinkTarget.Tab)]
    public async Task Open_linked_of_a_referencing_table_names_its_target(LinkTarget target)
    {
        App.Tables = [TestApp.Kunden, AuftragTable];
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        await App.Settings.UpdateAsync(s => s with { LinkOpens = target }, Ct);
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var jump = new FkJump(AuftragKunde, JumpDirection.Incoming, AuftragTable.Ref, [FilterCondition.Of("KUNDE_ID", FilterOperator.Equals, "1")], null);
        var time = new FakeTimeProvider();
        var counts = new FkCounts((_, _) => Task.FromResult(new DbResult<long?>(3, null, false)), () => { }, time);
        using var incoming = new IncomingCounts(counts, () => FkCountMode.OnHover, work => work(), () => { }, time);
        var found = incoming.StartAsync(() => [jump]);
        time.Advance(IncomingCounts.Delay);
        await found;

        var frame = Render<FormPanelFrame>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .Add(f => f.Tab, tab)
            .Add(f => f.Position, "1")
            .Add(f => f.RowLoaded, true)
            .Add(f => f.HideEmptyTitle, "")
            .Add(f => f.Presentation, scope.Presentations.For(App.KundenDetails))
            .Add(f => f.Field, _ => "")
            .Add(f => f.Incoming, incoming));

        var (link, hint) = target == LinkTarget.DetailPane
            ? (GridText.FkJump_OpenInDetail, GridText.FkJump_DetailHint)
            : (GridText.FkJump_OpenLinked, GridText.FkJump_LinkedHint);
        Assert.Equal(link, frame.Find(".form-incoming .ctx-link").GetAttribute("title"));
        Assert.EndsWith(hint, frame.Find(".form-incoming .ctx-jump").GetAttribute("title"), StringComparison.Ordinal);
    }
}
