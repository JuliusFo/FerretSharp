using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>What one workspace would lose that nobody can write any more: named first, then dropped.</summary>
/// <param name="Summary">Changes of a lost connection; none for a healthy one – those are committed or discarded (<see cref="LeaveRequest"/>).</param>
/// <param name="DraftTabs">Tabs with a table draft or a value typed in the form or the LOB editor: saved nowhere.</param>
/// <param name="Committing">A commit was on its way when the connection was lost: whether it arrived is not known.</param>
public sealed record LostWorkItem(WorkspaceTabs Workspace, EditSummary Summary, IReadOnlyList<WorkspaceTab> DraftTabs, bool Committing)
{
    public int Drafts => DraftTabs.Count;

    /// <summary>The connection is lost: its changes cannot be written any more.</summary>
    public bool IsLost { get; init; }

    /// <summary>The user agreed to drop this; is <paramref name="now"/> no more than that? Work since then is asked about anew.</summary>
    public bool Covers(LostWorkItem now)
    {
        ArgumentNullException.ThrowIfNull(now);
        return ReferenceEquals(Workspace, now.Workspace) && now.Summary.Pending <= Summary.Pending && now.Summary.Flushed <= Summary.Flushed
            && now.DraftTabs.All(DraftTabs.Contains) && (Committing || !now.Committing);
    }
}

/// <summary>Asked before work nobody can write any more is dropped; <paramref name="Continue"/> runs once the user agreed.</summary>
/// <param name="What">What was asked for ("Reconnect …", "Disconnect …", "Quit").</param>
public sealed record DropWorkQuestion(string What, string ConfirmLabel, IReadOnlyList<LostWorkItem> Items, Func<Task> Continue)
{
    /// <summary>
    /// Workspaces whose file could not be written: tabs, SQL texts and filters since the last save go (review 3.84.0 saved-state, GS2).
    /// </summary>
    public IReadOnlyList<UnsavedWorkspace> Unsaved { get; init; } = [];

    /// <summary>"Try again": saves the <see cref="Unsaved"/> once more, then goes on or asks again; null without any.</summary>
    public Func<Task>? Retry { get; init; }
}

/// <summary>A workspace that could not be saved, as it was when it was asked about: changed since, it is asked about again.</summary>
/// <param name="Name">With its connection.</param>
/// <param name="Error">Why it could not be saved.</param>
public sealed record UnsavedWorkspace(string Name, Core.Workspaces.Workspace State, string? Error);

/// <summary>Asked before exports still running are cancelled (review 3.44.0, A5; 3.83.0, A8).</summary>
/// <param name="What">What was asked for ("Quit", "Disconnect …").</param>
/// <param name="Then">Cancels them and goes on.</param>
public sealed record StopExportsQuestion(string What, IReadOnlyList<BackgroundRead> Exports, Func<Task> Then);

/// <summary>
/// What leaving a workspace would lose – the one place for every way out: disconnecting, closing, quitting, reconnecting, also
/// by itself (review 3.83.0 windows, B1; there were five definitions, and each way forgot something else). Work that can still
/// be committed is asked about by the leave dialog (<see cref="IsUnfinished"/>); what cannot be written any more – the
/// changes of a lost connection (review 3.83.0, A2), drafts and typed values of any – is named and dropped (<see cref="Of"/>).
/// </summary>
public static class LostWork
{
    /// <summary>The workspaces that would lose something nobody can write any more, each with what.</summary>
    /// <param name="isLost">Whether a workspace's connection is lost.</param>
    /// <param name="closes">
    /// The tabs that close; null for all, also those in windows of their own (quitting, disconnecting). With some only, the session
    /// stays: what goes with them are their drafts and pending changes, also of a healthy connection.
    /// </param>
    public static IReadOnlyList<LostWorkItem> Of(
        ShellState shell, WorkspaceEditing editing, IEnumerable<WorkspaceTabs> workspaces, Func<WorkspaceTabs, bool> isLost, Func<WorkspaceTab, bool>? closes = null)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(editing);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(isLost);
        return [.. workspaces
            .Select(w => closes is not null
                ? new LostWorkItem(w, ChangesIn(w, closes, isLost(w)), DraftsIn(shell, w, closes), Committing: false) { IsLost = isLost(w) }
                : isLost(w)
                ? new LostWorkItem(w, editing.SummaryOf(w), DraftsIn(shell, w, closes), editing.IsCommitting(w.WorkspaceId)) { IsLost = true }
                : new LostWorkItem(w, Nothing, DraftsIn(shell, w, closes), Committing: false))
            .Where(i => i.Summary.Pending > 0 || i.Summary.Flushed > 0 || i.Drafts > 0 || i.Committing)];
    }

    /// <param name="lost">What was written is gone with the transaction, too; otherwise it stays there.</param>
    private static EditSummary ChangesIn(WorkspaceTabs workspace, Func<WorkspaceTab, bool> closes, bool lost)
    {
        var changes = workspace.TableTabs.Where(t => closes(t)).Select(t => t.Changes).OfType<ChangeTracker>().ToList();
        return Nothing with { Pending = changes.Sum(c => c.PendingCount), Flushed = lost ? changes.Sum(c => c.FlushedCount) : 0 };
    }

    private static readonly EditSummary Nothing = new(0, 0, null, Array.Empty<WriteAction>());

    /// <summary>
    /// The workspace of a healthy connection holds changes to commit or discard, or work runs on its session – a statement, DDL
    /// (review 3.83.0 windows, A6: closing the window stopped the designer between two ALTER TABLE).
    /// </summary>
    public static bool IsUnfinished(WorkspaceEditing editing, WorkspaceTabs workspace)
    {
        ArgumentNullException.ThrowIfNull(editing);
        ArgumentNullException.ThrowIfNull(workspace);
        return editing.SummaryOf(workspace).HasWork || editing.WorksOn(workspace.WorkspaceId);
    }

    /// <summary>The tabs closing would ask about for a draft or a typed value (<see cref="CloseTabQuestion.For"/>).</summary>
    /// <param name="closes">Only these tabs close; null for all.</param>
    public static IReadOnlyList<WorkspaceTab> DraftsIn(ShellState shell, WorkspaceTabs workspace, Func<WorkspaceTab, bool>? closes = null)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(workspace);
        return [.. workspace.Tabs.Where(t => closes?.Invoke(t) != false && (IsDraft(t) || shell.HasTypedValues(t)))];
    }

    /// <summary>A table draft: also of a tab with pending changes, which closing names first.</summary>
    internal static bool IsDraft(WorkspaceTab tab) => tab is TableTab { Designer.Draft.HasChanges: true } or TableTab { IndexDraft.Columns.Count: > 0 } or NewTableTab { Designer.HasChanges: true };
}
