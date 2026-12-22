using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The card at a table of the diagram (WP-97): which node it shows when the query reaches the table over two ways, the ways
/// into the query it offers for a table not in it, how it follows steps in and out, and the columns it lists.
/// </summary>
public class QueryDesignEditorCardTests
{
    private const string Owner = "APP";

    private static ColumnInfo Col(string name, string type = "NUMBER") =>
        new(name, type, type == "VARCHAR2" ? 50 : null, false, type == "NUMBER" ? 10 : null, type == "NUMBER" ? 0 : null, true, false, null, 0);

    private static TableDetails Table(string name, params ColumnInfo[] columns) =>
        new(new TableSummary(Owner, name, TableKind.Table), columns, ["ID"], [], false);

    private static readonly TableDetails Auftrag = Table("AUFTRAG", Col("ID"), Col("KUNDE_ID"), Col("LIEFERKUNDE_ID"), Col("NOTIZ", "CLOB"));
    private static readonly TableDetails Kunde = Table("KUNDE", Col("ID"), Col("NAME", "VARCHAR2"), Col("NAME2", "VARCHAR2"), Col("ORT", "VARCHAR2"));
    private static readonly TableDetails Position = Table("POSITION", Col("ID"), Col("AUFTRAG_ID"));
    private static readonly TableDetails Land = Table("LAND", Col("ID"));

    private static readonly ForeignKeyInfo Kunde1 = new("FK_AUFTRAG_KUNDE", Auftrag.Table.Ref, ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo Kunde2 = new("FK_AUFTRAG_LIEFERKUNDE", Auftrag.Table.Ref, ["LIEFERKUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly ForeignKeyInfo PositionAuftrag = new("FK_POSITION_AUFTRAG", Position.Table.Ref, ["AUFTRAG_ID"], Auftrag.Table.Ref, ["ID"], FkSource.Declared);
    private static readonly RelationGraph Graph = new([Kunde1, Kunde2, PositionAuftrag]);

    private static QueryDesignEditor Open()
    {
        var editor = new QueryDesignEditor(new TableTab(Guid.NewGuid(), Auftrag.Table));
        editor.Load(Graph);
        return editor;
    }

    [Fact]
    public void A_table_reached_over_two_ways_shows_the_selected_one_and_the_first_otherwise()
    {
        var editor = Open();
        editor.ToggleEdge(Kunde1);
        editor.Select(editor.Design!.Nodes[0]);
        editor.ToggleEdge(Kunde2);
        var ways = editor.NodesOf(Kunde.Table.Ref);
        Assert.Equal(["KUNDE_ID", "LIEFERKUNDE_ID"], ways.Select(n => n.Relation!.FromColumns[0]));

        // The edge click selected the second way and opened its card.
        Assert.Equal(Kunde.Table.Ref, editor.Card);
        Assert.Same(ways[1], editor.CardNode);

        editor.OpenCard(ways[0]);
        Assert.Same(ways[0], editor.CardNode);

        // Opened from the diagram with the root selected: the first way.
        editor.Select(editor.Design!.Nodes[0]);
        editor.OpenCard(Kunde.Table.Ref);
        Assert.Equal(Kunde.Table.Ref, editor.Selected!.Table);
        Assert.Same(editor.NodesOf(Kunde.Table.Ref)[0], editor.CardNode);

        editor.CloseCard();
        Assert.Null(editor.CardNode);
    }

    [Fact]
    public void The_card_of_a_table_not_in_the_query_offers_every_way_into_it_and_taking_one_moves_the_card_to_the_new_node()
    {
        var editor = Open();
        editor.OpenCard(Kunde.Table.Ref);
        Assert.Null(editor.CardNode);

        var ways = editor.WaysTo(Kunde.Table.Ref);
        Assert.Equal(["KUNDE_ID", "LIEFERKUNDE_ID"], ways.Select(w => w.Relation.FromColumns[0]));
        Assert.All(ways, w => Assert.True(w.From.IsRoot));
        Assert.Empty(editor.WaysTo(Land.Table.Ref)); // no relationship from the query

        editor.Add(ways[1].From, ways[1].Step);
        Assert.Equal(Kunde.Table.Ref, editor.Card);
        Assert.Equal("LIEFERKUNDE_ID", editor.CardNode!.Relation!.FromColumns[0]);
        Assert.Equal(["KUNDE_ID"], editor.WaysTo(Kunde.Table.Ref).Select(w => w.Relation.FromColumns[0])); // the way taken is gone
    }

    [Fact]
    public void A_step_added_without_a_card_opens_none_and_removing_the_last_node_on_the_card_s_table_moves_the_card_back()
    {
        var editor = Open();
        editor.Add(editor.Design!.Nodes[0], QueryDesign.StepFrom(Auftrag.Table.Ref, PositionAuftrag)!);
        Assert.Null(editor.Card);

        var position = editor.Selected!;
        editor.OpenCard(position);
        editor.Remove(position);

        Assert.Equal(Auftrag.Table.Ref, editor.Card); // the node it hung on
        Assert.True(editor.CardNode!.IsRoot);
    }

    [Fact]
    public void A_second_click_on_the_edge_just_added_takes_it_out_and_the_card_goes_back_to_the_table_it_came_from()
    {
        var editor = Open();
        editor.ToggleEdge(PositionAuftrag);
        Assert.Equal(Position.Table.Ref, editor.Card);

        editor.ToggleEdge(PositionAuftrag);

        Assert.Equal(Auftrag.Table.Ref, editor.Card);
    }

    /// <summary>Review WP-97, 4: the card went to the selected node of another branch.</summary>
    [Fact]
    public void A_click_on_the_edge_of_another_branch_takes_it_out_and_the_card_goes_to_the_node_it_hung_on()
    {
        var editor = Open();
        editor.ToggleEdge(Kunde1);
        editor.Select(editor.Design!.Nodes[0]);
        editor.ToggleEdge(PositionAuftrag); // POSITION selected, the customer in another branch
        Assert.Equal(Position.Table.Ref, editor.Selected!.Table);

        editor.ToggleEdge(Kunde1);

        Assert.Empty(editor.NodesOf(Kunde.Table.Ref));
        Assert.Equal(Auftrag.Table.Ref, editor.Card);
        Assert.True(editor.CardNode!.IsRoot);
    }

    /// <summary>NAME2 is in the result.</summary>
    [Theory]
    [InlineData(null, false, "ID,NAME,NAME2,ORT")]
    [InlineData(" name ", false, "NAME,NAME2")]
    [InlineData("na me2", false, "NAME2")] // every word, as in each column search (review 3.83.0, A17)
    [InlineData("wohnort", false, "ORT")] // by its C# name
    [InlineData("", true, "NAME2")]
    [InlineData("ort", true, "")]
    public void The_card_lists_the_columns_containing_the_search_in_any_case_and_with_chosen_only_those_in_the_result(string? search, bool onlyChosen, string expected)
    {
        var editor = Open();
        editor.ToggleEdge(Kunde1);
        editor.ToggleColumn(editor.Selected!, "NAME2");

        var columns = QueryDesignEditor.CardColumns(Kunde, editor.Selected!, search, onlyChosen, i => Kunde.Columns[i].Name == "ORT" ? "Wohnort" : null);

        Assert.Equal(expected, string.Join(",", columns.Select(c => c.Name)));
    }

    [Fact]
    public void Every_change_of_the_query_counts_and_a_look_at_another_card_does_not()
    {
        var editor = Open();
        var before = editor.Version;

        editor.OpenCard(Kunde.Table.Ref);
        editor.CloseCard();
        Assert.Equal(before, editor.Version);

        editor.ToggleColumn(editor.Design!.Nodes[0], "ID");
        Assert.Equal(before + 1, editor.Version);
    }
}
