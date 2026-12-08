using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The conflict of a write (R11 A2): a delete and an update by ROWID compare the whole row, so a column the user does not
/// write can differ – it shows no value of the user's, and a delete is confirmed as "delete anyway".
/// </summary>
public sealed class WriteProblemDialogTests : ComponentTest
{
    private static readonly TableDetails Table = new(
        TestApp.Kunden,
        [
            new ColumnInfo("NAME", "VARCHAR2", 20, true, null, null, true, false, null, 0),
            new ColumnInfo("ORT", "VARCHAR2", 20, true, null, null, true, false, null, 0),
        ],
        [], [], false);

    private static readonly RowData Row = new(new RowKey.RowId("AAAX"), ["Müller", "Bonn"]);

    private IRenderedComponent<WriteProblemDialog> Conflict(Action<ChangeTracker> change)
    {
        var tracker = new ChangeTracker(Table);
        change(tracker);
        var operation = Assert.Single(tracker.PendingOperations());
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden) { Changes = tracker };
        var error = new ConcurrencyConflictException(operation, [new ConcurrencyDifference(1, "Bonn", "Köln")]);
        return Render<WriteProblemDialog>(p => p.Add(d => d.Problem, new FlushProblem(tab.WorkspaceId, tab, error, false, null)));
    }

    [Fact]
    public void A_delete_shows_the_row_as_deleted_and_is_confirmed_as_delete_anyway()
    {
        var dialog = Conflict(tracker => tracker.Delete(Row));

        Assert.Equal(["ORT", "Bonn", "Köln", GridText.Problem_Deleting], dialog.FindAll(".conflict-values tbody td").Select(td => td.TextContent));
        Assert.Equal(GridText.Problem_DeleteAnyway, dialog.Find("button.danger-solid").TextContent.Trim());
    }

    [Fact]
    public void An_update_by_rowid_shows_a_column_it_does_not_write_as_unchanged()
    {
        var dialog = Conflict(tracker => tracker.SetValue(Row, 0, "Meier"));

        Assert.Equal(["ORT", "Bonn", "Köln", GridText.Problem_NotChanging], dialog.FindAll(".conflict-values tbody td").Select(td => td.TextContent));
        Assert.Equal(GridText.Problem_Overwrite, dialog.Find("button.danger-solid").TextContent.Trim());
    }
}
