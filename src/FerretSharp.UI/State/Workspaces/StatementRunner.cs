using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Design;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What running one statement did (<see cref="StatementRunner"/>).</summary>
/// <param name="At">When it started.</param>
public sealed record StatementOutcome(DateTimeOffset At, TimeSpan Elapsed)
{
    /// <summary>A query: its first page.</summary>
    public SqlPage? FirstPage { get; init; }

    /// <summary>INSERT, UPDATE, DELETE, MERGE: the write in the workspace's transaction.</summary>
    public WriteAction? Written { get; init; }

    /// <summary>
    /// A PL/SQL block or CALL that ran (WP-94): its output, its write (null if it ended the transaction) and whether it did.
    /// A failed one is a <see cref="PlSqlException"/> in <see cref="Error"/>, with its output up to the error.
    /// </summary>
    public PlSqlRun? PlSql { get; init; }

    /// <summary>Start of the transaction <see cref="Written"/> ran in (tells undo from commit or rollback, <see cref="WorkspaceEditing.FateOf"/>).</summary>
    public DateTimeOffset? Transaction { get; init; }

    /// <summary>
    /// DDL ran: committed by Oracle at once, nothing to undo. Also with <see cref="Error"/> for a trigger that was created
    /// but does not compile (<see cref="TriggerCompileException"/>, WP-26) or could not be checked: it exists, disabled.
    /// </summary>
    public bool SchemaChanged { get; init; }

    public DatabaseException? Error { get; init; }

    /// <summary>Refused before it reached the database (<see cref="RefusedException"/>): not marked in the editor, not in the history.</summary>
    public bool Refused { get; init; }

    /// <summary>Cancelled (or its session closed meanwhile): no error.</summary>
    public bool Cancelled { get; init; }

    /// <summary>DDL found the table locked by another session: who holds it.</summary>
    public TableLock? Lock { get; init; }

    /// <summary>The connection's SQL history after the statement went into it; null if it did not.</summary>
    public IReadOnlyList<SqlHistoryEntry>? History { get; init; }
}

/// <summary>How a statement goes into the connection's SQL history (SQL editor, designer); without one it does not.</summary>
/// <param name="Sql">The statement as the user wrote it.</param>
/// <param name="Variables">The variables it uses; on Prod their values are left out.</param>
public sealed record StatementLog(string Sql, IReadOnlyList<SqlVariable> Variables)
{
    public static StatementLog Of(string sql) => new(sql, []);
}

/// <summary>What running DDL from the designer did (WP-23).</summary>
/// <param name="Ran">Statements that ran, in order; DDL is committed at once and stays.</param>
/// <param name="Failed">The statement that failed or was cancelled; the ones after it did not run.</param>
/// <param name="Error">Why it failed; null if all ran or nothing was started.</param>
/// <param name="Lock">The table another session holds, if that is why it failed.</param>
/// <param name="Cancelled">It was cancelled, or its session given up.</param>
/// <param name="NotDiscarded">The open transaction could not be rolled back first: nothing ran.</param>
public sealed record DdlRunResult(
    IReadOnlyList<string> Ran,
    string? Failed,
    DatabaseException? Error,
    TableLock? Lock,
    bool Cancelled = false,
    bool NotDiscarded = false)
{
    public bool Succeeded => Failed is null && Error is null && !NotDiscarded;

    /// <summary>All steps of the run in its order, also those that did not run (<see cref="Ran"/> are the first of them).</summary>
    public IReadOnlyList<DdlStep> Steps { get; init; } = [];

    /// <summary>All statements of the run, also those that did not run.</summary>
    public int Total => Steps.Count;

    /// <summary>
    /// Whether <see cref="Failed"/> ran is not known: it was on its way when it was cancelled, its session given up or the
    /// connection lost. Oracle commits DDL at once, so the dictionary has to say (review 3.83.0 table-design, A11: "cancelled"
    /// was taken for "did not run", and the draft offered all of it again).
    /// </summary>
    public bool Uncertain { get; init; }

    /// <summary>The session went with the statement – "Disconnect session", a lost connection –, not only the wait for it.</summary>
    public bool SessionGone { get; init; }

    /// <summary>What of the table's plan is done, for the rest of a draft (<see cref="DesignProgress"/>).</summary>
    public DesignProgress ProgressOf(TableDetails now, IReadOnlyList<ConstraintInfo> constraints)
    {
        ArgumentNullException.ThrowIfNull(now);
        return DesignProgress.Of(now.Table.Ref, Steps, Ran.Count, Uncertain, now, constraints);
    }
}

/// <summary>
/// The one way statements run in a workspace's session (R4b) – for the SQL editor, the table designer and the LINQ
/// console, which each did it on their own before: a query reads its first page through the read path; a write goes into
/// the workspace's transaction and the change overview learns its tab, as does a PL/SQL block (WP-94); DDL takes the schema path (an open write
/// transaction rolled back first after the confirmation, WP-22), and a table another session holds is named. What ran
/// goes into the SQL history if the caller says how, and afterwards the schema is reloaded and the tabs follow
/// (<see cref="FinishAsync"/>). Failures come back in the outcome, never as exceptions. Owned by the lifecycle.
/// </summary>
public sealed class StatementRunner(
    ShellState shell, ConnectionHub hub, WorkspaceEditing editing, WorkspaceLifecycle lifecycle, SqlHistoryStore history, ILogger logger)
{
    /// <summary>A query: its first page, read here so that cancelling it works (the result grid reads the rest).</summary>
    public async Task<StatementOutcome> ReadAsync(Guid workspaceId, QuerySpec query, int pageSize, StatementLog? log, CancellationToken cancellationToken)
    {
        var scope = hub.ScopeOfWorkspace(workspaceId);
        var at = DateTimeOffset.Now;
        var read = await shell.RunDbAsync(logger, scope.Active, async () =>
            await scope.Workspaces.ReadSqlAsync(workspaceId, query, 0, pageSize, cancellationToken), cancellationToken);
        if (read.Value is not { } page)
        {
            return await FailedAsync(scope, at, read, log, ddl: null);
        }

        var logged = await LogAsync(scope, log, at, page.Elapsed, rows: page.Rows.Count, moreRows: !page.IsLastPage);
        return new StatementOutcome(at, DateTimeOffset.Now - at) { FirstPage = page, History = logged };
    }

    /// <summary>INSERT, UPDATE, DELETE or MERGE in the workspace's transaction; the change overview learns it came from <paramref name="tab"/>.</summary>
    public async Task<StatementOutcome> WriteAsync(WorkspaceTab tab, QuerySpec statement, StatementLog? log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var scope = hub.ScopeOfWorkspace(tab.WorkspaceId);
        var at = DateTimeOffset.Now;

        var (begun, refusal) = Begin(tab.WorkspaceId, WorkKind.Statement, at);
        if (begun is not { } run)
        {
            return refusal!;
        }

        using var running = run;
        var written = await shell.RunDbAsync(logger, scope.Active, async () =>
            await scope.Workspaces.ExecuteAsync(tab.WorkspaceId, statement, cancellationToken), cancellationToken);
        if (written.Value is not { } action)
        {
            return await FailedAsync(scope, at, written, log, ddl: null);
        }

        if (run.Stale)
        {
            return new StatementOutcome(at, DateTimeOffset.Now - at) { Cancelled = true }; // it went with the session given up meanwhile
        }

        editing.NoteStatement(tab, action);
        var logged = await LogAsync(scope, log, at, DateTimeOffset.Now - at, rows: action.Rows, changed: true);
        return new StatementOutcome(at, DateTimeOffset.Now - at)
        {
            Written = action,
            Transaction = scope.Workspaces.TransactionOf(tab.WorkspaceId)?.StartedAt,
            History = logged,
        };
    }

    /// <summary>
    /// A PL/SQL block or CALL in the workspace's transaction (WP-94, ADR 0053), behind its own savepoint; like a write, the
    /// change overview learns it came from <paramref name="tab"/>. A block that ended the transaction through dynamic SQL
    /// comes back with <see cref="PlSqlRun.TransactionEnded"/> (or a <see cref="PlSqlException"/> saying so).
    /// </summary>
    public async Task<StatementOutcome> PlSqlAsync(WorkspaceTab tab, QuerySpec statement, StatementLog? log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var scope = hub.ScopeOfWorkspace(tab.WorkspaceId);
        var at = DateTimeOffset.Now;
        var (begun, refusal) = Begin(tab.WorkspaceId, WorkKind.Statement, at);
        if (begun is not { } block)
        {
            return refusal!;
        }

        using var running = block;
        var ran = await shell.RunDbAsync(logger, scope.Active, async () =>
            await scope.Workspaces.ExecutePlSqlAsync(tab.WorkspaceId, statement, cancellationToken), cancellationToken);
        if (block.Stale)
        {
            // Its session was given up as it came back: what it did there is gone, and what is tracked now belongs to the new session
            // (deep review 3.84.0 write path, A22).
            return new StatementOutcome(at, DateTimeOffset.Now - at) { Cancelled = true };
        }

        // Ended through dynamic SQL: grid writes are no longer tracked (review WP-94, 1).
        var ended = ran.Value is { TransactionEnded: true } || ran.Error is PlSqlException { TransactionEnded: true };
        if (ended)
        {
            editing.TransactionEndedOutside(tab.WorkspaceId);
        }

        if (ran.Value is not { } run)
        {
            return await FailedAsync(scope, at, ran, log, ddl: null);
        }

        if (run.Action is { } action)
        {
            editing.NoteStatement(tab, action);
        }

        var logged = await LogAsync(scope, log, at, DateTimeOffset.Now - at, changed: true);
        return new StatementOutcome(at, DateTimeOffset.Now - at)
        {
            PlSql = run,
            Written = run.Action,
            Transaction = scope.Workspaces.TransactionOf(tab.WorkspaceId)?.StartedAt,
            History = logged,
        };
    }

    /// <summary>
    /// One DDL statement through the schema path (WP-22): outside of any transaction, committed by Oracle at once. A table
    /// another session holds is named in <see cref="StatementOutcome.Lock"/>.
    /// </summary>
    public async Task<StatementOutcome> DdlAsync(Guid workspaceId, string statement, StatementLog? log, CancellationToken cancellationToken)
    {
        var scope = hub.ScopeOfWorkspace(workspaceId);
        var at = DateTimeOffset.Now;

        // DDL holds the session like a write (review 3.76.0 structure, B13): the leave dialog, the auto-reconnect and the stuck
        // check see it, and a commit is refused instead of waiting behind it.
        var (begun, refusal) = Begin(workspaceId, WorkKind.Ddl, at);
        if (begun is not { } ddl)
        {
            return refusal!;
        }

        using var running = ddl;
        var on = scope.Active.Profile; // gone once the connection is
        var started = false;
        var ran = await shell.RunDbAsync(logger, scope.Active, async () =>
        {
            // The schema shown from the cache (WP-47): DDL builds on it and waits for its check against the database
            // (decision of the user). Cancelling the run ends the wait.
            if (scope.Active.Schema is { } schema)
            {
                await schema.WhenCheckedAsync(cancellationToken);
            }

            started = true;
            await scope.Workspaces.ExecuteDdlAsync(workspaceId, statement, cancellationToken);
        }, cancellationToken);
        if (!ran.Succeeded)
        {
            var failed = await FailedAsync(scope, at, ran, log, ddl: statement);

            // WP-26: a trigger that does not compile was created all the same (disabled) – the schema changed. So did it with one
            // whose status could not be read.
            if (ran.Error is not (TriggerCompileException or TriggerNotCheckedException))
            {
                if (started && (ran.Cancelled || ran.Error is { IsConnectionLost: true }))
                {
                    Noted(); // Oracle may have run it all the same; only what a check really finds is marked (deep review 3.86.0 schema-objects, A7)
                }

                return failed;
            }

            Noted();
            return failed with { SchemaChanged = true };
        }

        Noted();
        var logged = await LogAsync(scope, log, at, DateTimeOffset.Now - at, ddl: true);
        return new StatementOutcome(at, DateTimeOffset.Now - at) { SchemaChanged = true, History = logged };

        void Noted()
        {
            if (on is not null)
            {
                lifecycle.DdlRan?.Invoke(on, statement);
            }
        }
    }

    /// <summary>
    /// Starts the statement's work on the workspace's session, or the refusal to show – what may run beside what decides
    /// <see cref="WorkspaceEditing.TryBegin"/> (review 3.76.0 structure, A7).
    /// </summary>
    private (WriteRun? Run, StatementOutcome? Refusal) Begin(Guid workspaceId, WorkKind kind, DateTimeOffset at)
    {
        var (run, refused) = editing.TryBegin(workspaceId, kind);
        return run is not null ? (run, null) : (null, new StatementOutcome(at, TimeSpan.Zero) { Error = new DatabaseException(refused!), Refused = true });
    }

    /// <summary>
    /// The workspace's transaction holds more than <paramref name="shown"/>, which a confirmation before DDL listed (null: it had none) – a
    /// confirmed rollback must not take it unseen. Compared with what was shown as it was asked, never with a later moment: a
    /// statement in another window ended while the dialog was read (deep review 3.84.0 write path, A15).
    /// </summary>
    public bool WrittenSince(Guid workspaceId, EditSummary? shown) =>
        lifecycle.OpenTransactionOf(workspaceId)?.Summary.Actions.Any(a => shown?.Actions.Any(s => s.Id == a.Id) != true) == true;

    /// <summary>
    /// DDL would commit the workspace's open write transaction: it is rolled back first, as the confirmation said (WP-22).
    /// Pending edits stay (R4a). False if that did not happen – then nothing may run.
    /// </summary>
    public Task<bool> DiscardTransactionAsync(WorkspaceTabs workspace) => editing.RollbackTransactionAsync(workspace);

    /// <summary>
    /// After statements ran: DDL reloads the connection's schema with everything built on it and says so; writes and DDL
    /// reload the table tabs of the workspace (they may show the changed rows) and the status bar (open transaction).
    /// </summary>
    public async Task FinishAsync(Guid workspaceId, bool wrote, bool changedSchema)
    {
        // The connection may move to another window while the schema is read: that one says so and reloads its tabs – a
        // command to a tab reaches only the views of the state it is given to (code review 2026-12-21).
        var scope = hub.ScopeOfWorkspace(workspaceId);
        if (changedSchema)
        {
            var refresh = await lifecycle.RefreshSchemaAsync(scope, workspaceId);
            lifecycle.ShellOf(scope).Notify(refresh.Error is { } error ? TextFormat.Format(SqlEditorText.SqlView_SchemaNotReloaded, error.Display) : SqlEditorText.SqlView_SchemaReloaded,
                refresh.Warnings, refresh.Links, on: new(scope.Id), error: refresh.Error ?? refresh.ModelError,
                level: refresh.Error is not null ? NoticeLevel.Error : refresh.Warnings.Count > 0 ? NoticeLevel.Warning : null);
        }

        if (wrote || changedSchema)
        {
            var owner = lifecycle.ShellOf(scope);
            // A long statement or DDL: typing in a table was asked about before it began, and is allowed while it runs (R26).
            owner.ReloadTableTabs(workspaceId, afterTyping: true);
            owner.NotifyChanged();
        }
    }

    /// <summary>
    /// Follows a SQL editor run that an exception no outcome caught has left (a bug, the editor gone; WP-100): what ran is
    /// followed as after <see cref="FinishAsync"/>, and <paramref name="running"/> – the statement in flight, without a
    /// result – counts as having done what its kind can do (<see cref="SqlRunEnd.Of"/>). A failure here is only logged:
    /// the caller throws the first exception on to the error dialog.
    /// </summary>
    public async Task FinishAfterErrorAsync(Guid workspaceId, IReadOnlyList<SqlRun> results, SqlStatementInfo? running)
    {
        var end = SqlRunEnd.Of(results, running);
        try
        {
            await FinishAsync(workspaceId, end.Wrote, end.ReloadSchema);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Following the SQL run after an unexpected error failed");
        }
    }

    /// <summary>
    /// Runs <paramref name="steps"/> one after the other through the schema path of the workspace (the designer,
    /// WP-23); the first failure stops the rest (DDL is not atomic: what ran stays). Afterwards the schema is reloaded and
    /// the result shown as a notice, as after DDL in the SQL editor.
    /// </summary>
    /// <param name="discard">
    /// The open transaction the confirmation said is rolled back first (<see cref="DiscardTransactionAsync"/>), as it showed it; null if it
    /// showed none. If the rollback does not happen, or more was written since, nothing runs. An empty list does not even start one.
    /// </param>
    /// <param name="starting">Called before each statement, for the progress display.</param>
    /// <param name="ended">
    /// Called with every result once the statements ran, failed, were cancelled or never started – before the schema is reloaded, which may
    /// rebuild the caller's views (WP-23: the designer keeps its draft and the failure in the tab while it still exists;
    /// R4a: after a run that succeeded it drops them, or the rebuilt view reopened with the old failure).
    /// </param>
    /// <param name="from">The tab's own window that asks (<see cref="WorkspaceLifecycle.TypedElsewhereAsync(Guid, TabSatellite?)"/>).</param>
    public async Task<DdlRunResult> RunDdlAsync(Guid workspaceId, IReadOnlyList<DdlStep> steps, (WorkspaceTabs Workspace, EditSummary Summary)? discard,
        Action<string>? starting, Action<DdlRunResult>? ended, CancellationToken cancellationToken, TabSatellite? from = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        using var run = shell.Work.BeginDdl(workspaceId);
        DdlRunResult Ended(DdlRunResult result)
        {
            run.Dispose(); // from here on the tabs may be built anew: the caller keeps in them what ran
            result = result with { Steps = steps };
            ended?.Invoke(result);
            return result;
        }

        // Nothing to run is no success: the designer dropped its draft for it (review 3.83.0 table-design, A2).
        if (steps.Count == 0)
        {
            return Ended(new DdlRunResult([], null, new DatabaseException(SchemaViewText.Ddl_NothingToRun), null));
        }

        // The last barrier: that a note like a commented DROP TABLE does not run hung on one filter in the comparison's dialog
        // (review 3.83.0 schema-compare-audit, C1).
        if (steps.FirstOrDefault(s => !s.IsExecutable) is { } hint)
        {
            return Ended(new DdlRunResult([], hint.Sql, new DatabaseException(TextFormat.Format(SchemaViewText.Ddl_HintInRun, hint.Sql)), null));
        }

        var statements = steps.Select(s => s.Sql).ToList();
        // All statements first (R4a): one the schema path refuses would otherwise stop the run after the ones before it
        // were committed – and as a programming error, not as a failure the caller shows.
        if (statements.Select(s => (Statement: s, Rejection: SqlScript.DdlRejection(s))).FirstOrDefault(s => s.Rejection is not null) is ({ } refused, { } why))
        {
            return Ended(new DdlRunResult([], refused, new DatabaseException(why), null));
        }

        // The rollback and the schema read afterwards build every grid of the workspace anew.
        // Asking the other windows takes a moment: cancelled or written in meanwhile, nothing is rolled back.
        var typed = await lifecycle.TypedElsewhereAsync(workspaceId, from);
        var notStarted = typed ? new DdlRunResult([], null, new DatabaseException(SchemaViewText.Ddl_ValueTyped), null)
            : cancellationToken.IsCancellationRequested ? new DdlRunResult([], statements[0], null, null, Cancelled: true)
            : WrittenSince(workspaceId, discard?.Summary) ? new DdlRunResult([], null, new DatabaseException(SchemaViewText.Ddl_WrittenMeanwhile), null)
            : null;
        if (notStarted is not null || (discard is { Workspace: var rolledBack } && !await DiscardTransactionAsync(rolledBack)))
        {
            // Given up during the rollback, the session took the transaction with it (A35).
            var stayed = Ended(notStarted ?? new DdlRunResult([], null, null, null, NotDiscarded: true) { SessionGone = lifecycle.OpenTransactionOf(workspaceId) is null });
            if (run.Postponed)
            {
                await FinishAsync(workspaceId, wrote: false, changedSchema: true);
            }

            return stayed;
        }

        var ran = new List<string>();
        DdlRunResult? failure = null;
        var changedSchema = false;
        foreach (var statement in statements)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                failure = new DdlRunResult(ran, statement, null, null, Cancelled: true); // before it started: it did not run
                break;
            }

            starting?.Invoke(statement);
            var outcome = await DdlAsync(workspaceId, statement, StatementLog.Of(statement), cancellationToken);
            changedSchema |= outcome.SchemaChanged;
            if (outcome is { SchemaChanged: true, Error: null })
            {
                ran.Add(statement);
                continue;
            }

            var lost = hub.ScopeOfWorkspace(workspaceId).Lost is not null || DatabaseException.IsConnectionLostCode(outcome.Error?.ErrorCode);
            failure = outcome.Error is { } error
                ? new DdlRunResult(ran, statement, error, outcome.Lock) { Uncertain = lost, SessionGone = lost }
                : new DdlRunResult(ran, statement, null, null, Cancelled: true) { Uncertain = true, SessionGone = !cancellationToken.IsCancellationRequested };
            changedSchema |= failure.Uncertain; // the dictionary has to say what became of it
            break;
        }

        var result = Ended(failure ?? new DdlRunResult(ran, null, null, null));
        await FinishAsync(workspaceId, wrote: false, changedSchema || run.Postponed);
        shell.NotifyChanged(); // status bar: the transaction is gone after a rollback or DDL
        return result;
    }

    /// <summary>
    /// A failed or cancelled statement: an error Oracle reported goes into the history (a refusal does not – it never ran);
    /// DDL on a table another session holds names who it is.
    /// </summary>
    /// <param name="ddl">The DDL statement that failed; null for a query or a write.</param>
    private async Task<StatementOutcome> FailedAsync<T>(ConnectionScope scope, DateTimeOffset at, DbResult<T> result, StatementLog? log, string? ddl)
    {
        var elapsed = DateTimeOffset.Now - at;
        if (result.Error is not { } error)
        {
            return new StatementOutcome(at, elapsed) { Cancelled = true };
        }

        // On Prod only the error codes (R11 A17): the message can carry the row's values.
        var logged = result.IsRefusal ? null : await LogAsync(scope, log, at, elapsed, error: error.LogText(scope.Profile?.MasksValues == true));
        var tableLock = ddl is null ? null : await lifecycle.LockOfAsync(scope, ddl, error);
        return new StatementOutcome(at, elapsed) { Error = error, Refused = result.IsRefusal, Lock = tableLock, History = logged };
    }

    /// <summary>Into the connection's SQL history, so it can be found and run again; on Prod without the values of variables.</summary>
    private async Task<IReadOnlyList<SqlHistoryEntry>?> LogAsync(ConnectionScope scope, StatementLog? log, DateTimeOffset at, TimeSpan elapsed,
        int? rows = null, bool moreRows = false, bool changed = false, string? error = null, bool ddl = false)
    {
        if (log is null || scope.Profile is not { } profile)
        {
            return null;
        }

        // Passwords in the text (IDENTIFIED BY) never go into the history (review 3.31.0, A10).
        var entry = new SqlHistoryEntry(SqlRedaction.Redact(log.Sql), at, elapsed, rows, moreRows, changed, error, log.Variables) { Ddl = ddl };
        var before = _logging;
        var logging = _logging = AddAsync(); // kept here: another statement may take its place during the wait
        if (_historySlow && !before.IsCompleted)
        {
            return null; // waited for once: not again for each statement of a script
        }

        var slow = _historySlow = await Task.WhenAny(logging, Task.Delay(HistoryWait)) != logging;
        return slow ? null : await logging;

        async Task<IReadOnlyList<SqlHistoryEntry>?> AddAsync()
        {
            try
            {
                // All of them: the entries from before the environment was marked as production kept their values (review 3.84.0 saved-state, GS8).
                return await history.AddAsync(profile.Id, entry, CancellationToken.None, profile.MasksValues ? e => e.WithoutValues() : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "SQL history could not be written");
                return null;
            }
        }
    }

    /// <summary>
    /// How long a statement's result waits for its entry in the history: a data folder on a share that does not answer held up every
    /// result (review 3.84.0 saved-state, GS4). The entry is written once it answers. Proposal, not confirmed.
    /// </summary>
    internal TimeSpan HistoryWait { get; set; } = TimeSpan.FromSeconds(1);

    private Task<IReadOnlyList<SqlHistoryEntry>?> _logging = Task.FromResult<IReadOnlyList<SqlHistoryEntry>?>(null);

    /// <summary>The last entry was not written within <see cref="HistoryWait"/>.</summary>
    private bool _historySlow;
}
