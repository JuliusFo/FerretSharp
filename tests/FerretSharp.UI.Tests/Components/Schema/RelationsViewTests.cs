using Bunit;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>The relationship view of a table tab in "Build query": what it asks the database for again.</summary>
public sealed class RelationsViewTests : ComponentTest
{
    /// <summary>
    /// Code review of R30, 2: F5 asked the schema cache, which answered with the old columns – a key that allows NULL since was still joined so
    /// that rows were missing (deep review 3.84.0 relations, A5).
    /// </summary>
    [Fact]
    public async Task F5_reads_the_columns_of_the_query_from_the_database()
    {
        var auftrag = new TableSummary("APP_USER", "AUFTRAG", TableKind.Table);
        ColumnInfo Column(string name, bool nullable) => new(name, "NUMBER", null, false, 10, 0, nullable, false, null, 1);
        TableDetails Details(bool nullable) => new(auftrag, [Column("ID", false), Column("KUNDE_ID", nullable)], ["ID"], [], false);
        var relation = new ForeignKeyInfo("FK_AUFTRAG_KUNDE", auftrag.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared) { Enforced = true };
        App.Tables = [TestApp.Kunden, auftrag];
        App.ForeignKeys = [relation];
        App.OtherDetails["AUFTRAG"] = Details(nullable: false);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(auftrag)!;
        var step = new QueryStep(RelationGraph.KeyOf(relation), false);
        tab.Design = (QueryDesignState.Empty with { Active = true }).Add([], step).Update([step], n => n with { Columns = [new QueryColumn("ID")] });
        var view = Render<RelationsView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(scope.Models).AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(v => v.Details, App.OtherDetails["AUFTRAG"]).Add(v => v.Tab, tab).Add(v => v.Shown, true).Add(v => v.Version, 0));
        string? Sql() => view.FindComponent<QueryDesignPanel>().Instance.Editor.Sql(DesignSqlMode.Statement)?.Sql;
        await Wait.UntilAsync(() => view.InvokeAsync(Sql) is { IsCompletedSuccessfully: true, Result: { } sql } && sql.Contains("\n  JOIN ", StringComparison.Ordinal), "the first SQL");
        App.OtherDetails["AUFTRAG"] = Details(nullable: true);

        view.Render(p => p.Add(v => v.Version, 1));

        await Wait.UntilAsync(async () => (await view.InvokeAsync(Sql))!.Contains("LEFT JOIN", StringComparison.Ordinal), "the join follows the column of now");
    }
}
