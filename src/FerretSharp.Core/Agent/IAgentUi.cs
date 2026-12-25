using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// The bridge to the window (WP-99 M3, ADR 0058): an agent opens a table tab, puts SQL into a new editor tab or proposes
/// changes – on a connection whose dialog allows it (<see cref="Connections.ConnectionProfile.AgentUi"/>). Nothing here reads a
/// row for the agent or writes anything: a tab reads on the workspace's session as one the user opens, the SQL is not run, and
/// proposed changes become pending only when the user accepts them in a dialog – writing and commit stay the user's. The
/// window takes each request on its own thread; a refusal comes back as <see cref="AgentException"/>. <c>ReadOnlyTests</c>
/// holds the list: a further method is a further way into the window and needs a decision of its own.
/// </summary>
public interface IAgentUi
{
    /// <summary>Opens the table with filters and sort order in a new tab of the connection's active workspace.</summary>
    /// <returns>What happened, for the agent.</returns>
    Task<string> OpenTableAsync(AgentTableRequest request, CancellationToken cancellationToken);

    /// <summary>Puts the text into a new SQL tab of the connection's active workspace; nothing runs.</summary>
    Task<string> OpenSqlAsync(AgentSqlRequest request, CancellationToken cancellationToken);

    /// <summary>Shows the proposed changes to the user, who accepts them as pending changes or not; returns once shown.</summary>
    Task<string> ProposeChangesAsync(AgentProposal proposal, CancellationToken cancellationToken);
}

/// <param name="Filters">Checked against the table already (<see cref="QueryBuilder.Validate"/>); values as text.</param>
public sealed record AgentTableRequest(
    Guid ConnectionId, TableRef Table, IReadOnlyList<FilterCondition> Filters, IReadOnlyList<SortSpec> Sorts);

/// <param name="Statements">How many statements the text holds.</param>
/// <param name="NotQueries">How many of them are more than a query. Counted by the toolbox: the window handles requests on its own thread, and up to 1 MB of SQL would hold it.</param>
public sealed record AgentSqlRequest(Guid ConnectionId, string Sql, int Statements, int NotQueries);

public enum AgentChangeKind
{
    Update,
    Insert,
    Delete,
}

/// <summary>One row of a proposal.</summary>
/// <param name="Key">The primary key's values as text, in the order of the key's columns; null for an insert.</param>
/// <param name="Values">
/// The new values by column (dictionary name) as text the grid takes – an enum member already turned into its value; null
/// is NULL. Empty for a delete.
/// </param>
public sealed record AgentProposedRow(AgentChangeKind Kind, IReadOnlyList<string>? Key, IReadOnlyList<AgentProposedValue> Values);

public sealed record AgentProposedValue(string Column, string? Text);

/// <summary>Changes an agent proposes for one table (WP-99 M3); checked against the table's structure already.</summary>
/// <param name="Reason">What the agent says the changes are for, at most <see cref="AgentToolbox.MaxReason"/> characters; foreign text, shown as text.</param>
public sealed record AgentProposal(Guid ConnectionId, TableRef Table, IReadOnlyList<string> KeyColumns, IReadOnlyList<AgentProposedRow> Rows, string? Reason);
