using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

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

    private IRenderedComponent<WriteProblemDialog> Conflict(Action<ChangeTracker> change) =>
        Dialog(change, operation => new ConcurrencyConflictException(operation, [new ConcurrencyDifference(1, "Bonn", "Köln")]));

    private IRenderedComponent<WriteProblemDialog> Dialog(Action<ChangeTracker> change, Func<PendingOperation, FlushException> error)
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var tracker = tab.TrackerFor(Table, WriteGate.Open)!;
        change(tracker);
        var operation = Assert.Single(tracker.PendingOperations());
        return Render<WriteProblemDialog>(p => p.Add(d => d.Problem, new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, error(operation), null)));
    }

    /// <summary>
    /// Review 3.75.0 write path, C10 (M33): Oracle refused the write (a constraint). The dialog says so with Oracle's message,
    /// and OK is the only answer – there is nothing to retry or overwrite.
    /// </summary>
    [Fact]
    public void A_write_oracle_refused_shows_why_and_offers_only_ok()
    {
        var dialog = Dialog(
            tracker => tracker.SetValue(Row, 0, "Meier"),
            operation => new WriteFailedException(operation, new DatabaseException("check constraint violated", "ORA-02290")));

        Assert.Equal(GridText.Problem_WriteRefused, dialog.Find("header span").TextContent);
        Assert.Contains("ORA-02290: check constraint violated", dialog.Find(".dialog-body").TextContent);
        Assert.Equal([CommonText.Ok], dialog.FindAll("footer button").Select(b => b.TextContent.Trim()));
    }

    /// <summary>R25: Escape did nothing, not even where OK was the only button. It is the button that has the focus: cancel, nothing is lost.</summary>
    [Fact]
    public async Task Escape_is_cancel()
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        tab.TrackerFor(Table, WriteGate.Open)!.SetValue(Row, 0, "Meier");
        var operation = Assert.Single(tab.Changes!.PendingOperations());
        ProblemChoice? choice = null;
        var dialog = Render<WriteProblemDialog>(p => p
            .Add(d => d.Problem, new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, new RowGoneException(operation), null))
            .Add(d => d.OnChoice, c => choice = c));

        await dialog.Find(".modal").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });

        Assert.Equal(ProblemChoice.Cancel, choice);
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

    /// <summary>
    /// A redo also checks what a later write taken back will change in the row (fix-foreign-changes-overwritten, seen in the app): the
    /// dialog called that column unchanged although the next redo writes it, or deletes the row.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_redo_shows_what_the_next_write_taken_back_does_to_the_row(bool deletes)
    {
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var tracker = tab.TrackerFor(Table, WriteGate.Open)!;
        tracker.SetValue(Row, 0, "Meier");
        var first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        if (deletes)
        {
            tracker.Delete(Row);
        }
        else
        {
            tracker.SetValue(Row, 1, "Aachen");
        }

        var second = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(second);
        tracker.UndoFlush(first);
        var error = new ConcurrencyConflictException(Assert.Single(tracker.PendingOperations(first)), [new ConcurrencyDifference(1, "Bonn", "Köln")]);

        var dialog = Render<WriteProblemDialog>(p => p.Add(d => d.Problem, new FlushProblem(WriteAttempt.Write(tab.WorkspaceId), tab, error, null)));

        Assert.Equal(["ORT", "Bonn", "Köln", deletes ? GridText.Problem_Deleting : "Aachen"], dialog.FindAll(".conflict-values tbody td").Select(td => td.TextContent));
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A11: two rows in conflict, "overwrite" clicked twice – the second click met the dialog of the second
    /// row, which nobody had read, and overwrote it, too.
    /// </summary>
    [Fact]
    public async Task The_second_click_of_a_double_click_does_not_answer_the_next_question()
    {
        var answers = new List<ProblemChoice>();
        var dialog = Conflict(tracker => tracker.SetValue(Row, 0, "Meier"));
        dialog.Render(p => p.Add(d => d.OnChoice, answers.Add));

        await dialog.Find("button.danger-solid").ClickAsync(new() { Detail = 2 });
        Assert.Empty(answers);

        await dialog.Find("button.danger-solid").ClickAsync(new() { Detail = 1 });
        Assert.Equal([ProblemChoice.Overwrite], answers);
    }

    /// <summary>A11, the question about changed keys likewise; "Cancel" writes nothing and may answer at any click.</summary>
    [Fact]
    public async Task The_second_click_of_a_double_click_does_not_write_a_changed_key_either()
    {
        var answers = new List<bool>();
        var tab = new TableTab(Guid.NewGuid(), TestApp.Kunden);
        var dialog = Render<KeyChangeDialog>(p => p
            .Add(d => d.Question, new KeyChangeQuestion(WriteAttempt.Write(tab.WorkspaceId), tab, [Guid.NewGuid()], [])).Add(d => d.OnAnswer, answers.Add));

        await dialog.Find("button.danger-solid").ClickAsync(new() { Detail = 2 });
        Assert.Empty(answers);

        await dialog.Find("button.danger-solid").ClickAsync(new() { Detail = 1 });
        Assert.Equal([true], answers);
    }
}
