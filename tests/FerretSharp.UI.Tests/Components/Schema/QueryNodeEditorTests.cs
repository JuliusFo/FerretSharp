using Bunit;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// The conditions of a table in "Abfrage bauen" after a workspace file edited by hand (code review WP-113): a row without
/// column names its error at the row, a row that came disabled says so and turns on when it is changed.
/// </summary>
public sealed class QueryNodeEditorTests : ComponentTest
{
    private static readonly TableDetails Auftrag = new(
        new TableSummary("APP", "AUFTRAG", TableKind.Table),
        [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 0), new ColumnInfo("NOTIZ", "CLOB", null, false, null, null, true, false, null, 0)],
        ["ID"], [], false);

    private readonly QueryDesignEditor _editor = new(new TableTab(Guid.NewGuid(), Auftrag.Table));

    public QueryNodeEditorTests()
    {
        _editor.Load(new RelationGraph([]));
        _editor.Loaded(Auftrag);
    }

    private IRenderedComponent<QueryNodeEditor> RenderEditor() =>
        Render<QueryNodeEditor>(p => p
            .Add(c => c.Node, _editor.Design!.Nodes[0])
            .Add(c => c.Details, Auftrag)
            .Add(c => c.Editor, _editor));

    [Fact]
    public void A_condition_without_column_names_its_error_at_the_row()
    {
        _editor.SetFilters(_editor.Design!.Nodes[0], [new QueryFilter(FilterCondition.Of("", FilterOperator.Equals, "1"))]);

        var row = RenderEditor().Find(".query-filter");

        Assert.Equal(QueryText.FilterColumnMissing, row.QuerySelector(".error")!.TextContent);
        Assert.True(row.QuerySelector("select option")!.HasAttribute("disabled")); // a placeholder, not the first column
    }

    [Fact]
    public void A_condition_that_came_disabled_says_so_and_turns_on_when_changed()
    {
        // Repaired from "op": 99 on a CLOB: "=" which the type does not take, disabled.
        _editor.SetFilters(_editor.Design!.Nodes[0], [new QueryFilter(FilterCondition.Of("NOTIZ", FilterOperator.Equals, "x") with { Enabled = false })]);
        var editor = RenderEditor();

        var row = editor.Find(".query-filter");
        Assert.Contains("off", row.ClassList);
        Assert.Equal(SchemaViewText.Query_ConditionOff, row.QuerySelector(".hint")!.TextContent);
        Assert.Null(row.QuerySelector(".error")); // off: no error for the operator
        Assert.Contains(row.QuerySelectorAll("select")[1].QuerySelectorAll("option"), o => o.GetAttribute("value") == nameof(FilterOperator.Equals));

        editor.Find(".query-filter input.field").Change("y");

        Assert.True(Assert.Single(_editor.Design!.Nodes[0].State.Filters).Condition.Enabled);
    }
}
