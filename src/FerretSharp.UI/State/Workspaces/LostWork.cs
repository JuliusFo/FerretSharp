namespace FerretSharp.UI.State;

/// <summary>What one workspace of a lost connection still holds in memory, and connecting again or disconnecting drops.</summary>
/// <param name="Drafts">Tabs with a table draft or a value typed in the form.</param>
/// <param name="Committing">A commit was on its way when the connection was lost: whether it arrived is not known.</param>
public sealed record LostWorkItem(WorkspaceTabs Workspace, EditSummary Summary, int Drafts, bool Committing);

/// <summary>Asked before work of a lost connection is dropped; <paramref name="Continue"/> runs once the user agreed.</summary>
/// <param name="What">What was asked for ("Reconnect …", "Disconnect …").</param>
public sealed record DropWorkQuestion(string What, string ConfirmLabel, IReadOnlyList<LostWorkItem> Items, Func<Task> Continue);

/// <summary>
/// The work a lost connection leaves behind (review 3.83.0, A2 and A9). With the session only its transaction is gone; pending
/// changes, drafts and typed values live in the app and went away unsaid with "Reconnect". One place for the banner, the
/// dialogs that reconnect, disconnecting and reconnecting by itself.
/// </summary>
public static class LostWork
{
    /// <summary>The workspaces that would lose something, each with what.</summary>
    public static IReadOnlyList<LostWorkItem> Of(ShellState shell, WorkspaceEditing editing, IEnumerable<WorkspaceTabs> workspaces)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(editing);
        ArgumentNullException.ThrowIfNull(workspaces);
        return [.. workspaces
            .Select(w => new LostWorkItem(w, editing.SummaryOf(w), DraftsIn(shell, w), editing.IsCommitting(w.WorkspaceId)))
            .Where(i => i.Summary.Pending > 0 || i.Summary.Flushed > 0 || i.Drafts > 0 || i.Committing)];
    }

    /// <summary>The tabs closing would ask about for a draft or a typed value (<see cref="CloseTabQuestion.For"/>).</summary>
    public static int DraftsIn(ShellState shell, WorkspaceTabs workspace)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(workspace);
        var own = shell.OtherWindowOf(workspace.ConnectionId) ?? shell; // the forms answer to the window they are in (code review R13, 6)
        return workspace.Tabs.Count(t => CloseTabQuestion.For(t, own.HasTypedValues(t)) is { Loss: CloseTabLoss.TableDraft or CloseTabLoss.TypedValue });
    }
}
