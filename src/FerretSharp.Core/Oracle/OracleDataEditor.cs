using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// Writes pending changes in the workspace session's transaction (docs/architecture.md 1.6): savepoint per flush, then per row
/// <c>SELECT … FOR UPDATE WAIT n</c> (lock + current values for the concurrency check), then the DML. Any failure
/// rolls the flush back to its savepoint, so a flush is all or nothing.
/// </summary>
internal sealed class OracleDataEditor(IWriteSession session) : IDataEditor
{
    public OracleDataEditor(OracleSession session)
        : this(new OracleWriteSession(session))
    {
    }

    private const string CurrentSchemaSql = "SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM DUAL";

    private const string TriggerStatusSql = "SELECT status FROM all_objects WHERE owner = :owner AND object_name = :name AND object_type = 'TRIGGER'";

    /// <summary>The writes of the open transaction with their savepoints, and the ones taken back (redo, WP-30).</summary>
    private readonly WriteLog _log = new();
    private int _counter;

    /// <summary>
    /// One write at a time – flush, statement, undo, commit, rollback. Each takes several turns at the session (begin,
    /// savepoint, DML, then the action list): a grid flush and a statement of the SQL editor running at once could both
    /// begin a transaction or lose an action, and an undo could take back a write that was still running.
    /// </summary>
    private readonly SemaphoreSlim _writing = new(1, 1);

    public TransactionInfo Transaction => session.Transaction;

    /// <summary>Only while a writing transaction is open: one that ended elsewhere (lost connection) took them along.</summary>
    public IReadOnlyList<WriteAction> Actions => IsWriting ? _log.Actions : [];

    /// <summary>Like <see cref="Actions"/>: only within the transaction they were taken back in.</summary>
    public IReadOnlyList<WriteAction> Undone => IsWriting ? _log.Undone : [];

    private bool IsWriting => session.Transaction.Mode == TransactionMode.ReadWrite;

    public Task<FlushResult> FlushAsync(
        TableDetails table, IReadOnlyList<PendingOperation> operations, FlushOptions options, CancellationToken cancellationToken) =>
        operations.Count == 0
            ? Task.FromResult(FlushResult.Empty)
            : OneAtATimeAsync(() => FlushCoreAsync(table, operations, options, cancellationToken), cancellationToken);

    private async Task<FlushResult> FlushCoreAsync(
        TableDetails table, IReadOnlyList<PendingOperation> operations, FlushOptions options, CancellationToken cancellationToken)
    {
        if (session.Transaction.Mode == TransactionMode.ReadOnly)
        {
            // As the copy and the statements do (R11 C8): the session would refuse the savepoint, saying less.
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        var redone = options.RedoOf is { } redoOf ? CheckRedo(redoOf, WriteActionKind.Grid) : null;
        await BeginIfNeededAsync(cancellationToken);
        var savepoint = NextSavepoint("FS_FLUSH_");
        await session.SavepointAsync(savepoint, cancellationToken);

        var newKeys = new Dictionary<Guid, RowKey>();
        var stored = new Dictionary<Guid, RowData>();
        var statements = new List<QuerySpec>();
        foreach (var operation in operations)
        {
            try
            {
                statements.Add(await ApplyAsync(table, operation, options, newKeys, stored, cancellationToken));
            }
            catch (Exception ex)
            {
                // Whatever failed – Oracle, a value that cannot be read back, cancellation –, nothing of this flush may stay.
                await RollBackFlushAsync(savepoint);
                if (ex is DatabaseException { IsConnectionLost: false } error)
                {
                    throw error.IsAny(OracleErrorCodes.RowLocked)
                        ? new LockConflictException(operation, error)
                        : new WriteFailedException(operation, error);
                }

                throw;
            }
        }

        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Grid, DescribeFlush(table, operations), operations.Count, DateTimeOffset.Now)
        {
            Statements = statements,
            RedoOf = redone?.Origin,
        };
        _log.Add(action, savepoint);
        return new FlushResult(newKeys) { Action = action, Stored = stored };
    }

    public Task<IReadOnlyList<WriteAction>> UndoToAsync(Guid actionId, Guid newest, CancellationToken cancellationToken) =>
        OneAtATimeAsync(async () =>
        {
            if (!IsWriting)
            {
                throw new RefusedException(DataText.ActionNoLongerOpen);
            }

            await session.RollbackToSavepointAsync(_log.SavepointFor(actionId, newest), cancellationToken);
            return _log.TakeBack(actionId);
        }, cancellationToken);

    public Task<WriteAction> RedoAsync(Guid actionId, CancellationToken cancellationToken) =>
        OneAtATimeAsync(() =>
        {
            var redone = CheckRedo(actionId, WriteActionKind.Statement, WriteActionKind.Copy);
            return redone.Copy is { } copy
                ? CopyCoreAsync(copy, redone, cancellationToken)
                : ExecuteCoreAsync(redone.Statements.Single(), redone, cancellationToken);
        }, cancellationToken);

    /// <summary>The write to apply again: the next redo of the open transaction, of an expected kind.</summary>
    private WriteAction CheckRedo(Guid actionId, params WriteActionKind[] kinds)
    {
        if (!IsWriting)
        {
            throw new RefusedException(DataText.RedoNotPossible);
        }

        var redone = _log.CheckRedo(actionId);
        return kinds.Contains(redone.Kind)
            ? redone
            : throw new InvalidOperationException($"{redone.Kind} actions are not redone by a {string.Join("/", kinds)} write.");
    }

    public Task<WriteAction> CopyAsync(CopyWrite copy, CancellationToken cancellationToken) =>
        OneAtATimeAsync(() => CopyCoreAsync(copy, redone: null, cancellationToken), cancellationToken);

    /// <summary>
    /// The steps of a copy behind one savepoint (WP-42): inserts array-bound, updates locked and checked like a grid write.
    /// Whatever fails, nothing of the copy stays.
    /// </summary>
    /// <param name="redone">The copy a redo writes again; null for a new one.</param>
    private async Task<WriteAction> CopyCoreAsync(CopyWrite copy, WriteAction? redone, CancellationToken cancellationToken)
    {
        if (session.Transaction.Mode == TransactionMode.ReadOnly)
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        await BeginIfNeededAsync(cancellationToken);
        var savepoint = NextSavepoint("FS_COPY_");
        await session.SavepointAsync(savepoint, cancellationToken);

        var statements = new List<QuerySpec>();
        var rows = 0;
        // Every row to update is locked and compared before anything is written: a trigger of the copy's own inserts may change it.
        foreach (var (step, check) in copy.Steps.OfType<CopyUpdate>().Select(s => ((CopyStep)s, true)).Concat(copy.Steps.Select(s => (s, false))).ToList())
        {
            try
            {
                switch (step)
                {
                    case CopyUpdate update when check:
                        var compared = update.Expected.Keys.Order().ToList();
                        var spec = DmlBuilder.Lock(update.Table, update.Key, compared, copy.LockWaitSeconds);
                        var (locked, lockedRows) = await session.LockAsync(spec, update.Table, update.Expected, cancellationToken);
                        if (lockedRows == 0)
                        {
                            throw new CopyFailedException(step, DataText.RowGone);
                        }

                        if (locked is not null && compared.Where((c, i) => !OracleTypeMapper.ValuesEqual(update.Expected[c], locked[i])).Any())
                        {
                            throw new CopyFailedException(step, DataText.RowChangedByOthers); // not what the preview showed
                        }

                        break;
                    case CopyInsert insert:
                        rows += await session.ExecuteNonQueryAsync(insert.Batch, cancellationToken);
                        statements.AddRange(insert.Batch.Expand());
                        break;
                    case CopyUpdate update:
                        var statement = DmlBuilder.Update(update.Table, update.Key, update.Values);
                        if ((await session.ExecuteNonQueryAsync(statement.Sql, statement.Parameters, cancellationToken)).Rows != 1)
                        {
                            throw new CopyFailedException(step, DataText.RowGone);
                        }

                        rows++;
                        statements.Add(statement);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(copy), step.GetType().Name, null);
                }
            }
            catch (Exception ex)
            {
                await RollBackFlushAsync(savepoint);
                if (ex is DatabaseException { IsConnectionLost: false } error)
                {
                    throw new CopyFailedException(step, error.IsAny(OracleErrorCodes.RowLocked) ? DataText.RowLockedByOtherSession : WriteFailedException.Describe(error), error);
                }

                throw;
            }
        }

        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Copy, copy.Description, rows, DateTimeOffset.Now)
        {
            Statements = statements,
            RedoOf = redone?.Origin,
            Copy = copy,
        };
        _log.Add(action, savepoint);
        return action;
    }

    public Task CommitAsync(CancellationToken cancellationToken) =>
        OneAtATimeAsync(async () =>
        {
            try
            {
                await session.CommitAsync(cancellationToken);
            }
            finally
            {
                // A failed commit can end the transaction as well (ORA-02091); its savepoints are gone then.
                if (session.Transaction.Mode == TransactionMode.None)
                {
                    _log.Clear();
                }
            }

            return true;
        }, cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) =>
        OneAtATimeAsync(async () =>
        {
            await session.RollbackAsync(cancellationToken);
            _log.Clear();
            return true;
        }, cancellationToken);

    public Task<WriteAction> ExecuteAsync(QuerySpec statement, CancellationToken cancellationToken) =>
        OneAtATimeAsync(() => ExecuteCoreAsync(statement, redone: null, cancellationToken), cancellationToken);

    public Task<PlSqlRun> ExecutePlSqlAsync(QuerySpec statement, CancellationToken cancellationToken) =>
        OneAtATimeAsync(async () =>
        {
            if (session.Transaction.Mode == TransactionMode.ReadOnly)
            {
                throw new RefusedException(OracleText.WorkspaceReadOnly);
            }

            await BeginIfNeededAsync(cancellationToken);
            var savepoint = NextSavepoint("FS_PLSQL_");
            await session.SavepointAsync(savepoint, cancellationToken);
            PlSqlResult result;
            try
            {
                result = await session.ExecutePlSqlAsync(statement.Sql, statement.Parameters, cancellationToken);
            }
            catch (PlSqlException ended) when (ended.TransactionEnded)
            {
                // The block ended the transaction before it failed or was stopped: its savepoint is gone with it (ORA-01086).
                _log.Clear();
                throw;
            }
            catch
            {
                // Measured (WP-94, PlSqlExecutionTests): ORA-01013 does not say what is left – a block that ignored the break ran to
                // its end and kept its work. Back to before it in every case.
                await RollBackFlushAsync(savepoint);
                throw;
            }

            if (result.TransactionEnded)
            {
                _log.Clear();
                return new PlSqlRun(null, result.Output, result.OutputCut, TransactionEnded: true);
            }

            var action = new WriteAction(Guid.NewGuid(), WriteActionKind.PlSql, DescribePlSql(statement.Sql), 0, DateTimeOffset.Now)
            {
                Statements = [statement],
            };
            _log.Add(action, savepoint);
            return new PlSqlRun(action, result.Output, result.OutputCut, TransactionEnded: false);
        }, cancellationToken);

    /// <summary>"CALL PKG.PROC" or "PL/SQL block": what the change overview names.</summary>
    internal static string DescribePlSql(string sql)
    {
        var tokens = SqlTokenizer.Significant(sql);
        if (tokens is not [var call, ..] || !call.IsWord("CALL"))
        {
            return DataText.PlSqlBlockAction;
        }

        var name = string.Concat(tokens.Skip(1).TakeWhile(t => t.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier || t.IsSymbol("."))
            .Select(t => t.IsSymbol(".") ? "." : t.Kind == SqlTokenKind.Word ? t.Value.ToUpperInvariant() : t.Value));
        return $"CALL {name}";
    }

    public Task ExecuteDdlAsync(string statement, CancellationToken cancellationToken) =>
        OneAtATimeAsync(async () =>
        {
            if (session.Transaction.Mode == TransactionMode.ReadOnly)
            {
                throw new RefusedException(OracleText.WorkspaceReadOnly);
            }

            if (TriggerDdl.NameOf(statement) is { } trigger)
            {
                await CreateTriggerAsync(statement, trigger.Owner, trigger.Name, cancellationToken);
            }
            else
            {
                await RunDdlAsync(statement, cancellationToken);
            }

            _log.Clear();
            return true;
        }, cancellationToken);

    private async Task RunDdlAsync(string statement, CancellationToken cancellationToken)
    {
        try
        {
            await session.ExecuteDdlAsync(statement, cancellationToken);
        }
        catch (DatabaseException error) when (error.ErrorCode == OracleErrorCodes.Code(OracleErrorCodes.ResourceBusy))
        {
            // DROP and the like do not wait for locks (DDL_LOCK_TIMEOUT 0): usually another workspace has written to the
            // table. (ALTER TABLE … ADD waits for that transaction instead, and cannot be cancelled – ADR 0019.)
            throw new DatabaseException(TextFormat.Format(OracleText.DdlObjectBusy, error.Message), error.ErrorCode, error)
            {
                Statement = error.Statement,
            };
        }
    }

    /// <summary>
    /// A trigger is created in two steps (WP-26, ADR 0021, the user's decision): with <c>DISABLE</c>, then – only if it
    /// compiled – <c>ALTER TRIGGER … ENABLE</c>. An invalid enabled trigger would make every DML on its table fail
    /// (ORA-04098) for every user. Whether it compiled says only its status in <c>ALL_OBJECTS</c>: ODP.NET reports a trigger
    /// with compile errors as success (Oracle 23 – no ORA-24344, unlike a package body; that is caught too, in case another
    /// version raises it). An invalid trigger becomes a <see cref="TriggerCompileException"/> with the errors from
    /// <c>ALL_ERRORS</c> and stays disabled. If the statement says ENABLE or DISABLE itself, it runs as written and nothing is
    /// enabled afterwards (but an invalid trigger is still reported). Once the CREATE has run, the rest is not cancelled: a
    /// cancel then would leave the trigger disabled while reporting that nothing happened.
    /// </summary>
    /// <param name="owner">The trigger's owner as the statement names it; null for the session's current schema.</param>
    private async Task CreateTriggerAsync(string statement, string? owner, string name, CancellationToken cancellationToken)
    {
        owner ??= await CurrentSchemaAsync();

        // IF NOT EXISTS on an existing trigger does nothing (23ai): checking and enabling it afterwards would switch on a
        // trigger the user disabled, or report errors of a statement that never ran (R5 review).
        if (TriggerDdl.IfNotExists(statement) && await TriggerStatusAsync(owner, name) is not null)
        {
            return;
        }

        var disabled = TriggerDdl.WithDisable(statement);
        var run = new QuerySpec(disabled ?? statement, []);
        DatabaseException? compileError = null;
        try
        {
            // Not cancelled: CREATE TRIGGER does not wait for other sessions' transactions (ADR 0021), and a cancel that
            // lands as it completes would leave a replaced trigger disabled while the editor reports nothing happened.
            await RunDdlAsync(run.Sql, CancellationToken.None);
        }
        catch (DatabaseException error) when (error.ErrorCode == OracleErrorCodes.Code(OracleErrorCodes.CompiledWithErrors))
        {
            compileError = error;
        }

        try
        {
            if (compileError is not null || await TriggerStatusAsync(owner, name) != "VALID")
            {
                var enabled = disabled is null && TriggerDdl.StatedEnabled(statement) != false;
                throw new TriggerCompileException(owner, name, await TriggerErrorsAsync(owner, name), enabled, run, compileError, source: statement);
            }

            if (disabled is not null)
            {
                await session.ExecuteDdlAsync(TriggerDdl.Enable(owner, name), CancellationToken.None);
            }
        }
        catch (DatabaseException error) when (error is not TriggerCompileException)
        {
            throw new TriggerNotCheckedException(owner, name, error) { Statement = run };
        }
        catch (OperationCanceledException closed)
        {
            // "Disconnect session" while this hangs, the only way out as nothing here is cancelled: "cancelled" would say that nothing changed (code review R17, 5).
            throw new TriggerNotCheckedException(owner, name, new DatabaseException(OracleText.SessionDisconnected, null, closed)) { Statement = run };
        }
    }

    /// <summary>Where an unqualified name lands.</summary>
    private async Task<string> CurrentSchemaAsync() =>
        await session.ReadTextAsync(CurrentSchemaSql, [], CancellationToken.None) ?? throw new InvalidOperationException("No current schema.");

    /// <summary>The trigger's <c>ALL_OBJECTS.STATUS</c> (VALID/INVALID); null if there is none – never enable it then.</summary>
    private Task<string?> TriggerStatusAsync(string owner, string name) =>
        session.ReadTextAsync(TriggerStatusSql, [new("owner", owner), new("name", name)], CancellationToken.None);

    /// <summary>
    /// The trigger's compile errors (errors before warnings) through the read path, with the select of the PL/SQL view
    /// (WP-28); empty if they cannot be read – the trigger exists all the same, and that must reach the user.
    /// </summary>
    private async Task<IReadOnlyList<PlSqlError>> TriggerErrorsAsync(string owner, string name)
    {
        try
        {
            var errors = await session.GetErrorsAsync(
                new PlSqlObjectSummary(owner, name, PlSqlKind.Trigger, "INVALID"), CancellationToken.None);
            return [.. errors.OrderBy(e => e.IsWarning)];
        }
        catch (DatabaseException)
        {
            return [];
        }
    }

    private async Task<T> OneAtATimeAsync<T>(Func<Task<T>> write, CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(cancellationToken);
        try
        {
            return await write();
        }
        finally
        {
            _writing.Release();
        }
    }

    private string NextSavepoint(string prefix) =>
        prefix + Interlocked.Increment(ref _counter).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <param name="redone">The write a redo applies again; null for a new statement.</param>
    private async Task<WriteAction> ExecuteCoreAsync(QuerySpec statement, WriteAction? redone, CancellationToken cancellationToken)
    {
        if (session.Transaction.Mode == TransactionMode.ReadOnly)
        {
            // Oracle would refuse as well (ORA-01456); this way the message names the reason.
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        await BeginIfNeededAsync(cancellationToken);
        var savepoint = NextSavepoint("FS_EXEC_");
        await session.SavepointAsync(savepoint, cancellationToken);
        int rows;
        try
        {
            rows = (await session.ExecuteNonQueryAsync(statement.Sql, statement.Parameters, cancellationToken)).Rows;
        }
        catch
        {
            await RollBackFlushAsync(savepoint);
            throw;
        }

        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Statement, DescribeStatement(statement.Sql), rows, DateTimeOffset.Now)
        {
            Statements = [statement],
            RedoOf = redone?.Origin,
        };
        _log.Add(action, savepoint);
        return action;
    }

    /// <summary>A new transaction starts without actions (one that ended elsewhere may have left some behind).</summary>
    private async Task BeginIfNeededAsync(CancellationToken cancellationToken)
    {
        if (session.Transaction.Mode == TransactionMode.None)
        {
            _log.Clear();
            await session.BeginTransactionAsync(cancellationToken);
        }
    }

    /// <summary>"KUNDEN: 2 changed, 1 new, 1 deleted".</summary>
    internal static string DescribeFlush(TableDetails table, IReadOnlyList<PendingOperation> operations)
    {
        var parts = new[] { (OperationKind.Update, OracleText.FlushChanged), (OperationKind.Insert, OracleText.FlushInserted), (OperationKind.Delete, OracleText.FlushDeleted) }
            .Select(p => (Count: operations.Count(o => o.Kind == p.Item1), Text: p.Item2))
            .Where(p => p.Count > 0)
            .Select(p => TextFormat.Format(p.Text, p.Count));
        return $"{table.Table.DisplayName}: {string.Join(", ", parts)}";
    }

    /// <summary>"UPDATE AUFTRAG": the statement's kind and the table it writes.</summary>
    internal static string DescribeStatement(string sql)
    {
        var info = SqlScript.Analyze(sql);
        return info.Tables.FirstOrDefault(t => t.Depth == 0) is { } table ? $"{info.FirstWord} {table.Name}" : info.FirstWord;
    }

    /// <summary>
    /// Back to the savepoint after a failed write. If even that fails, the session is in doubt (usually the connection is
    /// gone): that error is reported instead – a <see cref="DatabaseException"/> from the session, so a lost connection is noticed.
    /// </summary>
    private Task RollBackFlushAsync(string savepoint) => session.RollbackToSavepointAsync(savepoint, CancellationToken.None);

    /// <summary>An UPDATE or DELETE of one row's key must hit exactly that row – the lock before it found the row.</summary>
    private static void OneRow(PendingOperation operation, int rows)
    {
        if (rows != 1)
        {
            throw rows == 0 ? new RowGoneException(operation) : new KeyNotUniqueException(operation, rows);
        }
    }

    /// <returns>The DML that ran (for <see cref="WriteAction.Statements"/>).</returns>
    private async Task<QuerySpec> ApplyAsync(
        TableDetails table, PendingOperation operation, FlushOptions options,
        Dictionary<Guid, RowKey> newKeys, Dictionary<Guid, RowData> stored, CancellationToken cancellationToken)
    {
        switch (operation.Kind)
        {
            case OperationKind.Delete:
            {
                await LockAndCompareAsync(table, operation, options, cancellationToken);
                var delete = DmlBuilder.Delete(table, operation.Key);
                OneRow(operation, (await session.ExecuteNonQueryAsync(delete.Sql, delete.Parameters, cancellationToken)).Rows);
                return delete;
            }

            case OperationKind.Update:
            {
                await LockAndCompareAsync(table, operation, options, cancellationToken);
                var update = DmlBuilder.Update(table, operation.Key, operation.Values);
                var updated = await session.ExecuteNonQueryAsync(update.Sql, update.Parameters, cancellationToken);
                OneRow(operation, updated.Rows);
                if (updated.Outputs.GetValueOrDefault(DmlBuilder.RowIdOutput) is string movedRowId
                    && (operation.Key is not RowKey.RowId before || before.Value != movedRowId))
                {
                    // The primary key changed, or the row moved to another partition (R11 A11): it goes on with the key it has
                    // now (as stored – a trigger may have had a say).
                    newKeys[operation.Change.Id] = await ReadBackAsync(table, operation, movedRowId, stored, cancellationToken);
                }

                return update;
            }

            case OperationKind.Insert:
            {
                var insert = DmlBuilder.Insert(table, operation.Values);
                var result = await session.ExecuteNonQueryAsync(insert.Sql, insert.Parameters, cancellationToken);
                var rowId = result.Outputs.GetValueOrDefault(DmlBuilder.RowIdOutput) as string
                            ?? throw new RefusedException(OracleText.NoRowIdReturned);

                // Reload: defaults, identity values and triggers decide what was stored – and the row's real key.
                newKeys[operation.Change.Id] = await ReadBackAsync(table, operation, rowId, stored, cancellationToken);
                return insert;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation.Kind, null);
        }
    }

    /// <summary>
    /// The key of the row at <paramref name="rowId"/> as stored, and the row itself into <paramref name="stored"/> (A1: what the
    /// database filled in). A row that cannot be read back (a policy hides it, VPD) gets the key from the values written (WP-85:
    /// its ROWID matched no row the grid loads by primary key); the ROWID only if those do not make the key either.
    /// </summary>
    private async Task<RowKey> ReadBackAsync(
        TableDetails table, PendingOperation operation, string rowId, Dictionary<Guid, RowData> stored, CancellationToken cancellationToken)
    {
        var query = QueryBuilder.BuildSelectByRowId(table, rowId);
        var row = await session.ReadRowAsync(query, table, cancellationToken);
        if (row is not null)
        {
            stored[operation.Change.Id] = row;
        }

        return row?.Key ?? WrittenKey.Of(table, operation) ?? new RowKey.RowId(rowId);
    }

    /// <summary>
    /// Locks the row and checks it still holds what the change was based on (<see cref="PendingOperation.Expected"/>; by ROWID
    /// and for a delete the whole row, R11 A2) – unless the user chose to overwrite.
    /// </summary>
    private async Task LockAndCompareAsync(TableDetails table, PendingOperation operation, FlushOptions options, CancellationToken cancellationToken)
    {
        var overwrite = options.Overwrite?.Contains(operation.Change.Id) == true;
        var expected = overwrite ? new Dictionary<int, object?>() : operation.Expected;
        var columns = expected.Keys.Order().ToList();
        var current = await LockAsync(table, operation, expected, options.LockWaitSeconds, cancellationToken) ?? throw new RowGoneException(operation);
        var differences = columns
            .Select((column, i) => (column, actual: current[i]))
            .Where(c => !OracleTypeMapper.ValuesEqual(operation.Expected[c.column], c.actual))
            .Select(c => new ConcurrencyDifference(c.column, operation.Expected[c.column], c.actual))
            .ToList();
        if (differences.Count > 0)
        {
            throw new ConcurrencyConflictException(operation, differences);
        }
    }

    /// <summary>
    /// Current values of the columns of <paramref name="expected"/> with the row locked; null if the row is gone. A key that matches several
    /// rows (a primary key disabled after the table was opened) is refused here, before any row's values are compared.
    /// </summary>
    private async Task<object?[]?> LockAsync(
        TableDetails table, PendingOperation operation, IReadOnlyDictionary<int, object?> expected, int waitSeconds, CancellationToken cancellationToken)
    {
        var spec = DmlBuilder.Lock(table, operation.Key, expected.Keys.Order().ToList(), waitSeconds);
        var (values, rows) = await session.LockAsync(spec, table, expected, cancellationToken);
        if (rows > 1)
        {
            throw new KeyNotUniqueException(operation, rows);
        }

        return values;
    }
}
