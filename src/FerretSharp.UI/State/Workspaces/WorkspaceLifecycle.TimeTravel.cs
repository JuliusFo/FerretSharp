using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

// Points in the past (WP-78, ADR 0048): a time chosen for a time travel tab or a data diff turned into an SCN on the read
// session, the check that a saved point still belongs to the database, and setting rows of a diff back as pending changes.
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// How long a lookup of a point may take on the read session. Past it, the read session is given up (nothing of a workspace
    /// is lost) and a new try opens a new one: without a limit, a silent VPN held the time dialog and every later read behind
    /// it (review 3.70.0, A1).
    /// </summary>
    internal static readonly TimeSpan PointLimit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The SCN of now (exactly where <c>V$DATABASE</c> may be read) or of <paramref name="at"/>, with the database it belongs to;
    /// null after a failure, shown already (a time too far back explained).
    /// </summary>
    private async Task<DatabasePoint?> PointAsync(ActiveConnection active, DateTimeOffset? at)
    {
        TimeSpan back = default;
        if (at is { } chosen)
        {
            (back, var error) = TimePoints.Back(chosen, _time.GetLocalNow());
            if (error is not null)
            {
                shell.Notify(error, on: NoticeSource.Of(active));
                return null;
            }
        }

        if (await LimitedAsync(active, token => at is null
                ? active.Reads.CurrentPointAsync(token)
                : active.Reads.ReadAsync((data, ct) => data.PointBackAsync(back, ct), token)) is not { } read)
        {
            shell.Notify(TextFormat.Format(ShellText.Lifecycle_PointTimedOut, (int)PointLimit.TotalSeconds), level: NoticeLevel.Error, on: NoticeSource.Of(active));
            return null;
        }

        if (read.Error is { } failure && !read.IsRefusal && at is { } time && DataDiffErrors.ExplainPoint(failure, time) is { } why)
        {
            shell.Notify(why, on: NoticeSource.Of(active), error: failure);
            return null;
        }

        return shell.ShowFailure(read) ? read.Value : null;
    }

    /// <summary>
    /// A lookup on the read session within <see cref="PointLimit"/>; null past it. One that hangs gives the session up itself
    /// (<see cref="ReadSession"/>); one that only waited behind an export left it alone (review 3.83.0, A19: the export was
    /// cancelled with the session).
    /// </summary>
    private async Task<DbResult<DatabasePoint>?> LimitedAsync(ActiveConnection active, Func<CancellationToken, Task<DatabasePoint>> lookup)
    {
        using var limit = new CancellationTokenSource(PointLimit, _time);
        var read = await shell.RunDbAsync(logger, active, () => lookup(limit.Token), limit.Token);
        return read.Cancelled && limit.IsCancellationRequested ? null : read;
    }

    /// <summary>
    /// How far back the undo reaches about (<c>V$UNDOSTAT</c>, WP-78) for the time dialog's hint; null without the right, a value
    /// or a connection – the hint is then left out, nothing is reported.
    /// </summary>
    public async Task<TimeSpan?> UndoReachAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var active = ScopeOf(workspaceId).Active;
        var read = await shell.RunDbAsync(logger, active, () => active.Reads.ReadAsync((data, ct) => data.UndoReachAsync(ct), cancellationToken), cancellationToken);
        return read.Value;
    }

    /// <summary>
    /// The start point of the workspace's diff still belongs to the database the connection reaches; if not, it is dropped with
    /// a notice and false comes back. A failed read counts as belonging: the comparison names its own error then.
    /// </summary>
    private async Task<bool> StillBelongsAsync(Guid workspaceId, ActiveConnection active, DataDiffState state, CancellationToken token)
    {
        var now = await shell.RunDbAsync(logger, active, () => active.Reads.CurrentPointAsync(token), token);
        if (now.Value is not { } point || TimePoints.Mismatch(state.Scn, state.Database, point) is not { } why)
        {
            return !now.Cancelled;
        }

        DiscardDataDiff(workspaceId);
        shell.Notify(why, level: NoticeLevel.Warning, on: shell.SourceOf(workspaceId));
        return false;
    }

    /// <summary>
    /// "Zeitreise …" of a table tab: the table as it was at <paramref name="at"/> in a new tab after it, read only, with the
    /// tab's filters and sort order.
    /// </summary>
    public async Task TimeTravelAsync(TableTab source, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(source);
        // As they were when the user asked: a SQL condition applied while the point is looked up has no rows to take along, the new
        // tab showed the whole table (deep review 3.83.0 read path, A26).
        var (filters, sorts) = (source.ReadFilter.Conditions, source.Sorts);
        if (await PointAsync(ScopeOf(source.WorkspaceId).Active, at) is not { } point)
        {
            return;
        }

        shell.OpenTimeTravel(source.WorkspaceId, source.Table, filters, sorts, new TimeTravelState(point.Scn, at, point.Database));
    }

    /// <summary>"Stand zum Startpunkt öffnen" of the diff tab: the table of a diff entry as it was at the start point, with its filter.</summary>
    public void OpenAtStart(Guid workspaceId, DataDiffEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (DataDiffOf(workspaceId) is not { } state || ScopeOf(workspaceId).Active.Schema is not { } schema
            || (schema.Find(entry.Table) ?? ShellState.OpenedByName(entry.Table, schema)) is not { } table)
        {
            return;
        }

        shell.OpenTimeTravel(workspaceId, table, entry.Filters, [], new TimeTravelState(state.Scn, state.StartedAt, state.Database ?? ""));
    }

    /// <summary>
    /// A time travel tab restored from the workspace file: its point must still belong to the database (WP-78); if not, the tab
    /// closes with a notice. Checked once per tab; a failed read leaves it open and unchecked – its rows name their own error.
    /// </summary>
    public async Task CheckTimeTravelAsync(TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.TimeTravel is not { } at || tab.PointChecked)
        {
            return;
        }

        var active = ScopeOf(tab.WorkspaceId).Active;
        var now = await LimitedAsync(active, active.Reads.CurrentPointAsync);
        if (now?.Value is not { } point)
        {
            return; // left unchecked (review of WP-78: a failed check counted as passed); the tab's view checks again when it is built anew – after connecting again or a restart
        }

        tab.PointChecked = true;
        if (TimePoints.Mismatch(at.Scn, at.Database, point) is { } why)
        {
            shell.CloseTab(tab, remember: false);
            shell.Notify(why, level: NoticeLevel.Warning, on: shell.SourceOf(tab.WorkspaceId));
        }
    }

    /// <summary>
    /// "Auf Stand von … zurücksetzen" of the diff tab (WP-78): the chosen rows of a table become pending changes of its tab in
    /// the workspace – a deleted row an INSERT, a changed one an UPDATE to its values then, an added one a DELETE. Nothing is
    /// written; the tab (opened if needed) shows them, written the usual way. Read whole before: the values then on the read
    /// session, the values now on the workspace's.
    /// </summary>
    public async Task RestoreAsync(Guid workspaceId, TableDiff diff, IReadOnlyList<DiffRow> rows)
    {
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(rows);
        var scope = ScopeOf(workspaceId);
        if (RestoreUnavailable(workspaceId, diff, rows) is { } why)
        {
            shell.Notify(why, on: new(scope.Id));
            return;
        }

        if (DataDiffOf(workspaceId) is not { } state || scope.Active.Schema is not { } schema || rows.Count == 0
            || DiffTabOf(workspaceId) is not { } diffTab || diffTab.BeginRestore() is not { } token)
        {
            return;
        }

        var table = diff.Table;
        var imported = await ImportPendingAsync(
            workspaceId,
            limit: null, // the diff tab offers "Abbrechen" while the rows are read
            read: async _ =>
            {
                shell.NotifyChanged();
                try
                {
                    return await shell.RunDbAsync(logger, scope.Active, async () =>
                    {
                        var now = await scope.Workspaces.GetDataAsync(workspaceId, token);
                        return await DataRestore.ReadAsync(scope.Active.Reads.AsOf(state.Scn), now, table, rows, token);
                    }, token);
                }
                finally
                {
                    diffTab.EndRestore();
                    shell.NotifyChanged();
                }
            },
            cancelled: _ => { },
            explained: read =>
            {
                if (read.Error is not { } error || read.IsRefusal
                    || DataDiffErrors.Explain(error, table.Table.Ref, state.StartedAt, timeTravel: true) is not { } explained)
                {
                    return false;
                }

                shell.Notify(explained, on: new(scope.Id), error: error);
                return true;
            },
            // The rows took a while: the workspace may have been locked, or started writing or committing meanwhile (review of WP-78).
            refusal: _ => RestoreUnavailable(workspaceId, diff, rows),
            refuse: why => shell.Notify(why, on: new(scope.Id)),
            openTab: _ => (schema.Find(table.Table.Ref) ?? ShellState.OpenedByName(table.Table.Ref, schema)) is { } summary ? OpenRestoreTab(workspaceId, summary) : null,
            details: _ => table,
            apply: (tracker, found) => tracker.Restore(found.Rows));
        if (imported is not var (found, result))
        {
            return;
        }

        shell.NotifyChanged();
        var skipped = new List<string>();
        if (result.AlreadyChanged > 0)
        {
            skipped.Add(TextFormat.Plural(result.AlreadyChanged, ShellText.Restore_AlreadyChangedOne, ShellText.Restore_AlreadyChangedOther));
        }

        if (result.NotRestorable > 0)
        {
            skipped.Add(TextFormat.Plural(result.NotRestorable, ShellText.Restore_NotRestorableOne, ShellText.Restore_NotRestorableOther));
        }

        if (found.TooLarge > 0)
        {
            skipped.Add(TextFormat.Plural(found.TooLarge, ShellText.Restore_TooLargeOne, ShellText.Restore_TooLargeOther, LobContent.Size(LobLimits.MaxLoadLength)));
        }

        if (found.Gone > 0)
        {
            skipped.Add(TextFormat.Plural(found.Gone, ShellText.Restore_GoneOne, ShellText.Restore_GoneOther));
        }

        shell.Notify(TextFormat.Plural(result.Restored, ShellText.Restore_DoneOne, ShellText.Restore_DoneOther, table.Table.Name, state.StartedAt.LocalDateTime), skipped, on: new(scope.Id));
    }

    /// <summary>Why the rows of <paramref name="diff"/> cannot be set back in the workspace; null if they can (the diff tab greys the button out).</summary>
    public string? RestoreUnavailable(Guid workspaceId, TableDiff diff, IReadOnlyList<DiffRow> rows)
    {
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(rows);
        var deleted = rows.Any(r => r.Status == DiffStatus.Deleted);
        return !ScopeOf(workspaceId).Workspaces.IsWritable(workspaceId) ? DataText.WorkspaceReadOnlyUnlockToEdit
            // Like the grid while it writes (review of WP-78): a commit now would clear the changes or take them along unseen.
            : Editing.GateOf(workspaceId).IsHeld ? DataText.WorkspaceWriting
            // A row moved by row movement looks deleted and added: bringing the "deleted" one back would double it.
            : deleted && diff.RowMovement ? ShellText.Restore_RowMovement
            : ChangeTracker.RestoreUnavailable(diff.Table, deleted);
    }

    /// <summary>
    /// The workspace's tab of the table as it is now (not a time travel tab), opened after the diff tab if there is none – in
    /// that workspace, also when another connection is shown by now (review of WP-78).
    /// </summary>
    private TableTab? OpenRestoreTab(Guid workspaceId, TableSummary table)
    {
        ScopeOf(workspaceId).Workspaces.Activate(workspaceId);
        return shell.OpenTableIn(workspaceId, table) is { } tab && tab.WorkspaceId == workspaceId ? tab : null;
    }
}
