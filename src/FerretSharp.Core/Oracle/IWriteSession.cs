using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// What <see cref="OracleDataEditor"/> needs of its session (review 3.75.0 write path, B1): a narrow seam, so the editor's
/// error exits – a lost connection, a failed rollback to the savepoint, a row gone, a PL/SQL block that ended the
/// transaction – run in unit tests against a fake session. Internal like the write path it carries (ADR 0006):
/// <see cref="OracleWriteSession"/> is the only real one, and every statement still goes through the guarded methods of
/// <see cref="OracleSession"/>. Typed reads (a row read back, the values under a lock) sit here because only ODP.NET's
/// reader gives them; the editor sees rows and values.
/// </summary>
internal interface IWriteSession
{
    TransactionInfo Transaction { get; }

    Task BeginTransactionAsync(CancellationToken cancellationToken);

    Task SavepointAsync(string name, CancellationToken cancellationToken);

    Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);

    Task RollbackAsync(CancellationToken cancellationToken);

    /// <inheritdoc cref="OracleSession.ExecuteNonQueryAsync(string, IReadOnlyList{QueryParameter}, CancellationToken)"/>
    Task<NonQueryResult> ExecuteNonQueryAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken);

    /// <inheritdoc cref="OracleSession.ExecuteNonQueryAsync(BatchSpec, CancellationToken)"/>
    Task<int> ExecuteNonQueryAsync(BatchSpec batch, CancellationToken cancellationToken);

    /// <inheritdoc cref="OracleSession.ExecuteDdlAsync"/>
    Task ExecuteDdlAsync(string sql, CancellationToken cancellationToken);

    /// <inheritdoc cref="OracleSession.ExecutePlSqlAsync"/>
    Task<PlSqlResult> ExecutePlSqlAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken);

    /// <summary>The first column of the first row as text (a plain query); null without a row.</summary>
    Task<string?> ReadTextAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken);

    /// <summary>The row <paramref name="query"/> finds, read like a grid row; null without one.</summary>
    Task<RowData?> ReadRowAsync(SelectQuery query, TableDetails table, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the rows of <paramref name="spec"/> (<c>SELECT … FOR UPDATE WAIT n</c>): how many there are, and the values of the columns
    /// of <paramref name="expected"/> in the first, in the order of their index.
    /// </summary>
    /// <param name="expected">
    /// What the row should hold. A LOB comes whole only if a whole value is expected and its length is the same, else as preview and
    /// length: one somebody replaced by gigabytes came over the line only to be found different.
    /// </param>
    Task<LockedRows> LockAsync(QuerySpec spec, TableDetails table, IReadOnlyDictionary<int, object?> expected, CancellationToken cancellationToken);

    /// <summary>The compile errors of a stored unit (a trigger after DDL), through the read path.</summary>
    Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken);
}

/// <param name="First">The values of the locked columns in the first row; null without a row.</param>
/// <param name="Count">How many rows the key matched.</param>
internal sealed record LockedRows(object?[]? First, int Count);

/// <summary>The session's own write paths behind <see cref="IWriteSession"/>; adds nothing but the typed reads.</summary>
internal sealed class OracleWriteSession(OracleSession session) : IWriteSession
{
    public TransactionInfo Transaction => session.Transaction;

    public Task BeginTransactionAsync(CancellationToken cancellationToken) => session.BeginTransactionAsync(cancellationToken);

    public Task SavepointAsync(string name, CancellationToken cancellationToken) => session.SavepointAsync(name, cancellationToken);

    public Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken) => session.RollbackToSavepointAsync(name, cancellationToken);

    public Task CommitAsync(CancellationToken cancellationToken) => session.CommitAsync(cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) => session.RollbackAsync(cancellationToken);

    public Task<NonQueryResult> ExecuteNonQueryAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken) =>
        session.ExecuteNonQueryAsync(sql, parameters, cancellationToken);

    public Task<int> ExecuteNonQueryAsync(BatchSpec batch, CancellationToken cancellationToken) =>
        session.ExecuteNonQueryAsync(batch, cancellationToken);

    public Task ExecuteDdlAsync(string sql, CancellationToken cancellationToken) => session.ExecuteDdlAsync(sql, cancellationToken);

    public Task<PlSqlResult> ExecutePlSqlAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken) =>
        session.ExecutePlSqlAsync(sql, parameters, cancellationToken);

    public Task<string?> ReadTextAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(sql, parameters, async (reader, ct) => await reader.ReadAsync(ct) ? reader.GetString(0) : null, cancellationToken);

    public Task<RowData?> ReadRowAsync(SelectQuery query, TableDetails table, CancellationToken cancellationToken) =>
        session.ExecuteReaderAsync(query.Sql, query.Parameters, async (reader, ct) =>
            await reader.ReadAsync(ct) ? OracleDataAccess.ReadRow(OracleReading.Oracle(reader), query, table) : null, cancellationToken);

    public Task<LockedRows> LockAsync(QuerySpec spec, TableDetails table, IReadOnlyDictionary<int, object?> expected, CancellationToken cancellationToken)
    {
        var columns = expected.Keys.Order().ToList();
        return session.ExecuteLockingReaderAsync(spec.Sql, spec.Parameters, async (reader, ct) =>
        {
            object?[]? first = null;
            var count = 0;
            var oracle = OracleReading.Oracle(reader);
            while (await reader.ReadAsync(ct))
            {
                count++;
                first ??= columns
                    .Select((column, i) => oracle.IsDBNull(i) ? null
                        : OracleTypeMapper.IsLob(table.Columns[column]) ? OracleDataAccess.ReadLobToCompare(oracle, i, table.Columns[column], expected[column])
                        : OracleDataAccess.ReadValue(oracle, i, table.Columns[column]))
                    .ToArray();
            }

            return new LockedRows(first, count);
        }, expected.Values.Max(LengthOf) ?? QueryBuilder.ClobPreviewLength, cancellationToken);

        // What the prefetch brings with the row: a LOB as long as expected needs no further round trip, a longer one no more than that.
        static int? LengthOf(object? value) => Math.Max(QueryBuilder.ClobPreviewLength, value switch
        {
            string text => text.Length,
            byte[] bytes => bytes.Length,
            _ => 0,
        });
    }

    public Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        new OracleSchemaReader(session).GetErrorsAsync(unit, cancellationToken);
}
