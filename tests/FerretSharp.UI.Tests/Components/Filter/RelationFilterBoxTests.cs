using Bunit;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using FerretSharp.UI.Tests.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>"+ Relationship ▾" and the box of a relation filter in the filter bar (WP-80).</summary>
public sealed class RelationFilterBoxTests : ComponentTest
{
    private static readonly TableSummary Auftrag = RelationFilterRowsTests.AuftragDetails.Table;

    private readonly TestFolder _folder = new();
    private int _applied;

    public RelationFilterBoxTests() =>
        Services.AddSingleton(new FilterPresetService(new FilterPresetStore(_folder.Combine("filter-presets.json")), NullLogger<FilterPresetService>.Instance));

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }

    private Task<(IRenderedComponent<FilterBar> Bar, TableTab Tab)> RenderAsync(params FilterRow[] rows) => RenderAsync(presets: false, rows);

    private async Task<(IRenderedComponent<FilterBar> Bar, TableTab Tab)> RenderAsync(bool presets, params FilterRow[] rows)
    {
        App.Tables = [TestApp.Kunden, Auftrag];
        App.OtherDetails.TryAdd("AUFTRAG", RelationFilterRowsTests.AuftragDetails);
        App.ForeignKeys = [RelationFilterRowsTests.AuftragKunde, new("GUESS", TestApp.Kunden.Ref, ["ID"], Auftrag.Ref, ["ID"], FkSource.Convention)];
        ComponentFactories.AddStub(type => !presets && type == typeof(PresetMenu) || type == typeof(LinqMenu) || type == typeof(ColumnPicker));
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

    /// <summary>
    /// Code review, 2 and 6: a table without columns (gone, no rights) is named, with nothing to add a condition to – that threw. Read
    /// after all, by "Apply" or F5, the error goes.
    /// </summary>
    [Fact]
    public async Task A_table_that_cannot_be_read_is_named_until_it_is_there()
    {
        App.OtherDetails["AUFTRAG"] = RelationFilterRowsTests.AuftragDetails with { Columns = [] };
        var (bar, tab) = await RenderAsync(new FilterRow { Relation = new RelationRow([RelationFilterRowsTests.Orders]) });

        await bar.WaitForAssertionAsync(() => Assert.Contains(TextFormat.Format(GridText.Relation_NotReadable, "AUFTRAG"), bar.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(bar.FindAll("button"), b => b.GetAttribute("title") == TextFormat.Format(GridText.Relation_AddRowTitle, "AUFTRAG"));

        tab.UseRelated(RelationFilterRowsTests.AuftragDetails);
        await bar.InvokeAsync(() => bar.Render());
        await bar.WaitForAssertionAsync(() => Assert.Empty(bar.FindAll(".filter-error")));
        Assert.Contains(bar.FindAll("button"), b => b.GetAttribute("title") == TextFormat.Format(GridText.Relation_AddRowTitle, "AUFTRAG"));
    }

    /// <summary>Code review, 6: the user makes the index the hint asks for; the schema is read again then, F5 forgets the indexes.</summary>
    [Fact]
    public async Task The_hint_on_an_index_goes_once_the_index_is_there()
    {
        var (bar, tab) = await RenderAsync(new FilterRow { Relation = new RelationRow([RelationFilterRowsTests.Orders]) });
        var hint = TextFormat.Format(GridText.Relation_NoIndex, "AUFTRAG", "KUNDE_ID");
        await bar.WaitForAssertionAsync(() => Assert.Contains(hint, bar.Markup, StringComparison.Ordinal));

        App.Indexes = [new IndexInfo("APP_USER", "IX", "NORMAL", false, "VALID", [new IndexColumn("KUNDE_ID", false, false)], null, false, true)];
        tab.AskRelatedAnew();
        await bar.InvokeAsync(() => bar.Render());

        await bar.WaitForAssertionAsync(() => Assert.DoesNotContain(hint, bar.Markup, StringComparison.Ordinal));
    }

    /// <summary>
    /// Code review, 4: the rows are a component of their own since WP-80, and the bar beside them has to hear of a change – the preset
    /// button says "changed" at once, also for a condition of a relation filter.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_changed_row_shows_at_the_preset_at_once(bool inRelation)
    {
        var relation = new RelationRow([RelationFilterRowsTests.Orders]);
        relation.Filter.Add(new FilterRow { Column = "STATUS", Op = FilterOperator.Equals, Value = "A" });
        FilterRow[] rows = [new FilterRow { Column = "ID", Op = FilterOperator.Gt, Value = "1" }, new FilterRow { Relation = relation }];
        var presets = Services.GetRequiredService<FilterPresetService>();
        await presets.EnsureLoadedAsync();
        var (saved, error) = await presets.SaveAsync(TestApp.Kunden, "Offen", [.. rows.Select(r => r.ToCondition())], []);
        Assert.Null(error);
        var (bar, tab) = await RenderAsync(presets: true, rows);
        tab.Preset = saved!.Id;
        await bar.InvokeAsync(() => bar.Render());
        await bar.WaitForAssertionAsync(() => Assert.Contains(bar.FindAll("button"), b => b.TextContent.Trim() == "Offen"));

        // The rows of a relationship come with its table, read in the background (red in the CI of WP-45).
        var input = inRelation ? ".relation-rows input.value" : ".filterbar > .filter-rows > .filter-row input.value";
        await bar.WaitForElementAsync(input);
        await FireAsync(bar, input, e => e.InputAsync("2"));

        Assert.DoesNotContain(bar.FindAll("button"), b => b.TextContent.Trim() == "Offen");
        Assert.Equal(0, _applied);
    }
}
