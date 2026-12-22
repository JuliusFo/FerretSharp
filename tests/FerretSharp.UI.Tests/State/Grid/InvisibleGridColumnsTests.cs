using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-119: which INVISIBLE columns a table tab shows, and what follows it – the grid's columns, exports, statements, the saved tab.</summary>
public sealed class InvisibleGridColumnsTests
{
    private static readonly TableSummary Summary = new("APP", "KONTO", TableKind.Table);

    private static readonly TableDetails Konto = new(Summary,
    [
        new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
        new("PFLICHT", "NUMBER", null, false, 10, 0, false, false, null, 2, IsInvisible: true),
        new("INTERN", "NUMBER", null, false, 10, 0, true, false, null, 3, IsInvisible: true),
    ], ["ID"], [], false);

    private static TableGridColumns Columns(bool showInvisible) =>
        new(Konto, TablePresentation.Plain(Konto), ColumnHeaderLines.All, [], DisplayNames.None, DisplayColumns.Empty, ["INTERN"], showInvisible);

    [Fact]
    public void The_grid_gets_every_column_and_hides_the_invisible_ones_a_row_does_not_need()
    {
        Assert.Equal([("c0", false, false), ("c1", true, false), ("c2", true, true)], Columns(false).All().Select(c => (c.Id, c.Invisible, c.Hidden)));
        Assert.DoesNotContain(Columns(true).All(), c => c.Hidden);
        Assert.Equal(["c0", "c2", "c1"], Columns(false).InDisplayOrder().Select(c => c.Id)); // a hidden pin keeps its place
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_switch_is_saved_with_the_tab_and_followed_by_exports_and_statements(bool show)
    {
        var tab = new TableTab(Guid.NewGuid(), Summary) { ShowInvisible = show, Details = Konto };

        Assert.Equal(show, TableTab.Restore(tab.WorkspaceId, Summary, tab.ToState([tab])).ShowInvisible);
        var all = AllRowsExports.ForTable(tab, Konto, TablePresentation.Plain(Konto), DisplayNames.None, TablePresentation.Plain, (_, _) => throw new InvalidOperationException());
        Assert.Equal(show ? ["ID", "PFLICHT", "INTERN"] : ["ID", "PFLICHT"], all.Excel().Columns.Select(c => c.Header));
        var star = show ? "SELECT t.*, t.\"PFLICHT\", t.\"INTERN\"\n" : "SELECT t.*, t.\"PFLICHT\"\n";
        var filter = RowFilter.Of([]);
        Assert.StartsWith(star, FilterStatement.Of(Konto, filter, [], Core.Settings.FilterSqlColumns.Star, invisible: show).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_designer_takes_the_visibility_back_and_forth()
    {
        foreach (var column in Konto.Columns.Append(Konto.Columns[0] with { IsIdentity = true, IsInvisible = true }))
        {
            var row = DesignColumn.Of(column);
            Assert.False(row.IsChanged);
            Assert.Equal(column.IsInvisible, row.ToColumn().Column!.IsInvisible);

            row.Invisible = !row.Invisible;

            Assert.True(row.IsChanged);
            Assert.Equal(!column.IsInvisible, row.ToColumn().Column!.IsInvisible);
            Assert.Equal(row.Invisible, row.AsNew().Invisible);
        }
    }
}
