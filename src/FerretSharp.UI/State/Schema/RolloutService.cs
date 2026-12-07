using FerretSharp.Core.Audit;
using FerretSharp.Core.Connections;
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
    /// The change went there last time from this group, or – chosen never yet – it is in the group of the connection the change
    /// ran on (decision of the user: remembered per group, a project may spread over two groups).
    /// </summary>
    public bool Suggested { get; } = suggested;

    /// <summary>
    /// Ticked: the user's choice, else the suggestion – a suggested connection where the change extends and has statements to
    /// run (a changing one comes with the release, decision of the user 2026-12-06). Not checked yet, the change itself decides.
    /// Nothing to run there (done, a conflict): never ticked – also not after a run made it so (E2E).
    /// </summary>
    public bool Chosen => Check is null or { CanRun: true }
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

/// <summary>One designer change on its way to other connections: the dialog's state.</summary>
/// <param name="SourceSchema">The schema the connection of the change shows (<see cref="RolloutPlanner.TargetOf"/>).</param>
public sealed class RolloutSession(TableChange change, ConnectionProfile source, string sourceSchema, IReadOnlyList<RolloutTarget> targets)
{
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
    public void Open(TableChange change, ConnectionProfile source, string sourceSchema)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(source);
        if (Current is { Running: true })
        {
            return;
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
            .Select(p => new RolloutTarget(p, remembered?.Contains(p.Id) ?? ConnectionSearch.SameGroup(p.Group, source.Group), reach))
            .ToList();
        Current = new RolloutSession(change, source, sourceSchema, targets);
        Changed?.Invoke();
    }

    /// <summary>Closes the dialog; not while it runs. Checks still going on are dropped.</summary>
    public void Close()
    {
        if (Current is not { Running: false })
        {
            return;
        }

        _session.Cancel();
        Current = null;
        Changed?.Invoke();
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
        if (Current is not { } session || Ready(target) is not { Active.Schema: { } schema } scope || target.Checking)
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
        if (Ready(target) is not { } scope)
        {
            return RolloutBlock.NotConnected;
        }

        if (target.Checking)
        {
            return RolloutBlock.Checking; // its plan is about to change: neither confirmed nor run with the old one (review WP-105)
        }

        if (target.Check is not { CanRun: true })
        {
            return RolloutBlock.NothingToRun;
        }

        if (shell.ActiveWorkspaceOf(scope.Id) is not { } workspace)
        {
            return RolloutBlock.NotConnected; // its workspaces are not there yet, a moment after connecting
        }

        if (!scope.Workspaces.IsWritable(workspace.WorkspaceId))
        {
            return RolloutBlock.Locked;
        }

        return lifecycle.OpenTransactionOf(workspace.WorkspaceId) is not null && !target.RollBack ? RolloutBlock.OpenTransaction : null;
    }

    /// <summary>The ticked targets that can run now, in the order of the list.</summary>
    public IReadOnlyList<RolloutTarget> Runnable(ShellState shell, WorkspaceLifecycle lifecycle) =>
        Current?.Targets.Where(t => t.Chosen && BlockOf(shell, lifecycle, t) is null).ToList() ?? [];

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
    /// remembered for the group (<see cref="ToRemember"/>).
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
            if (remember is not null)
            {
                await groups.SetRolloutTargetsAsync(session.Source.Group, remember);
            }

            foreach (var (target, plan) in runnable)
            {
                // The plan the confirmation showed, checked before each target: another one may have been checked meanwhile.
                if (run.IsCancellationRequested || !ReferenceEquals(target.Check, plan) || Ready(target) is not { } scope
                    || shell.ActiveWorkspaceOf(scope.Id) is not { } workspace || BlockOf(shell, lifecycle, target) is not null)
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
                }, null, run.Token);
                (target.Running, target.RollBack, target.RollingBack) = (null, false, false);
                ran.Add(target);
                Changed?.Invoke();
                await CheckAsync(shell, target);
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
            if (ran.Any(t => t.Result is { Ran.Count: > 0 }))
            {
                _ran.AddOrUpdate(session.Change, true);
            }

            session.Running = false;
            _run = null;
            Changed?.Invoke();
        }

        return ran;
    }

    /// <summary>The change ran on at least one other connection (succeeded or not): its offer in the tab is taken.</summary>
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
}
