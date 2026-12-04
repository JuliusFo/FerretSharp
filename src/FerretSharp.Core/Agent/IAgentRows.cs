using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// The only way the agent tools read rows (WP-99 M2, ADR 0058): three reads on the connection's agent session – a page of a
/// table's filter, a count, a free query through the read gate – nothing else of <see cref="IDataAccess"/>, nothing that
/// writes. <c>ReadOnlyTests</c> holds the list. The session never belongs to a workspace and runs in read-only snapshots.
/// </summary>
public interface IAgentRows
{
    /// <summary>One page of the table's query as the grid builds it (<see cref="QueryBuilder"/>): bound values, quoted names.</summary>
    /// <exception cref="QueryValidationException">A filter or sort cannot be applied.</exception>
    Task<RowPage> ReadPageAsync(TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken);

    Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken);

    /// <summary>The first <paramref name="take"/> rows of a plain query; anything else the session's read gate refuses.</summary>
    Task<SqlPage> ReadSqlAsync(QuerySpec query, int take, CancellationToken cancellationToken);
}
