using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Oracle;

/// <summary>
/// A session for <see cref="OracleDataEditor"/> without a database (R11 B1): every call is recorded in <see cref="Calls"/>,
/// what a statement returns or throws is set per test. Holds a transaction like the session does – begun by the editor,
/// ended by <see cref="EndElsewhere"/> (a lost connection, a PL/SQL block that committed).
/// </summary>
internal sealed class FakeWriteSession : IWriteSession
{
    public TransactionInfo Transaction { get; set; } = TransactionInfo.None;

    /// <summary>"BEGIN", "SAVEPOINT FS_FLUSH_1", "ROLLBACK TO FS_FLUSH_1", "DML UPDATE", "LOCK", "PLSQL", "COMMIT" …</summary>
    public List<string> Calls { get; } = [];

    /// <summary>What a single DML returns or throws; by default one row.</summary>
    public Func<string, NonQueryResult> NonQuery { get; set; } = _ => new NonQueryResult(1, new Dictionary<string, object?>());

    /// <summary>What a lock finds; by default one row whose locked columns are all NULL.</summary>
    public Func<IReadOnlyList<int>, LockedRows> Lock { get; set; } = columns => new LockedRows(new object?[columns.Count], 1);

    public Func<PlSqlResult> PlSql { get; set; } = () => new PlSqlResult([], false, false);

    /// <summary>The next savepoint waits for this (a round trip on the VPN); null sets it at once.</summary>
    public Func<Task>? HoldSavepoint { get; set; }

    /// <summary>Thrown by <see cref="RollbackToSavepointAsync"/> (the connection is gone by then).</summary>
    public Exception? RollbackToSavepointFails { get; set; }

    public void EndElsewhere() => Transaction = TransactionInfo.None;

    public Task BeginTransactionAsync(CancellationToken cancellationToken)
    {
        Calls.Add("BEGIN");
        Transaction = new TransactionInfo(TransactionMode.ReadWrite, DateTimeOffset.Now);
        return Task.CompletedTask;
    }

    public Task SavepointAsync(string name, CancellationToken cancellationToken)
    {
        Calls.Add($"SAVEPOINT {name}");
        var hold = HoldSavepoint;
        HoldSavepoint = null;
        return hold?.Invoke() ?? Task.CompletedTask;
    }

    public Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken)
    {
        Calls.Add($"ROLLBACK TO {name}");
        return RollbackToSavepointFails is { } error ? Task.FromException(error) : Task.CompletedTask;
    }

    /// <summary>Thrown by <see cref="CommitAsync"/>; the transaction stays open.</summary>
    public Exception? CommitFails { get; set; }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        Calls.Add("COMMIT");
        if (CommitFails is { } error)
        {
            return Task.FromException(error);
        }

        Transaction = TransactionInfo.None;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        Calls.Add("ROLLBACK");
        Transaction = TransactionInfo.None;
        return Task.CompletedTask;
    }

    public Task<NonQueryResult> ExecuteNonQueryAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken)
    {
        Calls.Add("DML " + sql.Split(' ', 2)[0]);
        return Task.FromResult(NonQuery(sql));
    }

    public Task<int> ExecuteNonQueryAsync(BatchSpec batch, CancellationToken cancellationToken)
    {
        Calls.Add("BATCH");
        return Task.FromResult(NonQuery(batch.Sql).Rows);
    }

    public Task ExecuteDdlAsync(string sql, CancellationToken cancellationToken)
    {
        Calls.Add("DDL");
        return Task.CompletedTask;
    }

    public Task<PlSqlResult> ExecutePlSqlAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken)
    {
        Calls.Add("PLSQL");
        return Task.FromResult(PlSql());
    }

    /// <summary>What a single-value read returns or throws – after a yield, as a round trip would.</summary>
    public Func<string, string?> ReadText { get; set; } = _ => null;

    public async Task<string?> ReadTextAsync(string sql, IReadOnlyList<QueryParameter> parameters, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Calls.Add("READ TEXT");
        return ReadText(sql);
    }

    public Task<RowData?> ReadRowAsync(SelectQuery query, TableDetails table, CancellationToken cancellationToken)
    {
        Calls.Add("READ BACK");
        return Task.FromResult<RowData?>(null);
    }

    public Task<LockedRows> LockAsync(QuerySpec spec, TableDetails table, IReadOnlyDictionary<int, object?> expected, CancellationToken cancellationToken)
    {
        Calls.Add("LOCK");
        return Task.FromResult(Lock([.. expected.Keys.Order()]));
    }

    public Task<IReadOnlyList<PlSqlError>> GetErrorsAsync(PlSqlObjectSummary unit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<PlSqlError>>([]);
}
