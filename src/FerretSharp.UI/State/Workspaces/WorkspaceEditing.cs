using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>Counts for the status bar of one workspace.</summary>
/// <param name="Transaction">The workspace session's transaction; null while the session is not open.</param>
/// <param name="Actions">Uncommitted writes – grid flushes and SQL/LINQ statements –, oldest first.</param>
public sealed record EditSummary(int Pending, int Flushed, TransactionInfo? Transaction, IReadOnlyList<WriteAction> Actions)
{
    /// <summary>Writes taken back that can be applied again (WP-30), the next one first.</summary>
    public IReadOnlyList<WriteAction> Undone { get; init; } = [];

    public bool HasWork => Pending > 0 || Flushed > 0 || Transaction?.Mode == TransactionMode.ReadWrite;

    /// <summary>The rows of <see cref="Pending"/> as they were, only in <see cref="WorkspaceEditing.SnapshotOf"/>.</summary>
    public IReadOnlyList<PendingRowState> PendingRows { get; init; } = [];

    /// <summary>How many of them each table tab holds, for the lists of the questions; also only in a snapshot.</summary>
    public IReadOnlyList<(string Table, int Rows)> PendingTabs { get; init; } = [];

    /// <summary>
    /// Nothing here is new to someone who was shown <paramref name="shown"/>: another window goes on working while a question
    /// is open, and its answer must neither commit nor discard that (code review R14, 1). Both are snapshots
    /// (<see cref="WorkspaceEditing.SnapshotOf"/>); without the rows, pending changes count as new.
    /// </summary>
    public bool IsCoveredBy(EditSummary? shown)
    {
        if (Pending != PendingRows.Count)
        {
            return false;
        }

        var rows = (shown?.PendingRows ?? []).ToDictionary(r => r.Id);
        return PendingRows.All(r => rows.TryGetValue(r.Id, out var then) && r.IsSameAs(then))
            && Actions.All(a => shown?.Actions.Any(s => s.Id == a.Id) == true);
    }

    public bool CanUndo => Actions.Count > 0;

    public bool CanRedo => Undone.Count > 0;
}

/// <summary>What became of a statement's write in the workspace's transaction (SQL editor, LINQ console).</summary>
public enum WriteFate
{
    /// <summary>Still uncommitted in the transaction.</summary>
    Open,

    /// <summary>Taken back with ↶; the transaction is still open.</summary>
    Undone,

    /// <summary>The transaction ended since: commit or rollback.</summary>
    Ended,
}

/// <summary>
/// One attempt to write a workspace's pending changes – a write, a commit or a redo – with everything its continuation needs
/// after a problem or a key question (review 3.76.0 structure, A2): the continuation lost one of them twice before (3.31.0
/// A14, R11 A9), while each was a parameter of its own.
/// </summary>
/// <param name="DuringCommit">Commit continues once the write went through.</param>
public sealed record WriteAttempt(Guid WorkspaceId, bool DuringCommit)
{
    /// <summary>The grid write a redo applies again: the continuation is that redo, not a write of everything pending.</summary>
    public Guid? RedoOf { get; init; }

    /// <summary>The writes the commit's confirmation listed: the commit continues with them (R11 A9), not unchecked.</summary>
    public IReadOnlyList<WriteAction>? Shown { get; init; }

    /// <summary>
    /// The pending rows that confirmation listed: what came since – a tab in a window of its own goes on while the write problem or
    /// the key question is open – is not committed with them.
    /// </summary>
    public IReadOnlyList<PendingRowState>? ShownRows { get; init; }

    public static WriteAttempt Write(Guid workspaceId) => new(workspaceId, DuringCommit: false);

    /// <summary>The user agreed to drop what a form cannot take: also when the commit goes on.</summary>
    public bool FormsDropped { get; init; }

    public static WriteAttempt Commit(Guid workspaceId, IReadOnlyList<WriteAction>? shown, IReadOnlyList<PendingRowState>? shownRows, bool formsDropped) =>
        new(workspaceId, DuringCommit: true) { Shown = shown, ShownRows = shownRows, FormsDropped = formsDropped };

    public static WriteAttempt Redo(Guid workspaceId, Guid redoOf) => new(workspaceId, DuringCommit: false) { RedoOf = redoOf };
}

/// <summary>
/// What stopped a write until the user decides: a write problem or a question about changed keys. One per workspace – the
/// dialog shows the oldest of all workspaces, the others wait behind it.
/// </summary>
public abstract record WriteHalt(WriteAttempt Attempt, TableTab Tab)
{
    public Guid WorkspaceId => Attempt.WorkspaceId;

    /// <summary>Commit continues once the user lets the write go on.</summary>
    public bool DuringCommit => Attempt.DuringCommit;
}

/// <summary>A write stopped; shown as a dialog until the user decides.</summary>
/// <param name="Holders">Sessions locking the table (lock conflict); null if unknown (no rights on the V$ views).</param>
public sealed record FlushProblem(WriteAttempt Attempt, TableTab Tab, FlushException Error, IReadOnlyList<LockHolder>? Holders) : WriteHalt(Attempt, Tab);

/// <summary>What runs on a workspace's session, for <see cref="WorkspaceEditing.TryBegin"/>.</summary>
public enum WorkKind
{
    /// <summary>A grid write, commit, rollback, undo, redo or copy.</summary>
    Write,

    /// <summary>A writing statement of the SQL editor or the LINQ console, or a PL/SQL block.</summary>
    Statement,

    /// <summary>DDL through the schema path (review 3.76.0 structure, B13: it counted nowhere).</summary>
    Ddl,

    /// <summary>Locking or unlocking the workspace: counts, so one that hangs offers to give up the session (review 3.83.0, A5).</summary>
    Lock,
}

/// <summary>
/// The writing state of one workspace's session (review 3.76.0 structure, A7): what runs and what the user decided for the
/// current attempt. Giving up the session replaces the object – a run that started before sees it is stale by identity
/// (before: an epoch counter, read at nine places).
/// </summary>
internal sealed class WorkspaceWrites
{
    public List<WriteRun> Running { get; } = [];

    /// <summary>Rows the user chose to overwrite despite a concurrency conflict.</summary>
    public HashSet<Guid> Overwrite { get; } = [];

    /// <summary>The rows whose changed key the user chose to write anyway, with the values confirmed.</summary>
    public Dictionary<Guid, IReadOnlyDictionary<int, object?>> KeysConfirmed { get; } = [];
}

/// <summary>
/// One piece of work on a workspace's session, from <see cref="WorkspaceEditing.TryBegin"/> until disposed. Counts for the
/// busy and stuck checks and the leave dialog.
/// </summary>
public sealed class WriteRun : IDisposable
{
    private readonly WorkspaceEditing _editing;
    private int _ended;

    internal WriteRun(WorkspaceEditing editing, Guid workspaceId, WorkKind kind, WorkspaceWrites owner, DateTimeOffset started)
    {
        (_editing, WorkspaceId, Kind, Owner, Started) = (editing, workspaceId, kind, owner, started);
    }

    public Guid WorkspaceId { get; }

    public WorkKind Kind { get; }

    internal WorkspaceWrites Owner { get; }

    /// <summary>Since when it counts as running for the stuck check (<see cref="Budget"/> moves it).</summary>
    public DateTimeOffset Started { get; private set; }

    /// <summary>
    /// The session was given up since the run began (R11 A13): what it ends with – written, committed, a problem, decisions
    /// cleared – belongs to the old session and no longer applies.
    /// </summary>
    public bool Stale => !_editing.IsCurrent(this);

    /// <summary>
    /// The run takes longer on purpose (counting the rows behind changed keys): it may take <paramref name="budget"/> without
    /// counting as stuck, but no longer (review of `small-pk-edit`, 4 and 12). <see cref="TimeSpan.Zero"/> starts its stuck clock anew.
    /// </summary>
    public void Budget(TimeSpan budget) => Started = _editing.Moved(budget);

    /// <summary>
    /// The run is ending the transaction right now (WP-101): giving up the session during a commit leaves open whether it
    /// arrived, during a rollback it loses nothing the rollback would not have discarded – the question before it says so, and
    /// after it the app discards what the rollback would have (review WP-101, 5).
    /// </summary>
    public TransactionEnding Ending { get; internal set; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            _editing.End(this);
        }
    }
}

/// <summary>What a write run is doing to its transaction (<see cref="WriteRun.Ending"/>).</summary>
public enum TransactionEnding
{
    /// <summary>Writing, or nothing that ends the transaction.</summary>
    None,

    Commit,

    /// <summary>"Rollback": discards written and pending changes.</summary>
    Rollback,

    /// <summary>The rollback before DDL: grid writes become pending again, pending edits stay – as after giving up the session.</summary>
    RollbackBeforeDdl,
}

public enum ProblemChoice
{
    /// <summary>Try again (lock conflict: the other session may be done).</summary>
    Retry,

    /// <summary>Concurrency conflict: write anyway.</summary>
    Overwrite,

    /// <summary>Drop the pending change of the affected row and write the rest.</summary>
    Discard,

    Cancel,
}

/// <summary>
/// Writing for the open workspaces (v2, WP-09): the transaction belongs to the workspace's session, the changes to
/// its tabs. Ctrl+S writes the pending changes of all tabs (one savepoint per tab), commit writes what is pending
/// and commits, rollback discards everything, undo takes back writes – of the grid or a statement, since they
/// share the transaction (<see cref="IDataEditor.Actions"/>) – up to a chosen one, and redo applies them again (WP-30).
/// Owned by the shell.
/// </summary>
/// <param name="window">
/// The window this editing serves (WP-112): its dialog shows the halts of its own connections only. Null: all (tests of
/// the editing alone).
/// </param>
public sealed partial class WorkspaceEditing(
    ShellState shell,
    ConnectionHub hub,
    AppSettingsService settings,
    ILogger<WorkspaceEditing> logger,
    TimeProvider? time = null,
    ShellWindow? window = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The connection a workspace belongs to (WP-24: several can be open; a background one may still finish a write).</summary>
    private ConnectionScope ScopeOf(Guid workspaceId) => hub.ScopeOfWorkspace(workspaceId);

    private WorkspaceManager WorkspacesOf(Guid workspaceId) => ScopeOf(workspaceId).Workspaces;

    /// <summary>
    /// Per workspace: the grid writes with what to restore, those taken back, and the tabs statements ran in (R4b). For the
    /// whole app like everything per workspace here (<see cref="AppWork"/>, WP-112): it goes along when a connection moves.
    /// </summary>
    public GridWriteHistory History => shell.Work.History;

    /// <summary>
    /// Per workspace what runs on its session and what the user decided. Giving up the session (<see cref="SessionReset"/>)
    /// replaces the entry: work that hangs on a silent VPN no longer holds the workspace, and ends without touching the state
    /// of the new session.
    /// </summary>
    private Dictionary<Guid, WorkspaceWrites> _writes => shell.Work.Writes;

    private WorkspaceWrites WritesOf(Guid workspaceId) => _writes.TryGetValue(workspaceId, out var writes) ? writes : _writes[workspaceId] = new();

    private IEnumerable<WriteRun> RunningOn(Guid workspaceId) => _writes.TryGetValue(workspaceId, out var writes) ? writes.Running : [];

    internal bool IsCurrent(WriteRun run) => _writes.TryGetValue(run.WorkspaceId, out var writes) && ReferenceEquals(writes, run.Owner);

    internal DateTimeOffset Moved(TimeSpan budget)
    {
        shell.NotifyChanged();
        return _time.GetUtcNow() + budget;
    }

    /// <summary>
    /// Starts work on the workspace's session, or says why not – the one place that decides what may run beside what
    /// (review 3.76.0 structure, A7):
    /// <list type="bullet">
    /// <item>A write or DDL running refuses everything (review 3.40.0, A1: a statement would wait for the editor and land in the
    /// commit unseen).</item>
    /// <item>DDL waits for no statement: it would commit it (WP-22).</item>
    /// <item>Locking and unlocking wait for reads and refuse a transaction that writes themselves.</item>
    /// <item>An export reading through the session refuses everything (review 3.44.0, A2).</item>
    /// <item>Commit and rollback refuse a running statement themselves (<see cref="RefuseWhileStatementRuns"/>); Ctrl+S writes beside it.</item>
    /// </list>
    /// </summary>
    public (WriteRun? Run, string? Refused) TryBegin(Guid workspaceId, WorkKind kind)
    {
        var running = RunningOn(workspaceId).ToList();
        var refused = running.Any(r => r.Kind != WorkKind.Statement) ? DataText.WorkspaceWriting
            : kind == WorkKind.Ddl && running.Count > 0 ? GridText.Editing_StatementRunning
            : kind == WorkKind.Lock ? null
            : RefusedByExport(workspaceId);
        if (refused is not null)
        {
            return (null, refused);
        }

        var writes = WritesOf(workspaceId);
        var run = new WriteRun(this, workspaceId, kind, writes, _time.GetUtcNow());
        writes.Running.Add(run);
        shell.NotifyChanged();
        shell.Work.NotifyChanged(shell);
        return (run, null);
    }

    internal void End(WriteRun run)
    {
        run.Owner.Running.Remove(run);
        shell.NotifyChanged();
        shell.Work.NotifyChanged(shell);
    }

    /// <summary>
    /// A write, commit, rollback or DDL of this workspace is running. Per workspace (WP-24): a slow commit on one connection
    /// must not silently swallow Ctrl+S in another.
    /// </summary>
    public bool IsBusy(Guid workspaceId) => RunningOn(workspaceId).Any(w => w.Kind != WorkKind.Statement);

    private Dictionary<Guid, WriteGate> _gates => shell.Work.Gates;

    /// <summary>
    /// The gate of the workspace's trackers (review 3.76.0 structure, A6): held while a write, commit, rollback, undo, redo or
    /// copy runs – the tracker refuses edits of the user meanwhile – and while the workspace is locked: an edit then would be
    /// pending where nothing can be written (deep review 3.84.0 write path, A17). Not for statements and DDL, which leave the
    /// tabs' changes alone. Ends with the run, also when the session is given up.
    /// </summary>
    public WriteGate GateOf(Guid workspaceId) => _gates.TryGetValue(workspaceId, out var gate) ? gate
        : _gates[workspaceId] = new WriteGate(() => RunningOn(workspaceId).Any(w => w.Kind is WorkKind.Write or WorkKind.Lock));

    /// <summary>
    /// A write, commit, rollback or writing statement holds the workspace's session: the leave dialog waits for it or offers
    /// to give up the session (review 3.44.0, A1 – a statement whose tab was closed counted nowhere).
    /// </summary>
    public bool HoldsSession(Guid workspaceId) => RunningOn(workspaceId).Any();

    /// <summary>
    /// Work runs that leaving the workspace would stop: like <see cref="HoldsSession"/>, but not locking or unlocking, which lose nothing.
    /// </summary>
    public bool WorksOn(Guid workspaceId) => RunningOn(workspaceId).Any(r => r.Kind != WorkKind.Lock);

    /// <summary>When the oldest work running on the workspace's session started; null if none runs.</summary>
    public DateTimeOffset? BusySince(Guid workspaceId) => RunningOn(workspaceId).Select(w => (DateTimeOffset?)w.Started).Min();

    /// <summary>
    /// Work on the session has run for <see cref="SessionWaits.StuckAfter"/> (review 3.40.0, A2; statements since 3.44.0, A1): over a silent
    /// VPN it may never return – no command timeout ends it –, so the status bar and the leave dialog offer to give up the session.
    /// </summary>
    public bool IsStuck(Guid workspaceId) => StuckIn(workspaceId) <= TimeSpan.Zero;

    /// <summary>A commit of the workspace is on its way to the database (WP-101: giving up the session leaves open whether it arrived).</summary>
    public bool IsCommitting(Guid workspaceId) => RunningOn(workspaceId).Any(r => r.Ending == TransactionEnding.Commit);

    /// <summary>
    /// What runs on the workspace's session is a rollback and nothing else (WP-101): giving up the session discards what the
    /// rollback would have – no question before it (after it <see cref="SessionReset"/> discards the same, review WP-101, 5).
    /// </summary>
    public bool OnlyRollingBack(Guid workspaceId) =>
        RunningOn(workspaceId).ToList() is { Count: > 0 } runs && runs.All(r => r.Ending is TransactionEnding.Rollback or TransactionEnding.RollbackBeforeDdl);

    /// <summary>
    /// Only a rollback runs, and one of them is "Rollback", which discards pending changes too: giving up the session must
    /// discard them as well – the rollback itself ends as cancelled on the closed session and does nothing more (review
    /// WP-101, 5: the changes stood pending again, the next commit would have written them).
    /// </summary>
    public bool RollingBackAll(Guid workspaceId) =>
        OnlyRollingBack(workspaceId) && RunningOn(workspaceId).Any(r => r.Ending == TransactionEnding.Rollback);

    /// <summary>How long until the running work counts as stuck (zero or less: it is); null if nothing runs.</summary>
    /// <remarks>
    /// Also a cancelled call of any kind the database does not answer (a count, a LOB, a grid block – review 3.83.0, A5): what is
    /// cancelled behind it ends at once and never showed a way out.
    /// </remarks>
    public TimeSpan? StuckIn(Guid workspaceId)
    {
        var running = BusySince(workspaceId) + SessionWaits.StuckAfter;
        var cancelled = WorkspacesOf(workspaceId).CancelUnansweredSince(workspaceId) + SessionWaits.CancelGrace;
        return (running < cancelled || cancelled is null ? running : cancelled) - _time.GetUtcNow();
    }

    /// <summary>
    /// A cancelled call holds the workspace's session past its grace: nothing answers there any more. Not <see cref="IsStuck"/>,
    /// which work takes that merely runs long – a healthy CREATE INDEX of a minute (code review R13, 1).
    /// </summary>
    public bool IsSilent(Guid workspaceId) =>
        WorkspacesOf(workspaceId).CancelUnansweredSince(workspaceId) + SessionWaits.CancelGrace <= _time.GetUtcNow();

    /// <summary>Locking or unlocking has run for <see cref="SessionWaits.StuckAfter"/>: it hangs, or waits behind a long read.</summary>
    public bool IsLockingLong(Guid workspaceId) =>
        RunningOn(workspaceId).Any(r => r.Kind == WorkKind.Lock && r.Started + SessionWaits.StuckAfter <= _time.GetUtcNow());

    /// <summary>
    /// A writing statement of this workspace is running (review 3.40.0, A1): it holds the editor and is not in its log yet –
    /// a commit would wait for it and commit it unseen, a rollback take it back unseen. Both are refused meanwhile.
    /// </summary>
    public bool IsStatementRunning(Guid workspaceId) => RunningOn(workspaceId).Any(w => w.Kind == WorkKind.Statement);

    /// <summary>
    /// An export of all rows reads through the workspace's session (review 3.44.0, A2): a write would wait for it without a
    /// word, and after a few seconds look like a hanging connection – giving up the session would cancel the export and roll
    /// the transaction back. Says so instead; null if no export reads there.
    /// </summary>
    public string? RefusedByExport(Guid workspaceId) =>
        shell.BackgroundReads.ReadingIn(workspaceId) is { } export ? TextFormat.Format(GridText.Editing_ExportReading, export.Label) : null;

    private void RefuseWhileStatementRuns(WorkspaceTabs workspace)
    {
        if (IsStatementRunning(workspace.WorkspaceId))
        {
            throw new RefusedException(GridText.Editing_StatementRunning);
        }
    }

    /// <summary>
    /// Per workspace what stopped its write, oldest first (R11 A13): one for all let a problem of another workspace replace the
    /// one waiting, and that commit never went on. One slot for problems and key questions (review 3.76.0 structure, A2): a
    /// workspace waits for one answer at a time, and the dialog shows one at a time.
    /// </summary>
    private List<WriteHalt> _halts => shell.Work.Halts;

    /// <summary>
    /// What the dialog shows: the oldest halt of the workspaces of this window's connections (WP-112); the others wait behind
    /// it. A halt whose connection is no longer open shows in every window, so it is never left unanswered.
    /// </summary>
    public WriteHalt? Halt
    {
        get
        {
            lock (_halts)
            {
                return _halts.FirstOrDefault(h => window is null || hub.OwnerOf(h.WorkspaceId) is not { } scope || window.Owns(scope));
            }
        }
    }

    /// <summary>Something stopped a write of this workspace and waits for an answer (in any window).</summary>
    public bool HasHalt(Guid workspaceId)
    {
        lock (_halts)
        {
            return _halts.Any(h => h.WorkspaceId == workspaceId);
        }
    }

    /// <summary>The write problem the dialog shows; null while there is none or a key question comes first.</summary>
    public FlushProblem? Problem => Halt as FlushProblem;

    private void SetHalt(WriteHalt halt)
    {
        lock (_halts)
        {
            _halts.RemoveAll(h => h.WorkspaceId == halt.WorkspaceId);
            _halts.Add(halt);
        }
    }

    /// <summary>Takes <paramref name="halt"/> out of the slot; false if it is no longer there (answered twice, or forgotten).</summary>
    private bool TakeHalt(WriteHalt halt)
    {
        lock (_halts)
        {
            return _halts.Remove(halt);
        }
    }

    private void DropHalts(Guid workspaceId)
    {
        lock (_halts)
        {
            _halts.RemoveAll(h => h.WorkspaceId == workspaceId);
        }
    }

    public static IEnumerable<ChangeTracker> Trackers(WorkspaceTabs workspace) =>
        workspace.TableTabs.Select(t => t.Changes).OfType<ChangeTracker>();

    /// <summary>The summary with the pending rows themselves: what a question shows, to compare once it is answered.</summary>
    public EditSummary SnapshotOf(WorkspaceTabs workspace) =>
        SummaryOf(workspace) with
        {
            PendingRows = [.. Trackers(workspace).SelectMany(t => t.PendingRows())],
            PendingTabs = [.. workspace.TableTabs.Where(t => t.Changes?.PendingCount > 0).Select(t => (t.Table.DisplayName, t.Changes!.PendingCount))],
        };

    public EditSummary SummaryOf(WorkspaceTabs workspace) => new(
        Trackers(workspace).Sum(t => t.PendingCount),
        Trackers(workspace).Sum(t => t.FlushedCount),
        hub.ScopeOf(workspace).Workspaces.TransactionOf(workspace.WorkspaceId),
        hub.ScopeOf(workspace).Workspaces.ActionsOf(workspace.WorkspaceId))
    {
        Undone = hub.ScopeOf(workspace).Workspaces.UndoneOf(workspace.WorkspaceId),
    };

    /// <summary>
    /// What became of a statement's write (<paramref name="action"/>, run in the transaction that began at
    /// <paramref name="transactionStart"/>). A redo of it counts as the write itself (<see cref="WriteAction.Origin"/>).
    /// </summary>
    public static WriteFate FateOf(WorkspaceManager workspaces, Guid workspaceId, Guid action, DateTimeOffset? transactionStart)
    {
        if (workspaces.ActionsOf(workspaceId).Any(a => a.Origin == action))
        {
            return WriteFate.Open;
        }

        return workspaces.TransactionOf(workspaceId) is { Mode: TransactionMode.ReadWrite, StartedAt: var started } && started == transactionStart
            ? WriteFate.Undone
            : WriteFate.Ended;
    }

    /// <summary>Workspaces with uncommitted work, of all open connections (quitting asks for all).</summary>
    public IReadOnlyList<WorkspaceTabs> WithWork() => shell.AllWorkspaces.Where(w => SummaryOf(w).HasWork).ToList();

    /// <summary>
    /// Writes the pending changes of all tabs; false if a problem stopped it (see <see cref="Problem"/>). Not while such a question waits
    /// for its answer: a window of a tab of its own is not covered by it, and its write took the place of the commit that waited
    /// (deep review 3.84.0 write path, A21).
    /// </summary>
    public Task<bool> FlushAsync(WorkspaceTabs workspace)
    {
        if (HasHalt(workspace.WorkspaceId))
        {
            shell.Notify(GridText.Editing_AnswerFirst, level: NoticeLevel.Warning, on: shell.SourceOf(workspace.WorkspaceId));
            return Task.FromResult(false);
        }

        return StoppedByForm(workspace) ? Task.FromResult(false) : RunAsync(workspace, async run =>
            await EditorAsync(run, CancellationToken.None) is { } editor && await FlushCoreAsync(workspace, editor, WriteAttempt.Write(workspace.WorkspaceId), run));
    }

    /// <summary>
    /// The editor of the run's workspace; null if the session was given up while this one was still opening: the run would go on in the new
    /// session, whose writes are none of its own (deep review 3.84.0 write path, A9).
    /// </summary>
    private async Task<IDataEditor?> EditorAsync(WriteRun run, CancellationToken cancellationToken)
    {
        var editor = await WorkspacesOf(run.WorkspaceId).GetEditorAsync(run.WorkspaceId, cancellationToken);
        return run.Stale ? null : editor;
    }

    /// <summary>Writes what is pending, then commits; false if a write problem stopped it.</summary>
    /// <param name="shown">
    /// The writes a confirmation listed (Prod, WP-30): refused if another one was written meanwhile – a statement of another
    /// tab finishing after the dialog opened would be committed unseen (R4a).
    /// </param>
    /// <param name="formsDropped">
    /// The user agreed to drop what a form cannot take (leaving, <see cref="LostWork"/>): its valid values are written all the
    /// same, an invalid one no longer stops the commit.
    /// </param>
    /// <param name="shownRows">
    /// The pending rows it listed (<see cref="EditSummary.PendingRows"/>): with others the commit is refused, also when it goes on
    /// after a write problem.
    /// </param>
    public Task<bool> CommitAsync(WorkspaceTabs workspace, IReadOnlyList<WriteAction>? shown = null, bool formsDropped = false, IReadOnlyList<PendingRowState>? shownRows = null) =>
        StoppedByForm(workspace, formsDropped) || HasUnseenRows(workspace, shownRows) ? Task.FromResult(false) : RunAsync(workspace, async run =>
    {
        RefuseWhileStatementRuns(workspace);
        if (await EditorAsync(run, CancellationToken.None) is not { } editor)
        {
            return false;
        }

        if (shown is not null && editor.Actions.LastOrDefault(a => shown.All(s => s.Id != a.Id)) is { } unseen)
        {
            throw new RefusedException(TextFormat.Format(GridText.Editing_WrittenSinceConfirm, unseen.Display));
        }

        // Grid writes of a transaction that ended without commit (a rollback that failed with the connection): they are not
        // in the database – committing would say so otherwise (R4a). Also writes of tabs closed since (review 3.31.0, A28).
        if (editor.Transaction.Mode != TransactionMode.ReadWrite
            && (Trackers(workspace).Any(t => t.FlushedCount > 0) || History.HasWritten(workspace.WorkspaceId)))
        {
            EndedWithoutCommit(workspace);
            throw new RefusedException(GridText.Editing_TransactionGone);
        }

        if (!await FlushCoreAsync(workspace, editor, WriteAttempt.Commit(workspace.WorkspaceId, shown, shownRows, formsDropped), run))
        {
            return false;
        }

        if (editor.Transaction.Mode == TransactionMode.ReadWrite)
        {
            try
            {
                run.Ending = TransactionEnding.Commit;
                await editor.CommitAsync(CancellationToken.None);
            }
            catch (DatabaseException ex) when (editor.Transaction.Mode != TransactionMode.ReadWrite)
            {
                if (run.Stale)
                {
                    throw; // given up meanwhile: SessionReset did this, and what is there now is the new session's
                }

                // Oracle rolled the transaction back (ORA-02091, deferred constraint) or the session is gone: what was
                // written becomes pending again instead of vanishing from the grid.
                EndedWithoutCommit(workspace);
                if (ex is { IsConnectionLost: true, WasSent: true })
                {
                    // The connection broke while the COMMIT was on its way (review 3.40.0, A6): whether it arrived is not
                    // known. Writing the changes again unchecked could insert rows twice – so say so, not "rolled back".
                    throw new DatabaseException(GridText.Editing_CommitOutcomeUnknown, ex.ErrorCode, ex);
                }

                throw;
            }

            if (run.Stale)
            {
                // The session was given up while the COMMIT hung, and it came back after all (review 3.76.0 structure, B11):
                // the changes are pending again (RestorePending) and in the database. Finish would also clear what was edited
                // since – say so instead, as an error that stays until read (R12 review, 3: a notice can go by unseen, and
                // writing the changes again would insert the rows twice).
                // A comparison of before takes the rows it brought back for missing: set back once more, they were there twice (R20).
                workspace.Tabs.OfType<DataDiffTab>().FirstOrDefault()?.ForgetAll();
                throw new DatabaseException(GridText.Editing_CommitAfterReset);
            }
        }

        Finish(workspace, committed: true);
        shell.Notify(GridText.Editing_Committed, on: shell.SourceOf(workspace.WorkspaceId));
        return true;
    });

    /// <summary>Discards everything: flushed changes (rollback) and pending ones.</summary>
    public Task<bool> RollbackAsync(WorkspaceTabs workspace) => RunAsync(workspace, async run =>
    {
        RefuseWhileStatementRuns(workspace);
        var rolledBack = false;
        if (WorkspacesOf(workspace.WorkspaceId).TransactionOf(workspace.WorkspaceId) is { Mode: TransactionMode.ReadWrite }
            && await EditorAsync(run, CancellationToken.None) is { } editor)
        {
            run.Ending = TransactionEnding.Rollback;
            await editor.RollbackAsync(CancellationToken.None);
            rolledBack = true;
        }

        if (run.Stale)
        {
            // The session was given up meanwhile: what is pending now belongs to the new one (B11) – say why it stays.
            shell.Notify(GridText.Editing_RollbackAfterReset, level: NoticeLevel.Warning, on: shell.SourceOf(workspace.WorkspaceId));
            return false;
        }

        // A statement may have changed rows of any table tab, also one without edits – whose empty tracker the grid dropped
        // while the rollback ran (E2E of WP-114: the tab kept the rolled back values). Undo of a statement does the same.
        Finish(workspace, reloadAll: rolledBack);
        shell.Notify(GridText.Editing_RolledBack, on: shell.SourceOf(workspace.WorkspaceId));
        return true;
    });

    /// <summary>
    /// Where a write came from (change overview): the table tab of a grid write, the SQL or LINQ tab of a statement; null
    /// if that tab is closed or unknown.
    /// </summary>
    public WorkspaceTab? SourceOf(WorkspaceTabs workspace, WriteAction action)
    {
        WorkspaceTab? tab = action.Kind == WriteActionKind.Grid
            ? History.Find(workspace.WorkspaceId, action.Id)?.Tab
            : History.StatementTab(workspace.WorkspaceId, action);
        return tab is not null && workspace.Tabs.Contains(tab) ? tab : null;
    }

    /// <summary>The tab and rows of a grid write, written or taken back; null if unknown.</summary>
    public GridWrite? GridWriteOf(Guid workspaceId, Guid actionId) => History.Find(workspaceId, actionId);

    /// <summary>The statements a write would run, with values (for "Show changes as SQL").</summary>
    public string DescribePending(WorkspaceTabs workspace)
    {
        var wait = settings.Current.LockWaitSeconds;
        var parts = new List<string>();
        foreach (var tab in workspace.TableTabs.Where(t => t.Changes?.PendingCount > 0))
        {
            parts.Add(SqlComment.Of($"{tab.Table.Owner}.{tab.Table.Name}", Environment.NewLine));
            parts.AddRange(DmlBuilder.Describe(tab.Changes!.Table, Ordered(tab).PendingOperations(), wait).Select(s => BindValues.Describe(s, mask: false) + ";"));
        }

        return parts.Count == 0 ? GridText.Editing_NoPending : string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>The user decided about <see cref="Problem"/>; writing (and committing) continues where useful.</summary>
    public async Task ResolveAsync(ProblemChoice choice)
    {
        if (Problem is not { } problem || !TakeHalt(problem))
        {
            return;
        }

        shell.NotifyChanged();
        if (shell.FindWorkspace(problem.WorkspaceId) is null || choice == ProblemChoice.Cancel)
        {
            // An "overwrite" chosen before belonged to this attempt: a later write checks the row again (review 3.31.0, A13).
            ClearDecisions(problem.WorkspaceId);
            return;
        }

        try
        {
            switch (choice)
            {
                case ProblemChoice.Overwrite:
                    Overwrites(problem.WorkspaceId).Add(problem.Error.Operation.Change.Id);
                    break;
                case ProblemChoice.Discard when problem.Error.Operation.Change is { IsNew: true, IsInserted: false } added:
                    problem.Tab.Changes?.Delete(added);
                    shell.RequestTabCommand(problem.Tab, TabCommand.Reload);
                    break;
                case ProblemChoice.Discard:
                    problem.Tab.Changes?.Revert(problem.Error.Operation.Change.Key);
                    shell.RequestTabCommand(problem.Tab, TabCommand.Reload);
                    break;
            }
        }
        catch (RefusedException ex)
        {
            // Another write of the workspace started meanwhile (review 3.76.0 structure, B12: "discard" checked nothing): the
            // change stays, and nothing goes on.
            ClearDecisions(problem.WorkspaceId);
            shell.Notify(ex.Message, on: shell.SourceOf(problem.WorkspaceId));
            return;
        }

        // A redo writes only its own changes (review 3.31.0, A14); discarded, there is nothing left to redo.
        if (choice != ProblemChoice.Discard || problem.Attempt.RedoOf is null)
        {
            await ContinueAsync(problem.Attempt);
        }
        else
        {
            ClearDecisions(problem.WorkspaceId); // "overwrite" chosen for another of its rows is over as well (code review R24, 2)
        }
    }

    /// <summary>
    /// The tab's tracker, told the table's foreign keys to itself: a row is written after the one it points to and deleted before it, as
    /// in a restore (deep review 3.84.0 write path, A29).
    /// </summary>
    private ChangeTracker Ordered(TableTab tab)
    {
        var tracker = tab.Changes!;
        if (ScopeOf(tab.WorkspaceId).Active.Schema is { } schema)
        {
            tracker.UseSelfReferences(schema.OutgoingOf(tracker.Table.Table.Ref));
        }

        return tracker;
    }

    /// <summary>
    /// Goes on with an attempt the user let continue: the redo it was, or the write or commit – the commit with the writes its
    /// confirmation listed. The one way back into writing after a halt (review 3.76.0 structure, A2).
    /// </summary>
    /// <remarks>
    /// Written, or stopped by anything but another question – a statement runs, an export reads, the database fails –, the attempt is over, and
    /// with it what the user decided for it. The one place that ends it: cleared at some of the ways out, "overwrite" stayed on the others,
    /// and a later write took the row unchecked (deep review 3.84.0 write path, A10).
    /// </remarks>
    private async Task ContinueAsync(WriteAttempt attempt)
    {
        if (shell.FindWorkspace(attempt.WorkspaceId) is not { } workspace)
        {
            return;
        }

        var writes = WritesOf(attempt.WorkspaceId); // of this session: given up meanwhile, the next one's decisions are none of this attempt's
        try
        {
            _ = attempt switch
            {
                { RedoOf: { } redo } => await RedoGridAsync(workspace, redo),
                { DuringCommit: true } => await CommitAsync(workspace, attempt.Shown, attempt.FormsDropped, attempt.ShownRows),
                _ => await FlushAsync(workspace),
            };
        }
        finally
        {
            if (!HasHalt(attempt.WorkspaceId))
            {
                Clear(writes);
            }
        }
    }

    /// <summary>
    /// Rolls back the workspace's transaction before DDL, which would commit it (WP-22). Statements are taken back with it,
    /// grid writes become pending again – as after a failed commit – and pending edits stay: DDL never commits them (R4a:
    /// "discard" used to clear every tab's edits, although no transaction held them).
    /// </summary>
    public Task<bool> RollbackTransactionAsync(WorkspaceTabs workspace) => RunAsync(workspace, async run =>
    {
        RefuseWhileStatementRuns(workspace);
        if (WorkspacesOf(workspace.WorkspaceId).TransactionOf(workspace.WorkspaceId) is { Mode: TransactionMode.ReadWrite })
        {
            if (await EditorAsync(run, CancellationToken.None) is not { } editor)
            {
                return false;
            }

            run.Ending = TransactionEnding.RollbackBeforeDdl;
            await editor.RollbackAsync(CancellationToken.None);
            if (run.Stale)
            {
                return false; // the session took the transaction with it, SessionReset did the rest
            }
        }

        EndedWithoutCommit(workspace);
        return true;
    });

    /// <summary>
    /// The workspace's session was given up (<see cref="WorkspaceLifecycle.ResetSessionAsync"/>) and its transaction with it:
    /// grid writes become pending again (as after a failed commit), every table tab reloads.
    /// </summary>
    /// <param name="discard">
    /// A "Rollback" hung (<see cref="RollingBackAll"/>): written and pending changes are discarded, as the rollback would have.
    /// </param>
    public void SessionReset(WorkspaceTabs workspace, bool discard = false)
    {
        // What hangs on the old session no longer holds the workspace (review 3.44.0, A1): commit and rollback work again, and
        // its runs see they are stale.
        _writes[workspace.WorkspaceId] = new();
        if (discard)
        {
            Finish(workspace, reloadAll: true);
            return;
        }

        EndedWithoutCommit(workspace);
    }

    /// <summary>
    /// The transaction ended without a commit – rolled back before DDL or by Oracle, or gone with its session: grid writes become pending
    /// again, nothing else of it is kept, and every table tab reads its rows anew – also one that shows only what a statement had changed
    /// (deep review 3.84.0 write path, A13: after a failed commit it kept those values).
    /// </summary>
    private void EndedWithoutCommit(WorkspaceTabs workspace)
    {
        RestorePending(workspace);
        Forget(workspace.WorkspaceId);
        foreach (var tracker in Trackers(workspace))
        {
            tracker.KeepAsUndone([]); // nothing can be redone: a new row written and marked deleted is gone for good (code review R24, 4)
        }

        shell.ReloadTableTabs(workspace.WorkspaceId);
    }

    /// <summary>
    /// A PL/SQL block ended the workspace's transaction through dynamic SQL (WP-94): its grid writes are committed or rolled
    /// back, nobody knows which. Unlike after a lost session they do not become pending again (writing them once more could
    /// insert rows twice), and a commit must not take them back either (review WP-94, 1): they are no longer tracked. Pending
    /// edits stay where the row was only updated. The table tabs reload with <see cref="StatementRunner.FinishAsync"/> after
    /// the run, which the caller always does – reloading here as well cost a round trip per tab (review WP-94, second pass C).
    /// </summary>
    public void TransactionEndedOutside(Guid workspaceId)
    {
        var dropped = 0;
        if (shell.FindWorkspace(workspaceId) is { } workspace)
        {
            foreach (var tab in workspace.TableTabs.Where(t => t.Changes is not null))
            {
                dropped += tab.Changes!.ForgetFlushed();
            }
        }

        Forget(workspaceId);
        if (dropped > 0)
        {
            shell.Notify(TextFormat.Plural(dropped, GridText.Editing_PendingDroppedWithTransactionOne, GridText.Editing_PendingDroppedWithTransactionOther),
                level: NoticeLevel.Warning, on: shell.SourceOf(workspaceId));
        }
    }

    /// <summary>The workspace's transaction ended, or the workspace or its connection closed: nothing of it is kept.</summary>
    public void Forget(Guid workspaceId)
    {
        History.Forget(workspaceId);
        if (_writes.TryGetValue(workspaceId, out var writes))
        {
            Clear(writes);
            if (writes.Running.Count == 0)
            {
                _writes.Remove(workspaceId); // a closed workspace leaves nothing behind
            }
        }

        DropHalts(workspaceId);
        _gates.Remove(workspaceId); // nor its gate (R12 review, 8): it holds nothing, one a tracker keeps still asks the runs
    }

    private async Task<bool> FlushCoreAsync(WorkspaceTabs workspace, IDataEditor editor, WriteAttempt attempt, WriteRun run)
    {
        var tabs = workspace.TableTabs.Where(t => t.Changes?.PendingCount > 0).ToList();
        if (tabs.Count == 0)
        {
            return true;
        }

        var options = new FlushOptions(settings.Current.LockWaitSeconds, Overwrites(workspace.WorkspaceId));

        // What this commit's flush writes was confirmed with the list (it was pending there): a problem at a later tab
        // continues with it, or the continued commit would count it as written since (code review R11 #2).
        var confirmed = attempt.Shown is null ? null : new List<WriteAction>(attempt.Shown);
        foreach (var tab in tabs)
        {
            if (!await FlushTabAsync(workspace, editor, tab, Ordered(tab).PendingOperations(), options, attempt, run, confirmed))
            {
                return false; // the problem dialog (or the key question) decides; "retry" keeps an "overwrite" chosen before
            }
        }

        return !run.Stale; // the session was given up meanwhile (R11 A13)
    }

    /// <summary>
    /// Writes operations of one tab; false if a problem stopped it (see <see cref="Problem"/>) or changed primary keys wait for
    /// the user (<see cref="KeyQuestion"/>).
    /// </summary>
    /// <param name="shown">A commit's: the writes its confirmation listed, and those this attempt wrote since.</param>
    private async Task<bool> FlushTabAsync(
        WorkspaceTabs workspace, IDataEditor editor, TableTab tab, IReadOnlyList<PendingOperation> operations, FlushOptions options, WriteAttempt attempt,
        WriteRun run, List<WriteAction>? shown = null)
    {
        var tracker = tab.Changes!;
        bool Stale() => run.Stale;
        WriteAttempt Halted() => shown is null ? attempt : attempt with { Shown = shown.ToList() };
        if (await KeyQuestionAsync(workspace, tab, operations, Halted(), run) is { } question)
        {
            if (!Stale())
            {
                SetHalt(question); // nothing of the tab written; the tab keeps showing its pending changes
            }

            return false;
        }

        if (Stale())
        {
            return false; // given up while the references were counted
        }

        try
        {
            var result = await editor.FlushAsync(tracker.Table, operations, options, CancellationToken.None);
            if (Stale())
            {
                // The session was given up while this write hung (R11 A13): its transaction is gone, the changes are pending
                // again (RestorePending). Marked as written, a commit on the new session would say "committed" without them.
                return false;
            }

            var batch = tracker.MarkFlushed(operations, result.NewKeys, result.Stored);
            if (operations.Any(o => o.Kind == OperationKind.Insert))
            {
                // Rows still waiting for "Load": the reload after this write reads them, or an inserted row – no longer a new
                // one – left the grid. Not at "+ Row": removed again unwritten, the tab still waits (code review).
                tab.RowsDeferred = false;
            }

            if (result.Action is { } action)
            {
                History.Written(workspace.WorkspaceId, action.Id, tab, batch);
                KeepRedoable(workspace.WorkspaceId);
                shown?.Add(action);
            }

            ReloadOthersOf(workspace, [tab]);
            return true;
        }
        catch (FlushException ex)
        {
            if (Stale())
            {
                return false; // a problem of the old session: nothing to decide on the new one
            }

            IReadOnlyList<LockHolder>? holders = null;
            if (ex is LockConflictException && ScopeOf(workspace.WorkspaceId).Active.Schema is { } schema)
            {
                // On the explorer session, which may be busy reading: who it is, is worth a moment, not the write (deep review 3.84.0
                // write path, A20: after 5 s the workspace counted as hanging).
                holders = await TryAsync(() => TimedQuery.RunAsync(ct => schema.GetLockHoldersAsync(tracker.Table.Table.Ref, ct), LockHolderLimit, CancellationToken.None, _time));
                if (Stale())
                {
                    return false;
                }

                // The waiting session holds a lock on the table itself once it wrote there before (review 3.40.0, A20): it was
                // listed as "your workspace" – the one that waits. Only the others hold it up.
                var own = WorkspacesOf(workspace.WorkspaceId).SessionTagOf(workspace.WorkspaceId);
                holders = holders?.Where(h => own is null || h.ClientInfo != own).ToList();
            }

            SetHalt(new FlushProblem(Halted(), tab, ex, holders));
            return false;
        }
        finally
        {
            shell.RequestTabCommand(tab, TabCommand.Reload);
        }
    }

    /// <summary>How long the question who holds a lock may take.</summary>
    internal static readonly TimeSpan LockHolderLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The other tabs of the tables of <paramref name="tabs"/> read their rows anew: they show what the transaction held before – a tab
    /// opened again after the one that wrote was closed (deep review 3.84.0 write path, A14).
    /// </summary>
    private void ReloadOthersOf(WorkspaceTabs workspace, IReadOnlyCollection<TableTab> tabs)
    {
        var tables = tabs.Select(t => t.Table.Ref).ToHashSet();
        shell.ReloadTableTabs(workspace.WorkspaceId, except: workspace.TableTabs.Where(t => tabs.Contains(t) || !tables.Contains(t.Table.Ref)).ToHashSet());
    }

    /// <summary>A form holds a typed value that cannot be taken (WP-21): nothing is written, the field shows why.</summary>
    internal bool StoppedByForm(WorkspaceTabs workspace, bool dropped = false)
    {
        if (shell.PrepareWrite(workspace.WorkspaceId) is not { } reason || dropped)
        {
            return false;
        }

        shell.Notify(reason, on: shell.SourceOf(workspace.WorkspaceId), masked: ShellText.Notices_ValueRefused);
        return true;
    }

    /// <summary>Rows are pending that the commit's confirmation did not show: nothing is committed, the user is told to look again.</summary>
    private bool HasUnseenRows(WorkspaceTabs workspace, IReadOnlyList<PendingRowState>? shownRows)
    {
        if (shownRows is null || (SnapshotOf(workspace) with { Actions = [] }) is var now && now.IsCoveredBy(now with { PendingRows = shownRows }))
        {
            return false;
        }

        shell.Notify(GridText.Editing_PendingSinceConfirm, level: NoticeLevel.Warning, on: shell.SourceOf(workspace.WorkspaceId));
        return true;
    }

    /// <summary>The transaction ended without commit: every write is taken back, newest first, like undo.</summary>
    private void RestorePending(WorkspaceTabs workspace)
    {
        var closed = new List<string>();
        foreach (var write in History.TakeAll(workspace.WorkspaceId))
        {
            write.Tab.Changes?.UndoFlush(write.Batch);
            shell.RequestTabCommand(write.Tab, TabCommand.Reload);
            if (!workspace.TableTabs.Contains(write.Tab) && !closed.Contains(write.Tab.Table.DisplayName))
            {
                closed.Add(write.Tab.Table.DisplayName);
            }
        }

        if (closed.Count > 0)
        {
            // Pending again on the tracker of a closed tab: nobody sees them, and they are not in the database (R11 A15, as
            // undo says it).
            shell.Notify(TextFormat.Format(GridText.Editing_RestoredTabClosed, string.Join(", ", closed)), level: NoticeLevel.Warning, on: shell.SourceOf(workspace.WorkspaceId));
        }
    }

    /// <summary>
    /// After commit or rollback: clears the trackers and reloads their tabs; <paramref name="reloadAll"/> (a rollback in the
    /// database) every other table tab of the workspace as well, each once.
    /// </summary>
    private void Finish(WorkspaceTabs workspace, bool reloadAll = false, bool committed = false)
    {
        if (!committed)
        {
            History.RolledBack(workspace.WorkspaceId);
        }

        var reloaded = new HashSet<TableTab>();
        foreach (var tab in workspace.TableTabs.Where(t => t.Changes is not null))
        {
            if (committed)
            {
                tab.NoteCommitting();
            }

            tab.Changes!.Clear(rolledBack: !committed);
            reloaded.Add(tab);
            // Written with the commit, a value no longer holds the tab: else the grid read with the old structure once more. A rollback
            // takes none over – one still in the form or the LOB editor stays, and the tab waits on.
            tab.StructureHeld = tab.StructureHeld && shell.HasTypedValues(tab);
            if (!tab.DropStaleStructure()) // DDL changed the table while the changes held the old structure: the grid rebuilds
            {
                shell.RequestTabCommand(tab, TabCommand.Reload);
            }
        }

        if (reloadAll)
        {
            shell.ReloadTableTabs(workspace.WorkspaceId, except: reloaded);
        }

        Forget(workspace.WorkspaceId);
    }

    /// <param name="mask">The write carries values of a connection that masks them (<see cref="CopyWrite.MasksValues"/>).</param>
    private async Task<bool> RunAsync(WorkspaceTabs workspace, Func<WriteRun, Task<bool>> action, bool mask = false)
    {
        var (begun, refused) = TryBegin(workspace.WorkspaceId, WorkKind.Write);
        if (begun is not { } run)
        {
            // Say so (review 3.31.0, A27): "Commit" in the leave dialog closed it without a word while a write hung on the VPN.
            shell.Notify(refused!, on: shell.SourceOf(workspace.WorkspaceId));
            return false;
        }

        using (run)
        {
            var result = await shell.CallDbAsync(logger, ScopeOf(workspace.WorkspaceId).Active, () => action(run), mask);
            return shell.ShowFailure(result) && result.Value;
        }
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T?>> action) where T : class
    {
        try
        {
            return await action();
        }
        catch (DatabaseException)
        {
            return null;
        }
    }

    private HashSet<Guid> Overwrites(Guid workspaceId) => WritesOf(workspaceId).Overwrite;
}
