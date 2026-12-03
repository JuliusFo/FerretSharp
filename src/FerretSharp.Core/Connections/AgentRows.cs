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
    public Task<RowPage> ReadPageAsync(TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadPageAsync(table, filters, sorts, page, ct), cancellationToken);

    public Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.CountAsync(table, filters, ct), cancellationToken);

    public Task<SqlPage> ReadSqlAsync(QuerySpec query, int take, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadSqlAsync(query, 0, take, ct), cancellationToken);

    private async Task<T> ReadAsync<T>(Func<IDataAccess, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await reads.ReadAsync(read, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reads.Reset();
            throw;
        }
    }
}
