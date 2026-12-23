using Bunit;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The card at a table of "Abfrage bauen" (WP-97): what it shows for a table over two ways and for one not in the query,
/// where the focus goes, and what the keyboard and its filters do. Which node and which ways are the editor's (State tests).
/// </summary>
public sealed class QueryNodeCardTests : ComponentTest
{
    private const string Owner = "APP";

    private static ColumnInfo Col(string name, string type = "VARCHAR2") => new(name, type, 50, false, null, null, true, false, null, 0);

    private static readonly TableDetails Auftrag = Details("AUFTRAG", "ID", "KUNDE_ID", "LIEFERKUNDE_ID");
    private static readonly TableDetails Kunde = Details("KUNDE", "ID", "NAME", "ORT");

    private static TableDetails Details(string name, params string[] columns) =>
        new(new TableSummary(Owner, name, TableKind.Table), [.. columns.Select(c => Col(c))], ["ID"], [], false);

    private static readonly ForeignKeyInfo Kunde1 = new("FK_1", Auftrag.Table.Ref, ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo Kunde2 = new("FK_2", Auftrag.Table.Ref, ["LIEFERKUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);

    private readonly QueryDesignEditor _editor = new(new TableTab(Guid.NewGuid(), Auftrag.Table));
    private int _changed;
    private int _closed;
    private QueryNode? _selected;

    public QueryNodeCardTests()
    {
        _editor.Load(new RelationGraph([Kunde1, Kunde2]));
        _editor.Loaded(Auftrag);
        _editor.Loaded(Kunde);
    }

    private IRenderedComponent<QueryNodeCard> RenderCard() =>
        Render<QueryNodeCard>(p => p
            .AddCascadingValue(App.Window.Shown.Presentations)
            .Add(c => c.Editor, _editor)
            .Add(c => c.Table, Kunde.Table.Ref)
            .Add(c => c.Label, (Func<TableRef, string>)(t => t.Name))
            .Add(c => c.OnChanged, () => _changed++)
            .Add(c => c.OnClose, () => _closed++)
            .Add(c => c.OnSelect, (QueryNode n) => _selected = n));

    private static IReadOnlyList<string> Columns(IRenderedComponent<QueryNodeCard> card) =>
        [.. card.FindAll(".query-card-columns li .mono").Select(e => e.TextContent)];

    [Fact]
    public async Task A_table_over_two_ways_offers_both_the_search_takes_the_focus_and_filters_and_a_tick_changes_the_query()
    {
        _editor.ToggleEdge(Kunde1);
        _editor.Select(_editor.Design!.Nodes[0]);
        _editor.ToggleEdge(Kunde2);
        var card = RenderCard();
        AssertFocused(ReferenceOf(card.Find(".popover-search input"))); // read on the first render (bUnit, ui-component-tests.md)

        Assert.Equal(["über KUNDE_ID", "über LIEFERKUNDE_ID"], card.FindAll(".query-card-ways .seg").Select(b => b.TextContent));
        Assert.Contains("active", card.FindAll(".query-card-ways .seg")[1].ClassList);
        await card.FindAll(".query-card-ways .seg")[0].ClickAsync(new MouseEventArgs());
        Assert.Equal("KUNDE_ID", _selected!.Relation!.FromColumns[0]);

        await card.Find(".popover-search input").InputAsync(new ChangeEventArgs { Value = "na" });
        Assert.Equal(["NAME"], Columns(card));

        await card.Find(".query-card-columns input").ChangeAsync(new ChangeEventArgs { Value = true });
        Assert.Equal(1, _changed);
        Assert.Equal(["NAME"], _editor.CardNode!.State.Columns.Select(c => c.Column));

        await card.Find(".popover-search input").InputAsync(new ChangeEventArgs { Value = "" });
        await card.Find(".popover-search .check input").ChangeAsync(new ChangeEventArgs { Value = true });
        Assert.Equal(["NAME"], Columns(card));
    }

    /// <summary>The card of a table not in the query has no search: it takes the focus itself, or Esc would reach nothing (review WP-97, 5).</summary>
    [Fact]
    public async Task A_table_not_in_the_query_offers_its_ways_and_one_click_takes_it_in()
    {
        var card = RenderCard();
        AssertFocused(ReferenceOf(card.Find(".query-card")));

        Assert.Empty(card.FindAll(".query-card-columns"));
        var ways = card.FindAll(".query-card-way");
        Assert.Equal(["Von AUFTRAG über KUNDE_ID", "Von AUFTRAG über LIEFERKUNDE_ID"], ways.Select(b => b.TextContent));

        await ways[1].ClickAsync(new MouseEventArgs());

        Assert.Equal(1, _changed);
        Assert.Equal("LIEFERKUNDE_ID", _editor.NodesOf(Kunde.Table.Ref).Single().Relation!.FromColumns[0]);
    }

    [Fact]
    public async Task Escape_in_the_card_closes_it()
    {
        _editor.ToggleEdge(Kunde1);
        var card = RenderCard();

        await card.Find(".query-card-columns input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }); // bubbles to the card

        Assert.Equal(1, _closed);
    }
}
