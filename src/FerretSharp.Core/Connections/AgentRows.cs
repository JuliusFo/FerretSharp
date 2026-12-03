using FerretSharp.Core.Agent;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Connections;

/// <summary>
/// <see cref="IAgentRows"/> over the agents' <see cref="ReadSession"/> (WP-99 M2). Outside <c>Core.Agent</c> on purpose: the
/// agent tools see the three reads, never the session. A read given up on – the call's time limit, the agent gone – leaves
/// the session at once (<see cref="ReadSession.Reset"/>): a read that hangs over a silent VPN would hold every later call
/// behind the session's gate; the next read opens a new one.
/// </summary>
internal sealed class AgentRows(ReadSession reads) : IAgentRows
{
    /// <remarks>
    /// Every call reads the database as it is now (review WP-99 M2): a first page starts a new snapshot itself, a later page
    /// gets one here – an agent's calls are no grid that pages through one snapshot.
    /// </remarks>
    public Task<RowPage> ReadPageAsync(TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadPageAsync(table, filters, sorts, page, ct), newSnapshot: page.Offset > 0, cancellationToken);

    /// <remarks>In a new snapshot: a count does not start one itself (review WP-99 M2: an agent waiting for an import saw the old number).</remarks>
    public Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.CountAsync(table, filters, ct), newSnapshot: true, cancellationToken);

    public Task<SqlPage> ReadSqlAsync(QuerySpec query, int take, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadSqlAsync(query, 0, take, ct), newSnapshot: false, cancellationToken); // skip 0 starts one

    private async Task<T> ReadAsync<T>(Func<IDataAccess, CancellationToken, Task<T>> read, bool newSnapshot, CancellationToken cancellationToken)
    {
        try
        {
            return newSnapshot ? await reads.ReadInNewSnapshotAsync(read, cancellationToken) : await reads.ReadAsync(read, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reads.Reset();
            throw;
        }
    }
}
