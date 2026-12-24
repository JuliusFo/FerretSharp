using Bunit;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using FerretSharp.UI.Tests.State;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>"+ Relationship ▾" and the box of a relation filter in the filter bar (WP-80).</summary>
public sealed class RelationFilterBoxTests : ComponentTest
{
    private static readonly TableSummary Auftrag = RelationFilterRowsTests.AuftragDetails.Table;

    private int _applied;

    private async Task<(IRenderedComponent<FilterBar> Bar, TableTab Tab)> RenderAsync(params FilterRow[] rows)
    {
        App.Tables = [TestApp.Kunden, Auftrag];
        App.OtherDetails["AUFTRAG"] = RelationFilterRowsTests.AuftragDetails;
        App.ForeignKeys = [RelationFilterRowsTests.AuftragKunde, new("GUESS", TestApp.Kunden.Ref, ["ID"], Auftrag.Ref, ["ID"], FkSource.Convention)];
        ComponentFactories.AddStub(type => type == typeof(PresetMenu) || type == typeof(LinqMenu) || type == typeof(ColumnPicker));
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        foreach (var row in rows)
        {
            tab.AddFilterRow(row);
        }

        var bar = Render<FilterBar>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell)
            .Add(b => b.Tab, tab).Add(b => b.Details, App.KundenDetails).Add(b => b.OnApply, () => _applied++));
        return (bar, tab);
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<FilterBar> bar, string title) => bar.FindAll("button").First(b => b.GetAttribute("title") == title);

    [Fact]
    public async Task A_relationship_from_the_menu_becomes_a_box_with_rows_on_its_table()
    {
        var (bar, tab) = await RenderAsync();

        await Button(bar, GridText.Relation_AddTitle).ClickAsync(new());
        Assert.Equal([GridText.Relation_ReferencedBy, GridText.Relation_Inferred], bar.FindAll(".relation-steps .group-head-btn").Select(h => h.TextContent));
        await bar.FindAll(".relation-step")[0].ClickAsync(new());

        var relation = Assert.Single(tab.FilterRows).Relation!;
        Assert.Equal(["AUFTRAG"], relation.Steps.Select(s => s.Table));
        Assert.Equal(0, _applied); // like a new row: nothing is read before "Apply"

        await bar.WaitForAssertionAsync(() => Button(bar, TextFormat.Format(GridText.Relation_AddRowTitle, "AUFTRAG")));
        await Button(bar, TextFormat.Format(GridText.Relation_AddRowTitle, "AUFTRAG")).ClickAsync(new());
        Assert.Equal("STATUS", Assert.Single(relation.Filter.Rows).Column); // a column of the related table
        Assert.Single(bar.FindAll(".relation-rows .filter-row"));

        await Button(bar, GridText.Relation_Remove).ClickAsync(new());
        Assert.Empty(tab.FilterRows);
        Assert.Equal(1, _applied);
    }

    [Theory]
    [InlineData("KUNDE_ID", false)]
    [InlineData("STATUS", true)]
    public async Task A_missing_index_on_the_way_to_children_is_said(string indexed, bool hint)
    {
        App.Indexes = [new IndexInfo("APP_USER", "IX", "NORMAL", false, "VALID", [new IndexColumn(indexed, false, false)], null, false, true)];
        var (bar, tab) = await RenderAsync(new FilterRow { Relation = new RelationRow([RelationFilterRowsTests.Orders]) });

        await bar.WaitForAssertionAsync(() => Assert.True(tab.RelatedIndexes.ContainsKey(Auftrag.Ref)));
        await bar.WaitForAssertionAsync(() => Assert.Equal(hint, bar.Markup.Contains(
            TextFormat.Format(GridText.Relation_NoIndex, "AUFTRAG", "KUNDE_ID"), StringComparison.Ordinal)));
    }
}
