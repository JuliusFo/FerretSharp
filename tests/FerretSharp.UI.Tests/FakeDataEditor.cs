using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.Tests;

/// <summary>
/// A workspace session's editor without a database: writes write nothing but become actions of a <see cref="WriteLog"/>,
/// so undo up to an action and redo behave as with Oracle (WP-30). The transaction follows the session's (R11 C1): the
/// first write opens it, commit, rollback and <see cref="End"/> close it; without one there are no actions and nothing to
/// undo, and the next write opens a new one. A locked session (<see cref="ReadOnly"/>, Prod by default) refuses to write as
/// the session does.
/// One call at a time, like <c>OracleDataEditor</c>: the calls come from pool threads (no UI dispatcher in the tests).
/// Review 3.40.0, C1: statements go through the session's own guards (<see cref="StatementGuard"/>), and DDL is refused
/// while something is written and neither committed nor rolled back – as the session does (<c>DdlOnlyWithoutTransaction</c>),
/// so a forgotten rollback before DDL no longer stays green. Review 3.83.0 SQL run, C16: a statement ends with its token, and it opens
/// the transaction before it runs, as the session does – one that fails or is cancelled leaves an open one without a write.
/// </summary>
internal sealed class FakeDataEditor(Func<Func<Task>?> onCommit, Func<string, Exception?>? onDdl = null, Func<Func<Task>?>? onExecute = null, Func<Func<Task>?>? onDdlRun = null) : IDataEditor
{
    private readonly Lock _gate = new();
    private readonly WriteLog _log = new();
    private readonly List<string> _ddl = [];
    private int _savepoints;

    /// <summary>When the open writing transaction began; null without one. Each start is a new value (<c>FateOf</c> compares them).</summary>
    private DateTimeOffset? _started;

    private DateTimeOffset _lastStart;

    private readonly TransactionInfo _readOnly = new(TransactionMode.ReadOnly, DateTimeOffset.Now);

    /// <summary>The transaction ends without commit behind FerretSharp's back (a rollback that failed with the connection).</summary>
    public void End()
    {
        lock (_gate)
        {
            _started = null;
        }
    }

    /// <summary>Commits that reached the session.</summary>
    public int Commits { get; private set; }

    /// <summary>
    /// The session is locked (WP-08): in the read-only transaction of <c>UseReadOnlySnapshotsAsync</c> until
    /// <c>StopReadOnlySnapshotsAsync</c> (TestApp's connection switches it).
    /// </summary>
    public bool ReadOnly { get; set; }

    public TransactionInfo Transaction => ReadOnly ? _readOnly : Locked(() => _started) is { } started ? new(TransactionMode.ReadWrite, started) : TransactionInfo.None;

    /// <summary>Like <c>OracleDataEditor</c>: only while a writing transaction is open.</summary>
    public IReadOnlyList<WriteAction> Actions => Locked(() => _started is null ? [] : (IReadOnlyList<WriteAction>)[.. _log.Actions]);

    public IReadOnlyList<WriteAction> Undone => Locked(() => _started is null ? [] : (IReadOnlyList<WriteAction>)[.. _log.Undone]);

    /// <summary>The rows the next statement reports (to let a redo find other data).</summary>
    public int StatementRows { get; set; } = 1;

    /// <summary>The options of the last flush.</summary>
    public FlushOptions? LastFlush { get; private set; }

    /// <summary>A flush fails with this (a lock or concurrency conflict for the problem dialog, or a database error); null writes.</summary>
    public Func<IReadOnlyList<PendingOperation>, Exception?>? FailFlush { get; set; }

    /// <summary>A rollback fails with this (the connection is gone); null rolls back.</summary>
    public Exception? FailRollback { get; set; }

    /// <summary>The DDL statements run, in order (WP-22).</summary>
    public IReadOnlyList<string> Ddl => Locked(() => (IReadOnlyList<string>)[.. _ddl]);

    /// <summary>The flush waits for this before it writes (a round trip hanging on the VPN); null writes at once.</summary>
    public Func<Task>? HoldFlush { get; set; }

    public async Task<FlushResult> FlushAsync(TableDetails table, IReadOnlyList<PendingOperation> operations, FlushOptions options, CancellationToken cancellationToken)
    {
        if (HoldFlush is { } hold)
        {
            await hold();
        }

        return await FlushNowAsync(table, operations, options);
    }

    private Task<FlushResult> FlushNowAsync(TableDetails table, IReadOnlyList<PendingOperation> operations, FlushOptions options)
    {
        LastFlush = options;
        if (ReadOnly && operations.Count > 0)
        {
            // As OracleDataEditor refuses it (R11 C8).
            return Task.FromException<FlushResult>(new RefusedException(OracleText.WorkspaceReadOnly));
        }

        if (operations.Count == 0)
        {
            return Task.FromResult(FlushResult.Empty);
        }

        if (FailFlush?.Invoke(operations) is { } failure)
        {
            BeginForFailure();
            return Task.FromException<FlushResult>(failure);
        }

        return Task.FromResult(Locked(() =>
        {
            var redone = options.RedoOf is { } id ? _log.CheckRedo(id) : null;
            Begin();
            var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Grid, $"{table.Table.Name}: {operations.Count}", operations.Count, DateTimeOffset.Now)
            {
                Statements = operations.Select(o => new QuerySpec($"{o.Kind} {table.Table.Name}", [])).ToList(),
                RedoOf = redone?.Origin,
            };
            _log.Add(action, Savepoint());
            var keys = operations
                .Where(o => o.Kind == OperationKind.Insert)
                .ToDictionary(o => o.Change.Id, RowKey (_) => new RowKey.RowId("ROW" + _savepoints));
            return new FlushResult(keys) { Action = action };
        }));
    }

    /// <summary>An undo waits for this (a silent path).</summary>
    public Func<Task>? HoldUndo { get; set; }

    public async Task<IReadOnlyList<WriteAction>> UndoToAsync(Guid actionId, Guid newest, CancellationToken cancellationToken)
    {
        await (HoldUndo?.Invoke() ?? Task.CompletedTask);
        return Locked(() =>
        {
            if (_started is null)
            {
                throw new RefusedException(DataText.ActionNoLongerOpen);
            }

            _log.SavepointFor(actionId, newest);
            return _log.TakeBack(actionId);
        });
    }

    public async Task<WriteAction> RedoAsync(Guid actionId, CancellationToken cancellationToken)
    {
        await (HoldCopy?.Invoke(cancellationToken) ?? Task.CompletedTask);
        return Locked(() =>
        {
            var redone = _log.CheckRedo(actionId);
            return redone.Copy is { } copy ? Copy(copy, redone) : Execute(redone.Statements.Single(), redone);
        });
    }

    /// <summary>A copy or redo waits for this (a key another session inserted and has not committed), until its token cancels it.</summary>
    public Func<CancellationToken, Task>? HoldCopy { get; set; }

    /// <summary>The copies written, in order (WP-42).</summary>
    public IReadOnlyList<CopyWrite> Copies => Locked(() => (IReadOnlyList<CopyWrite>)[.. _copies]);

    private readonly List<CopyWrite> _copies = [];

    /// <summary>A copy fails with this (a constraint in the target); null writes.</summary>
    public Func<CopyWrite, Exception?>? FailCopy { get; set; }

    public async Task<WriteAction> CopyAsync(CopyWrite copy, CancellationToken cancellationToken)
    {
        if (ReadOnly)
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await (HoldCopy?.Invoke(cancellationToken) ?? Task.CompletedTask);
        if (FailCopy?.Invoke(copy) is { } failure)
        {
            BeginForFailure();
            throw failure;
        }

        return Locked(() => Copy(copy, null));
    }

    /// <summary>Under <see cref="_gate"/>.</summary>
    private WriteAction Copy(CopyWrite copy, WriteAction? redone)
    {
        Begin();
        _copies.Add(copy);
        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Copy, copy.Description, copy.Rows, DateTimeOffset.Now)
        {
            Statements = [.. copy.Steps.OfType<CopyInsert>().SelectMany(i => i.Batch.Expand())],
            RedoOf = redone?.Origin,
            Copy = copy,
        };
        _log.Add(action, Savepoint());
        return action;
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (Locked(() => _started is null))
        {
            throw new RefusedException(OracleText.NoWriteTransaction);
        }

        await (onCommit()?.Invoke() ?? Task.CompletedTask);
        lock (_gate)
        {
            _log.Clear();
            _started = null;
            Commits++;
        }
    }

    /// <summary>The rollback waits for this before it rolls back (a round trip hanging on the VPN); null at once.</summary>
    public Func<Task>? HoldRollback { get; set; }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        if (HoldRollback is { } hold)
        {
            await hold();
        }

        if (FailRollback is { } failure)
        {
            End(); // the session gives its transaction up before it asks the database (OracleSession.EndTransactionCoreAsync)
            throw failure;
        }

        lock (_gate)
        {
            _log.Clear();
            _started = null;
        }
    }

    public async Task<WriteAction> ExecuteAsync(QuerySpec statement, CancellationToken cancellationToken)
    {
        if (!StatementGuard.IsWrite(statement.Sql))
        {
            throw new InvalidOperationException("Writes only take a single INSERT, UPDATE, DELETE or MERGE statement.");
        }

        if (ReadOnly)
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        await BeganAsync(cancellationToken);
        return Locked(() => Execute(statement, null));
    }

    /// <summary>The transaction is open, the statement at the database: it ends with its token.</summary>
    private async Task BeganAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Begin();
        }

        cancellationToken.ThrowIfCancellationRequested();
        await (onExecute?.Invoke()?.Invoke() ?? Task.CompletedTask).WaitAsync(cancellationToken);
    }

    /// <summary>What the next PL/SQL block writes to DBMS_OUTPUT (WP-94).</summary>
    public IReadOnlyList<string?> PlSqlOutput { get; set; } = [];

    /// <summary>The next PL/SQL block ends the transaction (dynamic SQL past the text check): the actions are gone.</summary>
    public bool PlSqlEndsTransaction { get; set; }

    /// <summary>A PL/SQL block fails with this; null runs it.</summary>
    public Func<string, Exception?>? FailPlSql { get; set; }

    public async Task<PlSqlRun> ExecutePlSqlAsync(QuerySpec statement, CancellationToken cancellationToken)
    {
        if (!StatementGuard.IsPlSql(statement.Sql))
        {
            throw new InvalidOperationException("The PL/SQL path only takes a single block or CALL that does not end the transaction.");
        }

        if (ReadOnly)
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        await BeganAsync(cancellationToken);
        if (FailPlSql?.Invoke(statement.Sql) is { } failure)
        {
            if (failure is PlSqlException { TransactionEnded: true })
            {
                lock (_gate)
                {
                    _log.Clear();
                    _started = null; // the block ended the transaction before it failed
                }
            }

            throw failure;
        }

        return Locked(() =>
        {
            if (PlSqlEndsTransaction)
            {
                _log.Clear();
                _started = null; // like a dynamic COMMIT at the end of the block: no transaction open any more
                return new PlSqlRun(null, PlSqlOutput, false, TransactionEnded: true);
            }

            Begin();
            var action = new WriteAction(Guid.NewGuid(), WriteActionKind.PlSql, OracleDataEditor.DescribePlSql(statement.Sql), 0, DateTimeOffset.Now)
            {
                Statements = [statement],
            };
            _log.Add(action, Savepoint());
            return new PlSqlRun(action, PlSqlOutput, false, TransactionEnded: false);
        });
    }

    public async Task ExecuteDdlAsync(string statement, CancellationToken cancellationToken)
    {
        if (!StatementGuard.IsDdl(statement))
        {
            throw new InvalidOperationException("The schema path only takes a single DDL statement – no TRUNCATE, PL/SQL or bind variables.");
        }

        if (ReadOnly)
        {
            throw new RefusedException(OracleText.WorkspaceReadOnly);
        }

        if (Locked(() => _started is not null))
        {
            throw new RefusedException(OracleText.DdlOnlyWithoutTransaction);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await (onDdlRun?.Invoke()?.Invoke() ?? Task.CompletedTask).WaitAsync(cancellationToken);
        if (onDdl?.Invoke(statement) is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            _ddl.Add(statement);
            _log.Clear();
        }
    }

    private T Locked<T>(Func<T> body)
    {
        lock (_gate)
        {
            return body();
        }
    }

    /// <summary>Under <see cref="_gate"/>.</summary>
    private WriteAction Execute(QuerySpec statement, WriteAction? redone)
    {
        Begin();
        var action = new WriteAction(Guid.NewGuid(), WriteActionKind.Statement, statement.Sql, StatementRows, DateTimeOffset.Now)
        {
            Statements = [statement],
            RedoOf = redone?.Origin,
        };
        _log.Add(action, Savepoint());
        return action;
    }

    private string Savepoint() => "SP" + ++_savepoints;

    /// <summary>The transaction begins before the first statement, and stays open and empty when that fails.</summary>
    private void BeginForFailure()
    {
        lock (_gate)
        {
            Begin();
        }
    }

    /// <summary>Under <see cref="_gate"/>: the first write opens the transaction (<c>BeginIfNeededAsync</c>), without the actions of one before.</summary>
    private void Begin()
    {
        if (_started is null)
        {
            _log.Clear();
            var now = DateTimeOffset.Now;
            _started = _lastStart = now > _lastStart ? now : _lastStart.AddTicks(1);
        }
    }
}
