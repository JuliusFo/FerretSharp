using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>The dock below the diagram in "Abfrage bauen" (WP-97): what of the saved query the schema lacks stands in the warning box.</summary>
public sealed class QueryDesignPanelTests : ComponentTest
{
    private static TableDetails Details(string name, params string[] columns) =>
        new(new TableSummary("APP", name, TableKind.Table), [.. columns.Select(c => new ColumnInfo(c, "NUMBER", null, false, 10, 0, true, false, null, 0))], ["ID"], [], false);

    private static readonly TableDetails Auftrag = Details("AUFTRAG", "ID", "KUNDE_ID");
    private static readonly TableDetails Kunde = Details("KUNDE", "ID");
    private static readonly ForeignKeyInfo AuftragKunde = new("FK_1", Auftrag.Table.Ref, ["KUNDE_ID"], Kunde.Table.Ref, ["ID"], FkSource.Declared);

    /// <summary>The fix of fix/query-linq-notes, lost once in WP-97 (review WP-97, 1).</summary>
    [Fact]
    public async Task A_relationship_the_schema_no_longer_has_is_named_in_the_warning_box()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        var editor = new QueryDesignEditor(new TableTab(Guid.NewGuid(), Auftrag.Table));
        editor.Load(new RelationGraph([AuftragKunde]));
        editor.ToggleEdge(AuftragKunde);
        editor.Load(new RelationGraph([])); // the schema read again without the relationship

        var panel = Render<QueryDesignPanel>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.Editor, editor)
            .Add(c => c.Tab, new TableTab(Guid.NewGuid(), Auftrag.Table)));

        var box = panel.Find(".query-dock-body > .query-notes[role=status]");
        Assert.Equal(editor.Notes, box.QuerySelectorAll("p span").Select(s => s.TextContent));
        Assert.NotEmpty(editor.Notes);
    }
}
