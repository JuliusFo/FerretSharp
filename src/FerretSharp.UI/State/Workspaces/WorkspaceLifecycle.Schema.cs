using System.Text.Json;
using FerretSharp.Core;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What reloading the schema found (WP-22: after DDL, and "Schema neu laden").</summary>
/// <param name="Error">The schema could not be read; nothing else was done.</param>
/// <param name="NewModelDrift">
/// Mapped tables the C# model differs from in a way it did not before (WP-104: a column without property, a property without
/// column, facets, type) – old differences of the model report do not count (decision of the user).
/// </param>
/// <param name="StaleTabs">Table tabs whose structure changed but that keep the old one: they hold uncommitted changes, or a value is being typed in them.</param>
/// <param name="ModelError">The C# model could not be matched again (it keeps the previous match).</param>
public sealed record SchemaRefreshResult(
    DatabaseException? Error,
    IReadOnlyList<TableSummary> NewModelDrift,
    IReadOnlyList<string> StaleTabs,
    DatabaseException? ModelError = null)
{
    public static readonly SchemaRefreshResult None = new(null, [], []);

    /// <summary>One link per table of <see cref="NewModelDrift"/> (the first few): its "Columns" view with the preview.</summary>
    public IReadOnlyList<NoticeLink> Links { get; init; } = [];

    /// <summary>What the user should know, as sentences (toast warnings).</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var warnings = new List<string>();
            if (NewModelDrift.Count > 0)
            {
                warnings.Add(TextFormat.Plural(NewModelDrift.Count, ShellText.Schema_NewModelDriftOne, ShellText.Schema_NewModelDriftOther,
                    string.Join(", ", NewModelDrift.Take(MaxNamed).Select(t => t.Name)) + (NewModelDrift.Count > MaxNamed ? ", …" : "")));
            }

            warnings.AddRange(StaleTabs.Select(tab => TextFormat.Format(ShellText.Schema_StaleTab, tab)));
            if (ModelError is { } error)
            {
                warnings.Add(TextFormat.Format(ShellText.Schema_ModelNotMatched, error.Display));
            }

            return warnings;
        }
    }

    /// <summary>Tables named in the warning and linked; more are counted only.</summary>
    public const int MaxNamed = 5;
}

/// <summary>Another workspace with an open write transaction (WP-22): DDL on <paramref name="Tables"/> is refused while it lasts.</summary>
public sealed record OtherWriter(string Workspace, IReadOnlyList<string> Tables);

/// <summary>A table DDL found locked by another session (WP-22).</summary>
/// <param name="Holders">The sessions holding locks on it; null if unknown (no rights on the V$ views).</param>
public sealed record TableLock(TableRef Table, IReadOnlyList<LockHolder>? Holders);

// Reloading the schema of a connection and everything built on it (WP-22, a file of its own).
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// Reloads the connection's schema (explorer, completion) and what depends on it: tabs of objects that are gone close,
    /// table tabs whose structure changed build their views again, and the C# model is matched again – without the model
    /// host. Tabs with uncommitted changes keep their structure: their changes address columns by position.
    /// </summary>
    /// <param name="workspaceId">
    /// The workspace that ran the DDL: the links of the notice open their tables there (WP-104); null for the connection's active
    /// one at the time of the click ("Schema neu laden", the check of a cached schema).
    /// </param>
    /// <param name="steps">Records each step with what it did on the database (WP-86: the check of a cached schema logs them).</param>
    /// <remarks>
    /// One after the other: "Reload schema" during the check after connecting, or two schema changes in a row, read everything side by side
    /// over the one explorer session and told the same difference to the C# model twice (deep review 3.84.0 schema-objects, A13). Who comes
    /// while one waits to begin gets that one's – it reads what changed until then –, without its warnings, which the first caller tells.
    /// </remarks>
    public Task<SchemaRefreshResult> RefreshSchemaAsync(ConnectionScope scope, Guid? workspaceId = null, DbSteps? steps = null)
    {
        if (scope.Active.Schema is not { } schema)
        {
            return Task.FromResult(SchemaRefreshResult.None);
        }

        var refreshes = _refreshes.GetOrCreateValue(schema);
        return refreshes.Waiting is { } waiting ? JoinAsync(waiting)
            : refreshes.Running is { IsCompleted: false } running ? refreshes.Waiting = AfterAsync(running)
            : Start();

        Task<SchemaRefreshResult> Start()
        {
            var run = RefreshOnceAsync(scope, schema, workspaceId, steps);
            refreshes.Running = run;
            return run;
        }

        async Task<SchemaRefreshResult> AfterAsync(Task before)
        {
            await before.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default); // its failure is its caller's
            refreshes.Waiting = null;
            return ReferenceEquals(scope.Active.Schema, schema) ? await Start() : SchemaRefreshResult.None;
        }

        static async Task<SchemaRefreshResult> JoinAsync(Task<SchemaRefreshResult> waiting)
        {
            var result = await waiting;
            return result.Error is null && !ReferenceEquals(result, SchemaRefreshResult.None) ? new SchemaRefreshResult(null, [], []) : result;
        }
    }

    /// <summary>The refresh of a schema that runs and the one waiting for its end.</summary>
    private sealed class Refreshes
    {
        public Task? Running { get; set; }

        public Task<SchemaRefreshResult>? Waiting { get; set; }
    }

    /// <summary>For all windows: each has a lifecycle of its own, and a connection can move to another one while its schema is read (code review of R29, 7).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SchemaCache, Refreshes> _refreshes = [];

    private async Task<SchemaRefreshResult> RefreshOnceAsync(ConnectionScope scope, SchemaCache schema, Guid? workspaceId, DbSteps? steps)
    {
        var driftBefore = scope.Models.Mapping is { } before ? ModelDrift.KeysOf(before) : null;
        var modelBefore = (scope.Models.State.Link, scope.Models.State.ModelFile);
        var progress = steps is null ? null : new SyncProgress<string>(steps.Start);
        var refreshed = await shell.RunDbAsync(logger, scope.Active, () => schema.RefreshAsync(progress, CancellationToken.None));
        if (!refreshed.Succeeded)
        {
            return refreshed.Error is { } error ? new SchemaRefreshResult(error, [], []) : SchemaRefreshResult.None;
        }

        // The table of a draft was dropped elsewhere: its tab goes, and that a draft went with it is said (review 3.83.0 table-design, A43).
        var gone = shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id).SelectMany(w => w.Tabs)
            .Where(t => LostWork.IsDraft(t) && t.IsVanished(schema)).Select(t => t.Caption).Distinct().ToList();
        ShellOf(scope).RemoveVanishedTabs(scope.Id, schema);
        if (gone.Count > 0)
        {
            ShellOf(scope).Notify(TextFormat.Format(ShellText.Schema_DraftGone, string.Join(", ", gone)), level: NoticeLevel.Warning, on: new(scope.Id));
        }

        steps?.Start("Comparing the structure of open tabs"); // log only, never shown
        var (stale, lost) = await RebuildChangedTabsAsync(scope, schema);
        if (lost || !ReferenceEquals(scope.Active.Schema, schema))
        {
            return new SchemaRefreshResult(null, [], stale); // the model is matched after reconnecting
        }

        steps?.Start("Matching the C# model again");
        var remapped = await shell.RunDbAsync(logger, scope.Active, () => scope.Models.RemapAsync(CancellationToken.None));
        // The model came while the schema was read (the check after connecting), or another one was linked: nothing to compare with, every known
        // difference was "new" (E2E of R29). What changed in just that moment is in the model report only.
        var drifted = remapped.Value is { } mapping && driftBefore is not null && modelBefore == (scope.Models.State.Link, scope.Models.State.ModelFile) ? NewModelDrift(scope, mapping, driftBefore) : [];
        ShellOf(scope).ConfirmLinks(scope.Id, schema, scope.Models.State.Phase == ClrModelPhase.Loaded); // inferred ones could not be read before
        ShellOf(scope).NotifyChanged();
        return new SchemaRefreshResult(null, drifted, stale, remapped.Error)
        {
            // Into a linked project only: a model file cannot be written into (review WP-104) – the notice still names the tables.
            Links = scope.Models.State.Link is null ? [] : [.. drifted.Take(SchemaRefreshResult.MaxNamed)
                .Select(table => new NoticeLink(table.Name, ShellText.Schema_NewModelDriftLink, () =>
                {
                    OpenModelDrift(scope, workspaceId, table);
                    return Task.CompletedTask;
                })
                {
                    NamesTable = true,
                    IsAvailable = () => DriftWorkspace(scope, workspaceId) is not null && scope.Active.Schema?.Find(table.Ref) is not null,
                })],
        };
    }

    /// <summary>
    /// "Schema neu laden" in the explorer: reads the schema again and shows what to know about it in the window the connection
    /// is in by then (code review 2026-12-21). The error is the explorer's to show – unless the connection moved meanwhile:
    /// that explorer is gone, and the new window says it.
    /// </summary>
    public async Task<DatabaseException?> ReloadSchemaAsync(ConnectionScope scope)
    {
        var result = await RefreshSchemaAsync(scope);
        var owner = ShellOf(scope);
        if (result.Error is { } error && owner != shell)
        {
            owner.Notify(TextFormat.Format(SchemaViewText.Explorer_SchemaNotReloaded, error.Display), on: new(scope.Id), error: error);
        }

        if (result.Warnings is { Count: > 0 } warnings)
        {
            owner.Notify(SchemaViewText.Explorer_SchemaReloaded, warnings, result.Links, NoticeLevel.Warning, new(scope.Id), result.ModelError);
        }

        return result.Error;
    }

    /// <summary>
    /// The state of the window the connection is in now: reading the schema takes long over a VPN, and the connection may move
    /// to another window meanwhile – that one renders and shows the notice (review 2026-12-21, K2).
    /// </summary>
    internal ShellState ShellOf(ConnectionScope scope) => shell.OtherWindowOf(scope.Id) ?? shell;

    /// <summary>
    /// The mapped tables with a difference to the C# model they did not have before. A table whose designer change is not yet
    /// written is left out: its "Columns" view shows that change already (decision of the user, WP-104) – unless the runs
    /// changed no column (an index, a comment; review WP-104).
    /// </summary>
    private List<TableSummary> NewModelDrift(ConnectionScope scope, ClrModelMapping mapping, IReadOnlyDictionary<TableRef, IReadOnlySet<string>> before)
    {
        var designed = shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id).SelectMany(w => w.TableTabs)
            .Where(t => t.CodeChange is CodeChangeRequest.ForTable { Written: false } designed && designed.ChangesColumns(mapping.ColumnsOf(t.Table.Ref)))
            .Select(t => t.Table.Ref).ToHashSet();
        return [.. ModelDrift.NewIn(before, ModelDrift.KeysOf(mapping)).Where(t => !designed.Contains(t))
            .Select(t => mapping.EntityOf(t)!.Table).OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>The workspace a link of the notice opens its table in; null once the connection or the workspace is closed.</summary>
    private Guid? DriftWorkspace(ConnectionScope scope, Guid? workspaceId) =>
        hub.Open.Contains(scope) && (workspaceId ?? shell.ActiveWorkspaceOf(scope.Id)?.WorkspaceId) is { } target && shell.FindWorkspace(target) is not null
            ? target
            : null;

    /// <summary>A link of the notice: shows the connection and the workspace, opens the table's "Columns" view with the preview.</summary>
    private void OpenModelDrift(ConnectionScope scope, Guid? workspaceId, TableSummary table)
    {
        if (DriftWorkspace(scope, workspaceId) is not { } target)
        {
            return; // disconnected or closed meanwhile
        }

        window.ShowWorkspace(scope, target);
        // Clicked in the notice list of another window: the connection's may be behind it (WP-110). Before the tab opens – one
        // in a window of its own (WP-115) brings that one forward, and it has to stay in front.
        hub.RequestFocus(hub.WindowOf(scope));
        ShellOf(scope).OpenModelDrift(target, table, scope.Models.Mapping?.ColumnsOf(table.Ref) ?? []);
    }

    /// <summary>
    /// The schema came from the cache (WP-47): reads it from the database as "Schema neu laden" does, with everything built
    /// on it (tabs of objects that are gone close, changed tabs build again, the C# model is matched again). A failure keeps
    /// the cached state, says so, and lets DDL that waited for the check go on (<see cref="SchemaCache.EndCheck"/>).
    /// </summary>
    public async Task CheckCachedSchemaAsync(ConnectionScope scope, SchemaCache schema)
    {
        if (!ReferenceEquals(scope.Active.Schema, schema) || !schema.IsFromCache)
        {
            return;
        }

        var cachedAt = schema.CachedAt;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // WP-86: each step with its statements and round trips – the check holds the explorer session, the model and tabs wait.
        using var measure = DbMeasure.Begin(DbAction.SchemaCheck);
        var steps = new DbSteps(measure);
        try
        {
            var result = await RefreshSchemaAsync(scope, steps: steps);
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            var measured = $"{ConnectActivityLog.DescribeSteps(steps.Finish())}; on the database: {measure.Use.Describe()}";
            if (ReferenceEquals(result, SchemaRefreshResult.None))
            {
                // Cancelled (disconnected meanwhile) or no schema any more: nothing was read, the cached state stays and the
                // explorer says "not read again" instead of "being read again" (review WP-47).
                logger.LogInformation("Checking the cached schema of {Connection} ended without reading it after {Ms} ms", scope.Profile?.Name, (long)took.TotalMilliseconds);
                schema.EndCheck();
                ShellOf(scope).NotifyChanged();
                return;
            }

            if (result.Error is { } error)
            {
                logger.LogWarning("Checking the cached schema of {Connection} failed after {Ms} ms: {Error} – {Measured}", scope.Profile?.Name, (long)took.TotalMilliseconds, error.LogText(scope.Profile?.MasksValues == true), measured);
                schema.EndCheck(); // before the notice: the explorer renders with it and says "not read again"
                ShellOf(scope).NotifyChanged();
                ShellOf(scope).Notify(TextFormat.Format(ShellText.Schema_CheckFailed, error.Display, cachedAt is { } read ? TimeText.DateAndTime(read) : ""), on: new(scope.Id), error: error);
                return;
            }

            logger.LogInformation("Schema of {Connection} shown from the cache of {CachedAt}, checked against the database in {Ms} ms – {Measured}",
                scope.Profile?.Name, cachedAt, (long)took.TotalMilliseconds, measured);
            if (result.Warnings.Count > 0)
            {
                ShellOf(scope).Notify(ShellText.Schema_Checked, result.Warnings, result.Links, NoticeLevel.Warning, new(scope.Id), result.ModelError);
            }
        }
        finally
        {
            schema.EndCheck();
        }
    }

    /// <summary>
    /// Table tabs of the connection that loaded their structure compare it with the new one; a changed one counts up its
    /// <see cref="TableTab.StructureVersion"/>, and its view starts over.
    /// </summary>
    /// <returns>
    /// The tabs left with the old structure (uncommitted changes, a value being typed), and whether the connection went meanwhile: it stops
    /// there – each further tab waited up to 43 s for a session of its own (deep review 3.84.0 schema-objects, A14).
    /// </returns>
    private async Task<(IReadOnlyList<string> Stale, bool Lost)> RebuildChangedTabsAsync(ConnectionScope scope, SchemaCache schema)
    {
        var stale = new List<string>();
        // A detail pane's tab is not in the tab bar (WP-114): it takes the new structure the same way, its view starts over.
        var tabs = shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id).SelectMany(w => w.TableTabs)
            .SelectMany(t => t.Detail?.Tab is { } pane ? [t, pane] : new[] { t }).Where(t => t.Details is not null).ToList();
        foreach (var tab in tabs)
        {
            var current = await shell.RunDbAsync(logger, scope.Active, () => schema.GetDetailsAsync(tab.Table, CancellationToken.None));
            if (current.Error is { } error && ReconnectPolicy.IsUnreachable(error) || !ReferenceEquals(scope.Active.Schema, schema))
            {
                return (stale, true);
            }

            if (current.Value is not { } details)
            {
                continue;
            }

            if (SameStructure(details, tab.Details!))
            {
                // Also again: the dropped column is back, and the tab reads its rows as ever (cross-check of 2026-12-26, 2).
                tab.StructureStale = tab.LacksColumns = false;
                continue;
            }

            // Built anew, the tab would drop the value without a word (deep review 3.84.0 write path, A16). Asked first: the answer
            // takes a moment, and what is checked below may change meanwhile.
            var typing = await IsTypedInAsync(scope, tab);
            if (shell.Work.DdlIn(tab.WorkspaceId) is { } running)
            {
                running.Postponed = true; // StatementRunner.RunDdlAsync reads the schema again
                continue;
            }

            if (typing || tab.Changes is { HasChanges: true })
            {
                tab.StructureStale = true;
                tab.LacksColumns = tab.Details!.Columns.Any(c => !details.Columns.Any(d => d.Name == c.Name));
                stale.Add(tab.Table.DisplayName);
                if (typing && !tab.StructureHeld) // also with changes: discarding them would build the tab anew under the value
                {
                    tab.StructureHeld = true;
                    _ = RebuildAfterTypingAsync(scope, tab);
                }

                continue;
            }

            tab.UseStructure(details); // also drops an empty tracker of the old structure
            tab.StructureVersion++;
        }

        return (stale.Distinct().ToList(), false);
    }

    /// <summary>Whether the tab holds a value that is no pending change yet: in a cell being edited, or typed in its form or LOB editor.</summary>
    private async Task<bool> IsTypedInAsync(ConnectionScope scope, TableTab tab) =>
        await TypingInAsync(PageOf(tab)) || ShellOf(scope).HasTypedValues(tab);

    /// <summary>How often a tab that waits for a value being typed asks its page again.</summary>
    internal static readonly TimeSpan TypingRecheck = TimeSpan.FromSeconds(1);

    /// <summary>Returns once <paramref name="typing"/> says no: what would end a value being typed waits for it.</summary>
    public async Task WhenNotTypingAsync(Func<Task<bool>> typing)
    {
        do
        {
            await Task.Delay(TypingRecheck, _time);
        }
        while (await typing());
    }

    /// <summary>
    /// The tab takes the new structure once no value is being typed in it: Esc reports nothing, so its page is asked. A value that became
    /// a pending change holds the old structure on, as any other does. Never throws: nobody waits for it.
    /// </summary>
    private async Task RebuildAfterTypingAsync(ConnectionScope scope, TableTab tab)
    {
        try
        {
            await WhenNotTypingAsync(async () =>
                tab.StructureStale && ShellOf(scope).FindWorkspace(tab.WorkspaceId)?.TableTabs.Contains(tab) == true && await IsTypedInAsync(scope, tab));

            tab.StructureHeld = false;
            ShellOf(scope).NotifyChanged(); // the tab drops its old structure with it
        }
        catch (Exception ex)
        {
            tab.StructureHeld = false;
            logger.LogError(ex, "A tab did not take its new structure after a value was typed in it");
        }
    }

    /// <summary>
    /// Other workspaces of the same connection with an open write transaction, and the tables they wrote to (newest
    /// statements of grid and SQL alike). DDL on one of those tables either fails (ORA-00054) or – ALTER TABLE … ADD – waits
    /// until that transaction ends and cannot be cancelled meanwhile (ADR 0019); the DDL confirmation says so beforehand.
    /// </summary>
    public IReadOnlyList<OtherWriter> OtherWriters(Guid workspaceId)
    {
        var connection = shell.FindWorkspace(workspaceId)?.ConnectionId;
        return shell.AllWorkspaces
            .Where(w => w.ConnectionId == connection && w.WorkspaceId != workspaceId)
            .Select(w => (w.WorkspaceId, Summary: editing.SummaryOf(w)))
            .Where(w => w.Summary.Transaction?.Mode == TransactionMode.ReadWrite)
            .Select(w => new OtherWriter(WorkspaceName(w.WorkspaceId), TablesOf(w.Summary.Actions)))
            .ToList();
    }

    /// <summary>
    /// After DDL failed on a locked table (the schema path did not start ALTER TABLE, or DROP and the like got ORA-00054):
    /// the table the statement changes and who holds locks on it – read on the explorer session, which needs read access
    /// to V$LOCKED_OBJECT and V$SESSION. Null if the failure is no lock problem or the table is not in the schema.
    /// </summary>
    public async Task<TableLock?> LockOfAsync(ConnectionScope scope, string statement, DatabaseException failure)
    {
        if (!(failure.InnerException is TableBusyException || failure.ErrorCode == "ORA-00054")
            || scope.Active.Schema is not { } schema
            || SqlScript.DdlTableOf(statement) is not { } reference
            || SqlCompletion.Resolve(schema, reference) is not { } table)
        {
            return null;
        }

        var holders = await shell.RunDbAsync(logger, scope.Active, () => schema.GetLockHoldersAsync(table.Ref, CancellationToken.None));
        return new TableLock(table.Ref, holders.Value);
    }

    /// <summary>The tables the writes changed – the target of each DML, as the SQL editor reads it.</summary>
    private static IReadOnlyList<string> TablesOf(IEnumerable<WriteAction> actions) =>
        actions.SelectMany(a => a.Statements)
            .Select(s => SqlScript.Analyze(s.Sql).Tables.FirstOrDefault(t => t.Depth == 0)?.Name)
            .OfType<string>()
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Records hold lists, so record equality compares references; the JSON form compares what they say.</summary>
    private static bool SameStructure(TableDetails a, TableDetails b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

}
