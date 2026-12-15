using FerretSharp.Core.Audit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>Another connection a designer change may go to (WP-105), with what was found there and how a run went.</summary>
public sealed class RolloutTarget(ConnectionProfile profile, bool suggested, ChangeReach changeReach)
{
    private bool? _chosen;

    public ConnectionProfile Profile { get; } = profile;

    /// <summary>
    /// The connection the designer runs the change on, going along before its first run (WP-118): ticked for good, planned
    /// by the designer (never checked here), run first – the others start only once it ran through.
    /// </summary>
    public bool IsSource { get; init; }

    /// <summary>The workspace it runs in (the source's: the designer's tab); null for the active workspace there.</summary>
    public Guid? Workspace { get; init; }

    /// <summary>
    /// Another connection to the source's own table – same database, same schema (another user, a copy): planned before
    /// the source ran (WP-118), or against details cached there before it ran (the bar), it would run the change a second
    /// time (review WP-118, a swap of two names would swap them back). Never ticked, never checked, never run.
    /// </summary>
    public bool SourceTable { get; init; }

    /// <summary>
    /// The change went there last time from this group, or – chosen never yet – it is in the group of the connection the change
    /// ran on (decision of the user: remembered per group, a project may spread over two groups).
    /// </summary>
    public bool Suggested { get; } = suggested;

    /// <summary>
    /// Ticked: the user's choice, else the suggestion – a suggested connection where the change extends and has statements to
    /// run (a changing one comes with the release, decision of the user 2026-12-06). Not checked yet, the change itself decides.
    /// Nothing to run there (done, a conflict): never ticked – also not after a run made it so (E2E).
    /// </summary>
    public bool Chosen => IsSource || !SourceTable && Check is null or { CanRun: true }
                          && (_chosen ?? (Suggested && (Check is null ? changeReach == ChangeReach.Extending : Check.Reach == ChangeReach.Extending)));

    /// <summary>The user ticked or unticked it; the suggestion no longer decides.</summary>
    public void Choose(bool chosen) => _chosen = chosen;

    /// <summary>The user unticked it: it is forgotten for the group after a run (decision of the user, review WP-105).</summary>
    public bool Unticked => _chosen == false;

    /// <summary>What the last check found there; null while not checked (not connected).</summary>
    public RolloutCheck? Check { get; internal set; }

    /// <summary>Why the last check failed; null if it did not.</summary>
    public string? CheckError { get; internal set; }

    public bool Checking { get; internal set; }

    /// <summary>The open write transaction of the workspace there is rolled back first (asked in its row).</summary>
    public bool RollBack { get; set; }

    /// <summary>Its DDL is shown.</summary>
    public bool Expanded { get; set; }

    /// <summary>The statement running there; null while none.</summary>
    public string? Running { get; internal set; }

    public DateTimeOffset Started { get; internal set; }

    /// <summary>The workspace the run there goes on (its session is the one "Disconnect session" gives up).</summary>
    public Guid RunningIn { get; internal set; }

    /// <summary>The open transaction there is being rolled back before the DDL.</summary>
    public bool RollingBack { get; internal set; }

    /// <summary>How the last run there went; null if none ran.</summary>
    public DdlRunResult? Result { get; internal set; }
}

/// <summary>
/// A designer change offered for other connections (WP-105) in its table tab, with the schema its connection showed when
/// it ran – the schema the change's tables map from (<see cref="RolloutPlanner.TargetOf"/>), not the one shown at the click
/// (review WP-105).
/// </summary>
public sealed record RolloutOffer(TableChange Change, string SourceSchema);

/// <summary>
/// The designer's own run when the change goes to other connections before its first run (WP-118): the plan it shows, run
/// in its tab's workspace, and what it does before the schema is reloaded and after the run – as with its own "Run".
/// </summary>
/// <param name="Warnings">The designer's warnings, shown in the row.</param>
/// <param name="Notes">What its confirmation repeats (code using a dropped column, WP-40).</param>
/// <param name="Ended">How the run ended, told before the schema is reloaded (<c>DdlDraftPanel.Ended</c>).</param>
/// <param name="After">After the run, succeeded or not (<c>DdlDraftPanel.OnRan</c>/<c>OnFailed</c>).</param>
/// <param name="Valid">
/// The designer still shows these steps: false once it is gone or its draft changed – the dialog is not modal over a tab in
/// a window of its own (review WP-118). Null: always.
/// </param>
public sealed record RolloutSource(Guid WorkspaceId, IReadOnlyList<DdlStep> Steps, IReadOnlyList<string> Warnings, IReadOnlyList<string> Notes,
    Action<DdlRunResult>? Ended, Func<DdlRunResult, Task>? After, Func<bool>? Valid = null);

/// <summary>One designer change on its way to other connections: the dialog's state.</summary>
/// <param name="SourceSchema">The schema the connection of the change shows (<see cref="RolloutPlanner.TargetOf"/>).</param>
public sealed class RolloutSession(TableChange change, ConnectionProfile source, string sourceSchema, IReadOnlyList<RolloutTarget> targets)
{
    /// <summary>The source going along before its first run (WP-118); null when the change ran there already.</summary>
    public RolloutTarget? Upfront { get; init; }

    /// <summary>What the source does around its run (<see cref="Upfront"/>).</summary>
    public RolloutSource? SourceRun { get; init; }

    /// <summary>The tab the dialog was opened from: after a run it is shown again (WP-118, decision of the user).</summary>
    public WorkspaceTab? Origin { get; init; }

    /// <summary>The source first, if it goes along, then the other connections.</summary>
    public IEnumerable<RolloutTarget> All => Upfront is { } source ? Targets.Prepend(source) : Targets;

    /// <summary>
    /// The workspaces "Unlock …" of the dialog asked for: what is unlocked of them after a run, or when the dialog closes, is
    /// locked again – one unlocked before stays so (WP-118, decision of the user).
    /// </summary>
    internal HashSet<Guid> Unlocking { get; } = [];

    public TableChange Change { get; } = change;

    public ConnectionProfile Source { get; } = source;

    public string SourceSchema { get; } = sourceSchema;

    /// <summary>The other connections: those of the change's group first, the rest after them.</summary>
    public IReadOnlyList<RolloutTarget> Targets { get; } = targets;

    /// <summary>A run is going on: the dialog cannot be closed (its progress, cancel and failures are there).</summary>
    public bool Running { get; internal set; }

    /// <summary>
    /// The targets the confirmation lists, each with the plan it showed; null while not confirming. Only these run, and only
    /// with that plan (review WP-105: a target connected and checked while the user read the list ran unread).
    /// </summary>
    public IReadOnlyList<(RolloutTarget Target, RolloutCheck Check)>? Confirmed { get; internal set; }
}

/// <summary>
/// Brings a change of the table designer to other connections (WP-105, ADR 0061): it opens with the change after it ran,
/// checks every connected target – its table read through the explorer session there, counted in its active workspace –
/// and runs the ticked ones one after the other, each through the schema path in its active workspace (as the schema
/// comparison does, WP-83): one failing stops only its own statements. Lives as long as the app, so the dialog survives
/// switching connections; the shell and its lifecycle come with each call (they belong to the window).
/// </summary>
public sealed class RolloutService(ConnectionManager connections, ConnectionHub hub, ConnectionGroups groups, AuditTemplateSource audits,
    AppSettingsService settings, ILogger<RolloutService> logger)
{
    private CancellationTokenSource _session = new();
    private CancellationTokenSource? _run;

    /// <summary>The changes that ran on at least one other connection (their offer in the tab goes); weak, the tab holds them.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableChange, object> _ran = [];

    /// <summary>The change on its way; null while the dialog is closed.</summary>
    public RolloutSession? Current { get; private set; }

    /// <summary>Something in <see cref="Current"/> changed (on the UI thread).</summary>
    public event Action? Changed;

    /// <summary>
    /// Opens the dialog for <paramref name="change"/>, which ran on <paramref name="source"/> (showing <paramref name="sourceSchema"/>).
    /// The other connections come in the order of the groups, the change's own group first.
    /// </summary>
    /// <param name="origin">The tab it is opened from, shown again after a run.</param>
    /// <param name="upfront">
    /// The designer's own run, when the change goes along before its first run (WP-118): the source then is the first row,
    /// ticked for good, and runs first.
    /// </param>
    /// <returns>False while a run goes on: the dialog stays with it.</returns>
    public bool Open(TableChange change, ConnectionProfile source, string sourceSchema, WorkspaceTab? origin = null, RolloutSource? upfront = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(source);
        if (Current is { Running: true })
        {
            return false;
        }

        _session.Cancel();
        _session.Dispose();
        _session = new CancellationTokenSource();
        var remembered = groups.RolloutTargetsOf(source.Group);
        var others = connections.Profiles.Where(p => p.Id != source.Id).ToList();
        var own = groups.Of(others).Where(g => ConnectionSearch.SameGroup(g.Name, source.Group)).SelectMany(g => g.Profiles);
        var rest = groups.Of(others).Where(g => !ConnectionSearch.SameGroup(g.Name, source.Group)).SelectMany(g => g.Profiles);
        var reach = change.Reach;
        var targets = own.Concat(rest)
            .Select(p => new RolloutTarget(p, remembered?.Contains(p.Id) ?? ConnectionSearch.SameGroup(p.Group, source.Group), reach)
            {
                SourceTable = SameTable(p, source),
            })
            .ToList();
        var first = upfront is null
            ? null
            : new RolloutTarget(source, suggested: true, reach)
            {
                IsSource = true,
                Workspace = upfront.WorkspaceId,
                Check = new RolloutCheck(RolloutState.ToDo, upfront.Steps, [], upfront.Warnings, [], [], reach),
            };
        var replaced = Current;
        Current = new RolloutSession(change, source, sourceSchema, targets) { Upfront = first, SourceRun = upfront, Origin = origin };
        // Opened anew over an open dialog (from a tab in a window of its own): what that one unlocked is still to be locked
        // again (review WP-118).
        Current.Unlocking.UnionWith(replaced?.Unlocking ?? []);
        Changed?.Invoke();
        return true;
    }

    /// <summary>The same table as the source's: same database address and shown schema (review WP-118).</summary>
    private static bool SameTable(ConnectionProfile profile, ConnectionProfile source) =>
        profile.Address == source.Address && string.Equals(profile.EffectiveSchema, source.EffectiveSchema, StringComparison.Ordinal);

    /// <summary>
    /// Closes the dialog; not while it runs. Checks still going on are dropped; what its "Unlock …" unlocked is locked
    /// again (WP-118).
    /// </summary>
    public async Task CloseAsync(WorkspaceLifecycle lifecycle)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        if (Current is not { Running: false } session)
        {
            return;
        }

        _session.Cancel();
        Current = null;
        Changed?.Invoke();
        await LockAgainAsync(session, lifecycle);
    }

    /// <summary>
    /// "Unlock …" of a row: the shell's question for the workspace there (<see cref="WorkspaceLifecycle.RequestUnlock"/>),
    /// remembered to be locked again after the run (WP-118).
    /// </summary>
    public void RequestUnlock(WorkspaceLifecycle lifecycle, Guid workspaceId)
    {
        ArgumentNullException.ThrowIfNull(lifecycle);
        if (Current is { Running: false } session && hub.OwnerOf(workspaceId) is { } scope && !scope.Workspaces.IsWritable(workspaceId))
        {
            session.Unlocking.Add(workspaceId);
        }

        lifecycle.RequestUnlock(workspaceId);
    }

    /// <summary>Locks again what the dialog unlocked and is unlocked still (<see cref="RolloutSession.Unlocking"/>).</summary>
    private async Task LockAgainAsync(RolloutSession session, WorkspaceLifecycle lifecycle)
    {
        var unlocked = session.Unlocking.ToList();
        session.Unlocking.Clear();
        foreach (var id in unlocked)
        {
            if (hub.OwnerOf(id) is { } scope && scope.Workspaces.IsUnlocked(id))
            {
                await lifecycle.LockAsync(id);
            }
        }
    }

    /// <summary>
    /// Back to the tab the dialog was opened from (WP-118, decision of the user): the source table's tab in its workspace –
    /// a new table's once it exists –, else that tab itself; in the window of the source connection.
    /// </summary>
    private void ShowOrigin(RolloutSession session)
    {
        if (session.Origin is not { } origin || hub.OwnerOf(origin.WorkspaceId) is not { } scope
            || hub.WindowOf(scope) is not { Controller.State: { } shell } window || shell.FindWorkspace(origin.WorkspaceId) is not { } workspace)
        {
            return;
        }

        // The tab itself while open (a time travel or watched tab of the table may come first, review WP-118); a new table's
        // designer tab gave way to its table tab.
        var tab = workspace.Tabs.Contains(origin)
            ? origin
            : workspace.Tabs.OfType<TableTab>().FirstOrDefault(t => t.Table.Ref == session.Change.Table && t.TimeTravel is null && t.Watch is null);
        window.ShowWorkspace(scope, origin.WorkspaceId);
        if (tab is not null)
        {
            shell.ActivateTab(tab, showExplorer: true);
        }
    }

    /// <summary>The scope of a target that can be read and run on: connected, not lost, its schema loaded.</summary>
    public ConnectionScope? Ready(RolloutTarget target) =>
        hub.Find(target.Profile.Id) is { Active: { IsConnected: true, Lost: null, Schema: not null } } scope ? scope : null;

    /// <summary>
    /// Checks every target that is connected and not checked yet, one after the other within this call – a call while
    /// another one goes on skips what that one checks (<see cref="RolloutTarget.Checking"/>), so targets connected meanwhile
    /// may be checked alongside. A failed check waits for "Check again". Not while it runs or the confirmation is open.
    /// </summary>
    public async Task CheckAllAsync(ShellState shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (Current is not { Running: false, Confirmed: null } session)
        {
            return; // while the confirmation is read, the list stays as it is
        }

        foreach (var target in session.Targets.Where(t => t.Check is null && t.CheckError is null && !t.Checking && Ready(t) is not null).ToList())
        {
            if (!ReferenceEquals(session, Current) || session.Running || session.Confirmed is not null)
            {
                return;
            }

            // Another call may have checked it meanwhile – one per render of the dialog (review 3.75.0, A4).
            if (target.Check is null && target.CheckError is null)
            {
                await CheckAsync(shell, target);
            }
        }
    }

    /// <summary>
    /// Reads the table there and plans the change for it (<see cref="RolloutPlanner"/>): the explorer session reads the
    /// structure, the active workspace counts what the plan needs to know (without one, the plan only warns).
    /// </summary>
    public async Task CheckAsync(ShellState shell, RolloutTarget target)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(target);
        if (Current is not { } session || target.IsSource || target.SourceTable || Ready(target) is not { Active.Schema: { } schema } scope || target.Checking)
        {
            return;
        }

        // Ends with the dialog, and when the connection there is lost or reads another schema: a check waiting for the
        // cached schema's comparison with the database would wait for good (review WP-105). Checked again once ready.
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        var active = scope.Active;
        void OnActiveChanged()
        {
            if (active.Lost is not null || !ReferenceEquals(active.Schema, schema))
            {
                try
                {
                    watch.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        active.Changed += OnActiveChanged;
        try
        {
            await CheckWithAsync(shell, session, target, scope, schema, watch.Token);
        }
        finally
        {
            active.Changed -= OnActiveChanged;
        }
    }

    private async Task CheckWithAsync(ShellState shell, RolloutSession session, RolloutTarget target, ConnectionScope scope, SchemaCache schema,
        CancellationToken token)
    {
        (target.Checking, target.CheckError) = (true, null);
        Changed?.Invoke();
        var table = RolloutPlanner.TargetOf(session.Change, session.SourceSchema, schema.Owner);
        var audit = session.Change.Audit ? audits.For(target.Profile) : null;
        var read = await shell.RunDbAsync(logger, scope.Active, () => ReadAsync(schema, session.Change, table, audit, token), token);
        if (read.Value is { } found)
        {
            var createAudit = settings.Current.CreateAuditTables;
            var workspace = shell.ActiveWorkspaceOf(scope.Id)?.WorkspaceId;
            var facts = found.Table is { } details
                ? await CountAsync(shell, scope, workspace, details, RolloutPlanner.Questions(session.Change, found), token)
                : DataFacts.None;
            var auditFacts = found.Audit?.State.AuditTable is { } auditTable
                ? await CountAsync(shell, scope, workspace, auditTable, RolloutPlanner.AuditQuestions(session.Change, found, createAudit), token)
                : DataFacts.None;
            target.Check = RolloutPlanner.Check(session.Change, found, facts, auditFacts, createAudit);
        }
        else if (read.Error is { } error)
        {
            target.CheckError = error.Display;
        }

        target.Checking = false;
        if (ReferenceEquals(session, Current))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>What the plan needs from the schema there, through its explorer session (the schema cache).</summary>
    private static async Task<RolloutRead> ReadAsync(SchemaCache schema, TableChange change, TableRef table, AuditTemplateLoad? audit, CancellationToken token)
    {
        // Lists shown from the cache (WP-47) wait for their check against the database, as DDL does: a table created
        // since would be "missing", a new one planned again (review WP-105).
        await schema.WhenCheckedAsync(token);
        var taken = schema.Tables.Select(t => t.Synonym?.Name ?? t.Name).Concat(schema.PlSqlObjects.Select(u => u.Name)).ToList();
        var referenced = new Dictionary<TableRef, TableDetails>();
        foreach (var foreignKey in change.Draft.AddedConstraints.Where(c => c.References is not null))
        {
            var reference = foreignKey.References!.Owner == change.Table.Owner ? foreignKey.References with { Owner = table.Owner } : foreignKey.References;
            if (!referenced.ContainsKey(reference) && schema.Find(reference) is { } summary)
            {
                referenced[reference] = await schema.GetDetailsAsync(summary, token);
            }
        }

        var auditRead = audit is null ? null : new RolloutAudit(audit.Template, [.. audit.Errors], AuditState.None);
        if (audit?.Template is { } template)
        {
            auditRead = auditRead! with { State = await AuditLoader.LoadAsync(schema, template.NamesFor(table), token) };
        }

        if (schema.Find(table) is not { Kind: TableKind.Table, Synonym: null } found)
        {
            // A new table goes where its schema puts tables (WP-67): the suggestion comes from the schema.
            var tablespaces = change.Created is null ? Tablespaces.None : await schema.GetTablespacesAsync(table with { Name = "" }, token);
            return new RolloutRead(table, null, [], [], [], SchemaNames.None, tablespaces, referenced, taken) { Audit = auditRead };
        }

        var details = await schema.GetDetailsAsync(found, token);
        var constraints = await schema.GetConstraintsAsync(table, token);
        var indexes = await schema.GetIndexesAsync(table, token);
        var elsewhere = await schema.GetNamesElsewhereAsync(table, token) ?? SchemaNames.None;
        var spaces = await schema.GetTablespacesAsync(table, token);
        var incoming = schema.IncomingOf(table).Where(f => f.Source == FkSource.Declared).ToList();
        return new RolloutRead(table, details, constraints, indexes, incoming, elsewhere, spaces, referenced, taken) { Audit = auditRead };
    }

    /// <summary>Counts in the active workspace there, through the read path; what cannot be counted stays unknown (the plan warns).</summary>
    private async Task<DataFacts> CountAsync(ShellState shell, ConnectionScope scope, Guid? workspace, TableDetails table, IReadOnlyList<DataQuestion> questions,
        CancellationToken token)
    {
        if (questions.Count == 0 || workspace is not { } id)
        {
            return DataFacts.None;
        }

        var counted = await shell.RunDbAsync(logger, scope.Active, async () =>
        {
            var data = await scope.Workspaces.GetDataAsync(id, token);
            return await TableDesign.CountAsync(data, table, questions, token);
        }, token);
        return counted.Value ?? DataFacts.None;
    }

    /// <summary>
    /// Why the target cannot run now, or null if it can: not connected, nothing to run, its active workspace locked (Prod
    /// not unlocked), an open write transaction not to be rolled back.
    /// </summary>
    public RolloutBlock? BlockOf(ShellState shell, WorkspaceLifecycle lifecycle, RolloutTarget target)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(target);
        if (target.SourceTable)
        {
            return RolloutBlock.NothingToRun; // the source runs it there
        }

        if (Ready(target) is not { } scope)
        {
            return RolloutBlock.NotConnected;
        }

        if (target is { IsSource: true, Result: not null })
        {
            return RolloutBlock.NothingToRun; // it ran: again it would repeat what ran there (E2E WP-118) – the designer goes on
        }

        if (target.IsSource && Current?.SourceRun?.Valid is { } valid && !valid())
        {
            return RolloutBlock.Stale;
        }

        if (target.Checking)
        {
            return RolloutBlock.Checking; // its plan is about to change: neither confirmed nor run with the old one (review WP-105)
        }

        if (target.Check is not { CanRun: true })
        {
            return RolloutBlock.NothingToRun;
        }

        if (WorkspaceOf(shell, target, scope) is not { } workspace)
        {
            return RolloutBlock.NotConnected; // its workspaces are not there yet, a moment after connecting – or the source's closed
        }

        if (!scope.Workspaces.IsWritable(workspace.WorkspaceId))
        {
            return RolloutBlock.Locked;
        }

        return lifecycle.OpenTransactionOf(workspace.WorkspaceId) is not null && !target.RollBack ? RolloutBlock.OpenTransaction : null;
    }

    /// <summary>The workspace the target runs in: the source's own (the designer's tab), else the active one there.</summary>
    public static WorkspaceTabs? WorkspaceOf(ShellState shell, RolloutTarget target, ConnectionScope scope)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(scope);
        return target.Workspace is { } id ? shell.FindWorkspace(id) : shell.ActiveWorkspaceOf(scope.Id);
    }

    /// <summary>
    /// The ticked targets that can run now, in the order of the list, the source first – none while the source going along
    /// cannot run or after it failed: it is the reference (WP-118, decision of the user). Once it ran through, the others
    /// may still go, as after the designer's own run.
    /// </summary>
    public IReadOnlyList<RolloutTarget> Runnable(ShellState shell, WorkspaceLifecycle lifecycle)
    {
        if (Current is not { } session
            || (session.Upfront is { } source && source.Result is not { Succeeded: true } && BlockOf(shell, lifecycle, source) is not null))
        {
            return [];
        }

        return [.. session.All.Where(t => t.Chosen && BlockOf(shell, lifecycle, t) is null)];
    }

    /// <summary>Opens the confirmation: what can run now, with its plan, is what the run may do (<see cref="RolloutSession.Confirmed"/>).</summary>
    public void Confirm(ShellState shell, WorkspaceLifecycle lifecycle)
    {
        if (Current is not { Running: false } session)
        {
            return;
        }

        var runnable = Runnable(shell, lifecycle);
        session.Confirmed = runnable.Count == 0 ? null : [.. runnable.Select(t => (t, t.Check!))];
        Changed?.Invoke();
    }

    /// <summary>Back from the confirmation to the list.</summary>
    public void Unconfirm()
    {
        if (Current is { Running: false, Confirmed: not null } session)
        {
            session.Confirmed = null;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The connections to remember for the group after a run (review WP-105, decisions of the user): only for a change that
    /// extends – one that changes is chosen case by case –; the ticked ones, and those remembered (or, never chosen, of the
    /// group) that could not run now (not connected, done there, a conflict) unless the user unticked them – unticking forgets.
    /// </summary>
    private static IReadOnlyList<Guid>? ToRemember(RolloutSession session) =>
        session.Change.Reach != ChangeReach.Extending
            ? null
            : [.. session.Targets.Where(t => t.Chosen || (t.Suggested && !t.Unticked && t.Check is not { CanRun: true })).Select(t => t.Profile.Id)];

    /// <summary>
    /// Runs the change on the ticked targets that can run, one after the other – each in its active workspace through the
    /// schema path, after rolling back its open write transaction where its row said so. A failure stops only that target's
    /// statements; cancelling stops the statement running and starts no further target. Each target is checked again after
    /// its run. Only what the confirmation listed runs, with the plan it showed (<see cref="Confirm"/>). The choice is
    /// remembered for the group (<see cref="ToRemember"/>). A source going along (WP-118) runs first, in its own workspace,
    /// with the designer's callbacks; unless it ran through, no other target starts. Afterwards what the dialog unlocked is
    /// locked again, and the tab it was opened from is shown (decisions of the user).
    /// </summary>
    /// <returns>The targets that ran, each with its <see cref="RolloutTarget.Result"/>.</returns>
    public async Task<IReadOnlyList<RolloutTarget>> RunAsync(ShellState shell, WorkspaceLifecycle lifecycle)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(lifecycle);
        if (Current is not { Running: false, Confirmed: { } confirmed } session)
        {
            return [];
        }

        // Running before the first await: a second click meanwhile starts no second run (review WP-105).
        var runnable = confirmed.Where(c => c.Target.Chosen).ToList();
        var remember = ToRemember(session);
        (session.Running, session.Confirmed) = (true, null);
        using var run = _run = new CancellationTokenSource();
        Changed?.Invoke();
        var ran = new List<RolloutTarget>();
        try
        {
            // Remembered once something may go there: with a source going along only after it ran through – in this run or
            // an earlier one of the dialog (review WP-118).
            if (remember is not null && session.Upfront is null or { Result.Succeeded: true })
            {
                await groups.SetRolloutTargetsAsync(session.Source.Group, remember);
            }

            foreach (var (target, plan) in runnable)
            {
                // The source is the reference: failed, cancelled or not run, no other target starts (WP-118).
                if (session.Upfront is { } source && !target.IsSource && source.Result is not { Succeeded: true })
                {
                    break;
                }

                // The plan the confirmation showed, checked before each target: another one may have been checked meanwhile.
                if (run.IsCancellationRequested || !ReferenceEquals(target.Check, plan) || Ready(target) is not { } scope
                    || WorkspaceOf(shell, target, scope) is not { } workspace || BlockOf(shell, lifecycle, target) is not null)
                {
                    continue;
                }

                var discard = target.RollBack ? lifecycle.OpenTransactionOf(workspace.WorkspaceId)?.Workspace : null;
                var statements = plan.Steps.Where(s => s.IsExecutable).Select(s => s.Sql).ToList();
                (target.Result, target.RunningIn, target.RollingBack) = (null, workspace.WorkspaceId, discard is not null);
                (target.Running, target.Started) = (discard is null ? statements[0] : "ROLLBACK", DateTimeOffset.Now);
                Changed?.Invoke();
                target.Result = await lifecycle.Statements.RunDdlAsync(workspace.WorkspaceId, statements, discard, statement =>
                {
                    (target.Running, target.Started, target.RollingBack) = (statement, DateTimeOffset.Now, false);
                    Changed?.Invoke();
                }, target.IsSource ? Told(session.SourceRun?.Ended) : null, run.Token);
                (target.Running, target.RollBack, target.RollingBack) = (null, false, false);
                ran.Add(target);
                Changed?.Invoke();
                if (!target.IsSource)
                {
                    await CheckAsync(shell, target);
                    continue;
                }

                if (session.SourceRun?.After is { } after)
                {
                    try
                    {
                        await after(target.Result!); // the designer closes, or stays with the rest of its draft
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogError(e, "The designer failed after the run of {Table} on {Source}", session.Change.Table, session.Source.Name);
                    }
                }

                if (remember is not null && target.Result is { Succeeded: true })
                {
                    await groups.SetRolloutTargetsAsync(session.Source.Group, remember);
                }
            }
        }
        finally
        {
            foreach (var (target, _) in runnable)
            {
                target.Running = null;
            }

            // Taken only once a statement ran somewhere – not after a rollback that failed, a refusal or a cancel before
            // the first one (review WP-105).
            if (ran.Any(t => !t.IsSource && t.Result is { Ran.Count: > 0 }))
            {
                _ran.AddOrUpdate(session.Change, true);
            }

            session.Running = false;
            _run = null;
            Changed?.Invoke();
            // Also after a failure in between: Prod unlocked here stays unlocked otherwise (review WP-118).
            await LockAgainAsync(session, lifecycle);
            ShowOrigin(session);
        }

        return ran;
    }

    /// <summary>The designer's <see cref="RolloutSource.Ended"/>, logged instead of breaking off the run when it throws.</summary>
    private Action<DdlRunResult>? Told(Action<DdlRunResult>? ended) => ended is null ? null : result =>
    {
        try
        {
            ended(result);
        }
        catch (Exception e)
        {
            logger.LogError(e, "The designer failed on the end of its run");
        }
    };

    /// <summary>
    /// The change ran on at least one other connection (succeeded or not): its offer in the tab is taken. A source going
    /// along does not count (WP-118): run there alone, the offer stays.
    /// </summary>
    public bool HasRun(TableChange change) => _ran.TryGetValue(change, out _);

    /// <summary>Cancels the statement running; no further target starts.</summary>
    public void Cancel() => _run?.Cancel();
}

/// <summary>Why a target cannot run now (<see cref="RolloutService.BlockOf"/>).</summary>
public enum RolloutBlock
{
    NotConnected,

    /// <summary>It is being checked (again): its plan is about to change.</summary>
    Checking,

    NothingToRun,

    /// <summary>The active workspace there is locked (Prod not unlocked, a read-only profile).</summary>
    Locked,

    /// <summary>The workspace there has an open write transaction, and its row does not say to roll it back.</summary>
    OpenTransaction,

    /// <summary>The source's designer is gone or shows another plan than the one taken (review WP-118).</summary>
    Stale,
}
