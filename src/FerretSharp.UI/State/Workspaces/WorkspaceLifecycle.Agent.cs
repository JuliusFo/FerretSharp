using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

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
    /// <summary>The proposal the dialog shows; one at a time.</summary>
    public AgentProposalView? AgentProposal { get; private set; }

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
    }

    private string OpenAgentTable(AgentTableRequest request)
    {
        var (scope, workspace, schema) = AgentTarget(request.ConnectionId);
        CheckAgentTabs();
        var summary = schema.Find(request.Table) ?? throw new AgentException($"{request.Table} is not in the schema the window has loaded.");
        var tab = new TableTab(workspace.WorkspaceId, summary)
        {
            AppliedFilters = request.Filters, Sorts = request.Sorts, Visited = true, FitToStructure = true, FromAgent = true,
        };
        tab.SetFilterRows(request.Filters);
        shell.OpenForAgent(workspace, tab);
        var connection = scope.Active.Profile?.Name ?? "";
        shell.Notify(TextFormat.Format(ShellText.Agent_OpenedTab, summary.DisplayName, connection));
        return $"Opened {summary.Owner}.{summary.Name} in a new tab of the workspace \"{WorkspaceName(workspace.WorkspaceId)}\"{Where(scope)}; the user is told and looks when they want to.";
    }

    private string OpenAgentSql(AgentSqlRequest request)
    {
        var (scope, workspace, _) = AgentTarget(request.ConnectionId);
        CheckAgentTabs();
        var title = Workspace.FirstFreeName("Agent ", workspace.Tabs.OfType<SqlTab>().Select(t => t.Title));
        shell.OpenForAgent(workspace, new SqlTab(workspace.WorkspaceId, title) { Text = request.Sql, Visited = true, FromAgent = true });
        shell.Notify(TextFormat.Format(ShellText.Agent_OpenedSql, scope.Active.Profile?.Name ?? "", title));
        return $"Put the SQL into the new editor tab \"{title}\" of the workspace \"{WorkspaceName(workspace.WorkspaceId)}\"{Where(scope)}; nothing ran. The user is told and looks when they want to.";
    }

    private string ShowAgentProposal(AgentProposal proposal)
    {
        var (scope, workspace, _) = AgentTarget(proposal.ConnectionId);
        if (scope.Active.Profile?.Kind == ConnectionKind.Prod)
        {
            throw new AgentException("propose_changes is not available on Prod connections.");
        }

        if (AgentProposal is not null)
        {
            throw new AgentException("Another proposal is waiting for the user's answer; propose again after it.");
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
        shell.NotifyChanged();
    }

    /// <summary>
    /// The user accepted: the rows of updates and deletes are read on the workspace's session, the table's tab is opened, and the
    /// changes become its pending changes – all or none (a value the grid would refuse, a row that is gone: nothing changes).
    /// </summary>
    public async Task AcceptAgentProposalAsync()
    {
        if (AgentProposal is not { } view)
        {
            return;
        }

        AgentProposal = null;
        shell.NotifyChanged();
        var workspaceId = view.WorkspaceId;
        var proposal = view.Proposal;
        if (shell.FindWorkspace(workspaceId) is null || hub.OwnerOf(workspaceId) is not { } scope || scope.Active.Schema is not { } schema)
        {
            shell.Notify(ShellText.AgentProposal_Gone);
            return;
        }

        if (ProposalRefusal(workspaceId) is { } why || schema.Find(proposal.Table) is not { } summary)
        {
            shell.Notify(ShellText.AgentProposal_NotApplied, [ProposalRefusal(workspaceId) ?? TextFormat.Format(ShellText.Link_TableMissing, proposal.Table.Name, schema.Owner)]);
            return;
        }

        var read = await shell.RunDbAsync(logger, scope.Active, async () =>
        {
            var details = await schema.GetDetailsAsync(summary, CancellationToken.None);
            var keyColumns = proposal.KeyColumns.Select(details.IndexOf).ToList();
            var keys = proposal.Rows.Where(r => r.Key is not null)
                .Select(r => (IReadOnlyList<object>)[.. r.Key!.Select((text, i) => OracleTypeMapper.Parse(details.Columns[keyColumns[i]], text).Value!)])
                .ToList();
            IReadOnlyList<RowData> rows = keys.Count == 0
                ? []
                : await (await scope.Workspaces.GetDataAsync(workspaceId, CancellationToken.None))
                    .ReadByKeysAsync(details, keyColumns, keys, wholeLobs: false, maxRows: keys.Count + 1, CancellationToken.None);
            return (details, keyColumns, rows);
        });
        if (read.Cancelled || !shell.ShowFailure(read))
        {
            return;
        }

        var (details, keyColumns, found) = read.Value;

        // The rows took a while: the workspace may have been locked, or started writing or committing meanwhile (ui-state.md).
        if (ProposalRefusal(workspaceId) is { } nowWhy)
        {
            shell.Notify(ShellText.AgentProposal_NotApplied, [nowWhy]);
            return;
        }

        if (shell.OpenTableIn(workspaceId, summary) is not { } tab || tab.WorkspaceId != workspaceId)
        {
            return;
        }

        if (tab.Changes is { } existing && !SameColumns(existing.Table, details))
        {
            shell.Notify(ShellText.AgentProposal_NotApplied, [ShellText.Restore_StructureChanged]);
            return;
        }

        var tracker = tab.Changes ??= new ChangeTracker(details);
        var problems = Apply(tracker, details, proposal, keyColumns, found);
        if (problems.Count > 0)
        {
            tracker.DiscardPending(); // all or none: the workspace had no pending changes before
            shell.RequestTabCommand(tab, TabCommand.Reload);
            shell.Notify(ShellText.AgentProposal_NotApplied, [.. problems.Take(10)]);
            return;
        }

        shell.RequestTabCommand(tab, TabCommand.Reload); // the grid lays the pending changes over its rows, new ones on top
        shell.NotifyChanged();
        shell.Notify(TextFormat.Plural(proposal.Rows.Count, ShellText.AgentProposal_AppliedOne, ShellText.AgentProposal_AppliedOther, summary.DisplayName));
    }

    private enum Block { Locked, Busy, Pending }

    /// <summary>Why a proposal cannot become pending in the workspace now; null if it can.</summary>
    private Block? ProposalBlock(Guid workspaceId) =>
        !ScopeOf(workspaceId).Workspaces.IsWritable(workspaceId) ? Block.Locked
        : Editing.IsBusy(workspaceId) ? Block.Busy
        : shell.FindWorkspace(workspaceId) is { } tabs && WorkspaceEditing.Trackers(tabs).Any(t => t.PendingCount > 0) ? Block.Pending
        : null;

    /// <summary>The same for the user, in their language.</summary>
    private string? ProposalRefusal(Guid workspaceId) => ProposalBlock(workspaceId) switch
    {
        Block.Locked => DataText.WorkspaceReadOnlyUnlockToEdit,
        Block.Busy => ShellText.AgentProposal_Busy,
        Block.Pending => ShellText.AgentProposal_HasPending,
        _ => null,
    };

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
                var key = row.Key.Select((text, i) => OracleTypeMapper.Parse(details.Columns[keyColumns[i]], text).Value).ToList();
                var matches = found.Where(r => keyColumns.Select((c, i) => OracleTypeMapper.ValuesEqual(r.Values[c], key[i])).All(x => x)).ToList();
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
                        Note(tracker.SetValue(added, details.IndexOf(value.Column), value.Text ?? ""), value.Column, keyText);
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

    /// <summary>The connection's active workspace and schema for an agent's request; refused if it is not there.</summary>
    private (ConnectionScope Scope, WorkspaceTabs Workspace, SchemaCache Schema) AgentTarget(Guid connectionId)
    {
        if (hub.Find(connectionId) is not { } scope || !scope.Active.IsConnected || scope.Active.Schema is not { } schema)
        {
            throw new AgentException("The connection is no longer connected in the window.");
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
        hub.Shown == scope ? "" : " (the window shows another connection right now; the tab waits there)";
}
