using FerretSharp.Core.Audit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Connections;

/// <summary>
/// The read path of a <see cref="ReadSession"/> as an <see cref="IDataAccess"/> (time travel, WP-78): each call is a read of its
/// own – it opens the session if needed and keeps it from closing while it runs – and reads its table as it was at
/// <paramref name="asOf"/>. So a time travel tab hands it to everything that reads for a tab (grid, footer, export, copy,
/// form, LOB) like a workspace's data access, and nothing of it runs on the workspace's session.
/// </summary>
internal sealed class ReadSessionData(ReadSession reads, long? asOf) : IDataAccess
{
    private Task<T> ReadAsync<T>(Func<IDataAccess, CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        reads.ReadAsync((data, ct) => read(asOf is { } scn ? data.AsOf(scn) : data, ct), cancellationToken);

    private Task ReadAsync(Func<IDataAccess, CancellationToken, Task> read, CancellationToken cancellationToken) =>
        ReadAsync(async (data, ct) =>
        {
            await read(data, ct);
            return true;
        }, cancellationToken);

    /// <summary>
    /// A read that hands rows on as they come (an export). The read session runs one again that only waited on a session given
    /// up; once rows went out that would write them twice, so it ends as cancelled instead (code review R13, 5).
    /// </summary>
    private Task ReadBlocksAsync(Func<IDataAccess, RowBlockHandler, CancellationToken, Task> read, RowBlockHandler onBlock, CancellationToken cancellationToken)
    {
        var handedOn = false;
        DatabaseException? lost = null;
        return ReadAsync(async (data, ct) =>
        {
            if (handedOn)
            {
                // The reason, not "cancelled" – and not as a loss of the session this second run got.
                throw lost is null
                    ? new OperationCanceledException("The session was given up while rows were handed on.")
                    : new DatabaseException(lost.Message, lost.ErrorCode, lost) { IsConnectionLost = false, Statement = lost.Statement, SessionHistory = lost.SessionHistory };
            }

            try
            {
                await read(data, (rows, lookup, token) =>
                {
                    handedOn = true;
                    return onBlock(rows, lookup, token);
                }, ct);
            }
            catch (DatabaseException ex) when (ex.IsConnectionLost)
            {
                lost = ex;
                throw;
            }
        }, cancellationToken);
    }

    public IDataAccess AsOf(long scn) => new ReadSessionData(reads, scn);

    public Task<IReadOnlyList<LookupRow>> LookupAsync(
        TableDetails target, int keyColumn, IReadOnlyList<int> displayColumns, IReadOnlyList<object> keys, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.LookupAsync(target, keyColumn, displayColumns, keys, ct), cancellationToken);

    public Task<RowPage> ReadPageAsync(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, PageSpec page, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadPageAsync(table, filters, sorts, page, ct), cancellationToken);

    public Task<long> CountAsync(TableDetails table, RowFilter filters, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.CountAsync(table, filters, ct), cancellationToken);

    public Task<LobRead> ReadLobAsync(TableDetails table, RowKey key, int column, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadLobAsync(table, key, column, ct), cancellationToken);

    public Task<SqlPage> ReadSqlAsync(QuerySpec query, int skip, int take, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadSqlAsync(query, skip, take, ct), cancellationToken);

    public Task<ExecutionPlan> ExplainActualAsync(QuerySpec query, bool wholeResult, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ExplainActualAsync(query, wholeResult, ct), cancellationToken);

    public Task ReadAllAsync(
        TableDetails table, RowFilter filters, IReadOnlyList<SortSpec> sorts, RowBlockHandler onBlock, CancellationToken cancellationToken) =>
        ReadBlocksAsync((data, handler, ct) => data.ReadAllAsync(table, filters, sorts, handler, ct), onBlock, cancellationToken);

    public Task ReadSqlAllAsync(QuerySpec query, IReadOnlyList<string> columns, RowBlockHandler onBlock, CancellationToken cancellationToken) =>
        ReadBlocksAsync((data, handler, ct) => data.ReadSqlAllAsync(query, columns, handler, ct), onBlock, cancellationToken);

    public Task ReadColumnAllAsync(
        TableDetails table, IReadOnlyList<int> columns, RowFilter filters, IReadOnlyList<SortSpec> sorts, bool distinct,
        RowBlockHandler onBlock, CancellationToken cancellationToken) =>
        ReadBlocksAsync((data, handler, ct) => data.ReadColumnAllAsync(table, columns, filters, sorts, distinct, handler, ct), onBlock, cancellationToken);

    public Task RefreshSnapshotAsync(CancellationToken cancellationToken) =>
        ReadAsync(async (data, ct) =>
        {
            await data.RefreshSnapshotAsync(ct);
            return true;
        }, cancellationToken);

    public Task<IReadOnlyList<RowData>> ReadByKeysAsync(
        TableDetails table, IReadOnlyList<int>? keyColumns, IReadOnlyList<IReadOnlyList<object>> keys, bool wholeLobs, int? maxRows,
        CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadByKeysAsync(table, keyColumns, keys, wholeLobs, maxRows, ct), cancellationToken);

    public Task<IReadOnlyList<AuditRowChange>> ReadAuditChangesAsync(
        TableDetails table, AuditVersions versions, IReadOnlyList<RowData> rows, Action? started, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadAuditChangesAsync(table, versions, rows, started, ct), cancellationToken);

    public Task<DatabasePoint> CurrentPointAsync(bool exact, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.CurrentPointAsync(exact, ct), cancellationToken);

    public Task<DatabasePoint> PointBackAsync(TimeSpan back, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.PointBackAsync(back, ct), cancellationToken);

    public Task<TimeSpan?> UndoReachAsync(CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.UndoReachAsync(ct), cancellationToken);

    public Task<DiffRead> ReadDiffAsync(TableDetails table, IReadOnlyList<FilterCondition> filters, long scn, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadDiffAsync(table, filters, scn, ct), cancellationToken);

    public Task<RowVersionsRead> ReadRowVersionsAsync(TableDetails table, RowKey.PrimaryKey key, long fromScn, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.ReadRowVersionsAsync(table, key, fromScn, ct), cancellationToken);

    public Task<TimeSpan?> SinceDdlAsync(TableRef table, CancellationToken cancellationToken) =>
        ReadAsync((data, ct) => data.SinceDdlAsync(table, ct), cancellationToken);
}
