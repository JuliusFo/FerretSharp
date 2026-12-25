using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>A proposal of an agent waiting for the user (WP-99 M3): for the workspace that was active when it came.</summary>
public sealed record AgentProposalView(AgentProposal Proposal, string ConnectionName, Guid WorkspaceId, string WorkspaceName);

/// <summary>
/// What agents do in the window (WP-99 M3, ADR 0058), on the UI thread: a table tab, SQL in a new editor tab, a proposal the
/// user accepts or not. The toolbox checked the request against the schema; this decides what depends on the window – the
/// connection's active workspace, its lock and pending changes, how many tabs agents opened. Messages to the agent are English
/// (they go into the tool's answer); the user gets a notice for everything an agent did.
/// </summary>
public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// How long reading the rows of an accepted proposal may take (review of WP-99 M3: over a silent VPN it held the
    /// workspace's session without end). Proposal (not confirmed).
    /// </summary>
    public static readonly TimeSpan AgentProposalReadTime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// After the user answered a proposal, the next one waits this long (review of WP-99 M3: an agent could put the dialog up
    /// again at once, until a click went to the wrong button). Proposal (not confirmed).
    /// </summary>
    public static readonly TimeSpan AgentProposalPause = TimeSpan.FromSeconds(10);

    private DateTimeOffset? _agentProposalAnswered;

    /// <summary>The proposal the dialog shows; one at a time.</summary>
    public AgentProposalView? AgentProposal { get; private set; }

    /// <summary>The connection an agent's request is about; null if it names none.</summary>
    public static Guid? ConnectionOf(AgentUiRequest request) => request.Payload switch
    {
        AgentTableRequest table => table.ConnectionId,
        AgentSqlRequest sql => sql.ConnectionId,
        AgentProposal proposal => proposal.ConnectionId,
        _ => null,
    };

    /// <summary>Answers a request of an agent (<see cref="AgentUiInbox"/>) unless the tool gave up on it.</summary>
    public void HandleAgentRequest(AgentUiRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Take())
        {
            return;
        }

        try
        {
            request.Done(request.Payload switch
            {
                AgentTableRequest table => OpenAgentTable(table),
                AgentSqlRequest sql => OpenAgentSql(sql),
                AgentProposal proposal => ShowAgentProposal(proposal),
                _ => throw new AgentException("Unknown request."),
            });
        }
        catch (AgentException ex)
        {
            request.Refuse(ex.Message);
        }
        catch (Exception ex)
        {
            // Taken, the request must be answered: the tool would wait until its time limit (review of WP-99 M3). No details for
            // the agent – they go to the model's provider.
            logger.LogError(ex, "An agent's request to the window failed");
            request.Refuse("FerretSharp could not carry out the request in the window; look there before trying again.");
        }
    }

    private string OpenAgentTable(AgentTableRequest request)
    {
        var (scope, workspace, schema) = AgentTarget(request.ConnectionId);
        CheckAgentTabs();
        var summary = schema.Find(request.Table) ?? throw new AgentException($"{request.Table} is not in the schema the window has loaded.");
        var tab = new TableTab(workspace.WorkspaceId, summary)
        {
            AppliedFilters = request.Filters, Sorts = request.Sorts, FitToStructure = true, FromAgent = true,
        };
        tab.SetFilterRows(request.Filters);
        shell.OpenForAgent(workspace, tab);
        var connection = scope.Active.Profile?.Name ?? "";
        shell.Notify(TextFormat.Format(ShellText.Agent_OpenedTab, summary.DisplayName, connection), on: new(scope.Id));
        return $"Opened {summary.Owner}.{summary.Name} in a new tab of the workspace \"{WorkspaceName(workspace.WorkspaceId)}\"{Where(scope)}; the user is told and looks when they want to.";
    }

    private string OpenAgentSql(AgentSqlRequest request)
    {
        var (scope, workspace, _) = AgentTarget(request.ConnectionId);
        CheckAgentTabs();
        var title = Workspace.FirstFreeName(ShellText.Agent_SqlTabPrefix + " ", workspace.Tabs.OfType<SqlTab>().Select(t => t.Title));
        shell.OpenForAgent(workspace, new SqlTab(workspace.WorkspaceId, title) { Text = request.Sql, FromAgent = true });

        // More than one query is said here: a statement far to the right in the editor is out of sight, "run all" takes it along
        // (deep review 3.84.0 outside input, OA12). The request brings the numbers: no look at the text on this thread.
        var connection = scope.Active.Profile?.Name ?? "";
        shell.Notify(request.Statements > 1 || request.NotQueries > 0
            ? TextFormat.Format(ShellText.Agent_OpenedSqlStatements, connection, title, request.Statements, request.NotQueries)
            : TextFormat.Format(ShellText.Agent_OpenedSql, connection, title), on: new(scope.Id));
        return $"Put the SQL into the new editor tab \"{title}\" of the workspace \"{WorkspaceName(workspace.WorkspaceId)}\"{Where(scope)}; nothing ran. The user is told and looks when they want to.";
    }

    private string ShowAgentProposal(AgentProposal proposal)
    {
        var (scope, workspace, _) = AgentTarget(proposal.ConnectionId);
        if (AgentProfile(scope)?.IsProduction == true)
        {
            throw new AgentException("propose_changes is not available on Prod connections.");
        }

        if (AgentProposal is not null)
        {
            throw new AgentException("Another proposal is waiting for the user's answer; propose again after it.");
        }

        if (_agentProposalAnswered is { } answered && _time.GetUtcNow() - answered < AgentProposalPause)
        {
            throw new AgentException($"The user answered a proposal moments ago; propose again in {AgentProposalPause.TotalSeconds:0} seconds at the earliest.");
        }

        // English for the agent: the answer is built on the UI thread, in the user's language otherwise (E2E M3).
        if (ProposalBlock(workspace.WorkspaceId) is { } why)
        {
            throw new AgentException(why switch
            {
                Block.Locked => "The workspace is read-only (locked) in the window; the user would have to unlock it first.",
                Block.Busy => "The workspace is writing right now; propose again in a moment.",
                _ => "The workspace has pending changes of the user's own; propose again once they wrote or discarded them.",
            });
        }

        AgentProposal = new AgentProposalView(proposal, scope.Active.Profile?.Name ?? "", workspace.WorkspaceId, WorkspaceName(workspace.WorkspaceId));
        shell.NotifyChanged();
        return $"Shown to the user for review ({proposal.Rows.Count} changes of {proposal.Table}). Nothing is pending until they accept; " +
               "writing and commit stay with them. You are not told the outcome.";
    }

    /// <summary>The user said no: nothing happens.</summary>
    public void RejectAgentProposal()
    {
        AgentProposal = null;
        _agentProposalAnswered = _time.GetUtcNow();
        shell.NotifyChanged();
    }

    /// <summary>
    /// The user accepted: the rows of updates and deletes are read on the workspace's session (shown in the status bar with
    /// "Cancel", at most <see cref="AgentProposalReadTime"/>), the table's tab is opened, and the changes become its pending
    /// changes – all or none (a value the grid would refuse, a row that is gone: nothing changes, nothing to undo).
    /// </summary>
    public async Task AcceptAgentProposalAsync()
    {
        if (AgentProposal is not { } view)
        {
            return;
        }

        // A value being typed in the table's own window would be gone: the proposal waits until it is finished.
        foreach (var tab in shell.FindWorkspace(view.WorkspaceId)?.TableTabs.Where(t => t.Table.Ref == view.Proposal.Table).ToList() ?? [])
        {
            if (await TypedInOwnWindowAsync(tab))
            {
                return;
            }
        }

        if (!ReferenceEquals(AgentProposal, view))
        {
            return; // answered by another click meanwhile
        }

        AgentProposal = null;
        _agentProposalAnswered = _time.GetUtcNow();
        shell.NotifyChanged();
        var workspaceId = view.WorkspaceId;
        var proposal = view.Proposal;
        if (shell.FindWorkspace(workspaceId) is null || hub.OwnerOf(workspaceId) is not { } scope || scope.Active.Schema is not { } schema)
        {
            shell.Notify(ShellText.AgentProposal_Gone, level: NoticeLevel.Warning, on: NoticeSource.App);
            return;
        }

        if (AcceptRefusal(scope, workspaceId) is { } why || schema.Find(proposal.Table) is not { } summary)
        {
            shell.Notify(ShellText.AgentProposal_NotApplied, [AcceptRefusal(scope, workspaceId) ?? TextFormat.Format(ShellText.Link_TableMissing, proposal.Table.Name, schema.Owner)], on: new(scope.Id));
            return;
        }

        var imported = await ImportPendingAsync(
            workspaceId,
            AgentProposalReadTime,
            read: limit => shell.RunInBackgroundAsync(
                logger, scope.Active, TextFormat.Format(ShellText.AgentProposal_ReadingLabel, summary.DisplayName), proposal.Rows.Count(r => r.Key is not null),
                ShellText.AgentProposal_ReadingTitle, workspaceId,
                (_, cancel) => ReadProposalRowsAsync(scope, workspaceId, schema, summary, proposal, cancel),
                stopAt: limit), // the limit cancels it like the status bar's button: past it, "Disconnect session" (WP-101)
            cancelled: timedOut => shell.Notify(ShellText.AgentProposal_NotApplied, [timedOut
                ? TextFormat.Format(ShellText.AgentProposal_TookTooLong, AgentProposalReadTime.TotalSeconds.ToString("0", System.Globalization.CultureInfo.CurrentCulture))
                : ShellText.AgentProposal_Cancelled], on: new(scope.Id)),
            explained: _ => false,
            // The rows took a while: the workspace may have been locked, or started writing or committing meanwhile (ui-statements.md),
            // and the connection's switch may have been turned off.
            refusal: found => found.Missing is { } missing ? TextFormat.Format(ShellText.AgentProposal_ColumnGone, missing) : AcceptRefusal(scope, workspaceId),
            refuse: why => shell.Notify(ShellText.AgentProposal_NotApplied, [why], on: new(scope.Id)),
            openTab: _ => shell.OpenTableIn(workspaceId, summary) is { } tab && tab.WorkspaceId == workspaceId ? tab : null,
            details: found => found.Details,
            apply: (tracker, found) => tracker.AllOrNone(t => Apply(t, found.Details, proposal, found.KeyColumns, found.Found)));
        if (imported is not { Result: var problems })
        {
            return;
        }

        if (problems.Count > 0)
        {
            shell.Notify(ShellText.AgentProposal_NotApplied, [.. problems.Take(10)], on: new(scope.Id), masked: ShellText.AgentProposal_NotApplied); // they name keys and values
            return;
        }

        shell.NotifyChanged();
        shell.Notify(TextFormat.Plural(proposal.Rows.Count, ShellText.AgentProposal_AppliedOne, ShellText.AgentProposal_AppliedOther, summary.DisplayName), on: new(scope.Id));
    }

    /// <summary>What reading the rows of a proposal found; <c>Missing</c> names a column the table no longer has.</summary>
    private sealed record ProposalRows(TableDetails Details, IReadOnlyList<int> KeyColumns, IReadOnlyList<RowData> Found, string? Missing);

    private static async Task<ProposalRows> ReadProposalRowsAsync(
        ConnectionScope scope, Guid workspaceId, SchemaCache schema, TableSummary summary, AgentProposal proposal, CancellationToken cancellationToken)
    {
        var details = await schema.GetDetailsAsync(summary, cancellationToken);

        // The proposal was checked against the structure then: a column dropped since would fail half-way (review of WP-99 M3).
        var missing = proposal.KeyColumns.Concat(proposal.Rows.SelectMany(r => r.Values.Select(v => v.Column))).FirstOrDefault(c => details.IndexOf(c) < 0);
        if (missing is not null)
        {
            return new ProposalRows(details, [], [], missing);
        }

        var keyColumns = proposal.KeyColumns.Select(details.IndexOf).ToList();
        var keys = proposal.Rows.Where(r => r.Key is not null)
            .Select(r => KeyOf(details, keyColumns, r.Key!))
            .Where(k => k is not null)
            .Select(k => (IReadOnlyList<object>)[.. k!.Select(v => v!)])
            .ToList();
        IReadOnlyList<RowData> rows = keys.Count == 0
            ? []
            : await (await scope.Workspaces.GetDataAsync(workspaceId, cancellationToken))
                .ReadByKeysAsync(details, keyColumns, keys, wholeLobs: false, maxRows: keys.Count + 1, cancellationToken);

        // Rows that came after the time limit are not taken (a read that does not hear the cancel; second review of M3).
        cancellationToken.ThrowIfCancellationRequested();
        return new ProposalRows(details, keyColumns, rows, null);
    }

    /// <summary>
    /// A key the agent typed as a read returns it – CHAR blank-padded, a time as the column stores it (<see cref="WrittenKey.AsRead"/>;
    /// review of WP-99 M3: a CHAR(n) key never matched); null if a value no longer fits its column.
    /// </summary>
    private static List<object?>? KeyOf(TableDetails details, IReadOnlyList<int> keyColumns, IReadOnlyList<string> texts)
    {
        var key = new List<object?>(texts.Count);
        for (var i = 0; i < texts.Count; i++)
        {
            var column = details.Columns[keyColumns[i]];
            if (OracleTypeMapper.Parse(column, texts[i]) is not { IsValid: true, Value: { } value })
            {
                return null;
            }

            key.Add(WrittenKey.AsRead(column, value));
        }

        return key;
    }

    private enum Block { Locked, Busy, Pending }

    /// <summary>Why a proposal cannot become pending in the workspace now; null if it can.</summary>
    private Block? ProposalBlock(Guid workspaceId) =>
        !ScopeOf(workspaceId).Workspaces.IsWritable(workspaceId) ? Block.Locked
        : Editing.GateOf(workspaceId).IsHeld ? Block.Busy
        : shell.FindWorkspace(workspaceId) is { } tabs && WorkspaceEditing.Trackers(tabs).Any(t => t.PendingCount > 0) ? Block.Pending
        : null;

    /// <summary>The same for the user, in their language.</summary>
    private string? ProposalRefusal(Guid workspaceId) => ProposalBlock(workspaceId) switch
    {
        Block.Locked => DataText.WorkspaceReadOnlyUnlockToEdit,
        Block.Busy => DataText.WorkspaceWriting,
        Block.Pending => ShellText.AgentProposal_HasPending,
        _ => null,
    };

    /// <summary>
    /// Why an accepted proposal cannot become pending now, for the user: the connection no longer lets agents act in the window
    /// or became Prod (in its dialog, while the proposal waited – review of WP-99 M3), or the workspace is not ready.
    /// </summary>
    private string? AcceptRefusal(ConnectionScope scope, Guid workspaceId) =>
        AgentProfile(scope) is not { AgentUi: true, IsProduction: false } ? ShellText.AgentProposal_Withdrawn : ProposalRefusal(workspaceId);

    /// <summary>The proposal as pending changes of <paramref name="tracker"/>, as the grid makes them; what failed, by row.</summary>
    private static List<string> Apply(
        ChangeTracker tracker, TableDetails details, AgentProposal proposal, IReadOnlyList<int> keyColumns, IReadOnlyList<RowData> found)
    {
        var problems = new List<string>();
        foreach (var row in proposal.Rows)
        {
            var keyText = row.Key is null ? "" : string.Join(", ", row.Key);
            RowData? current = null;
            if (row.Key is not null)
            {
                var key = KeyOf(details, keyColumns, row.Key);
                // By the row's key, not its values: a TIMESTAMP(8/9) is keyed with all its digits, its value is a DateTime
                // (oracle.md; second review of WP-99 M3).
                var matches = key is null ? [] : found.Where(r => r.Key.Equals(new RowKey.PrimaryKey(key))).ToList();
                if (matches.Count != 1)
                {
                    problems.Add(TextFormat.Format(ShellText.AgentProposal_RowGone, keyText));
                    continue;
                }

                current = matches[0];
            }

            switch (row.Kind)
            {
                case AgentChangeKind.Delete:
                    tracker.Delete([current!]);
                    break;
                case AgentChangeKind.Update:
                    foreach (var value in row.Values)
                    {
                        Note(tracker.SetValue(current!, details.IndexOf(value.Column), value.Text ?? ""), value.Column, keyText);
                    }

                    break;
                case AgentChangeKind.Insert:
                    var added = tracker.AddRow();
                    foreach (var value in row.Values)
                    {
                        var column = details.IndexOf(value.Column);
                        Note(value.Text is { } text ? tracker.SetValue(added, column, text) : tracker.SetNull(added, column), value.Column, keyText);
                    }

                    break;
            }
        }

        return problems;

        void Note(EditResult result, string column, string key)
        {
            if (!result.IsValid)
            {
                problems.Add(key.Length == 0 ? $"{column}: {result.Error}" : $"{key} · {column}: {result.Error}");
            }
        }
    }

    /// <summary>
    /// The connection's profile as the agent tools see it – the stricter of the open and the saved one
    /// (<see cref="AgentConnections.Effective"/>): what the user tightened in the dialog applies to requests already on their way.
    /// </summary>
    private ConnectionProfile? AgentProfile(ConnectionScope scope) =>
        scope.Active.Profile is { } open ? AgentConnections.Effective(open, connections) : null;

    /// <summary>The connection's active workspace and schema for an agent's request; refused if it is not there.</summary>
    private (ConnectionScope Scope, WorkspaceTabs Workspace, SchemaCache Schema) AgentTarget(Guid connectionId)
    {
        if (hub.Find(connectionId) is not { } scope || !scope.Active.IsConnected || scope.Active.Schema is not { } schema)
        {
            throw new AgentException("The connection is no longer connected in the window.");
        }

        if (AgentProfile(scope) is not { AgentUi: true })
        {
            throw new AgentException("The connection no longer lets agents act in the window.");
        }

        return shell.ActiveWorkspaceOf(connectionId) is { } workspace
            ? (scope, workspace, schema)
            : throw new AgentException("The connection has no open workspace in the window.");
    }

    private void CheckAgentTabs()
    {
        if (shell.AgentTabCount >= AgentToolbox.MaxAgentTabs)
        {
            throw new AgentException($"{AgentToolbox.MaxAgentTabs} tabs opened by agents are open already; ask the user to close one first.");
        }
    }

    private string Where(ConnectionScope scope) =>
        window.Shown == scope ? "" : " (the window shows another connection right now; the tab waits there)";
}
