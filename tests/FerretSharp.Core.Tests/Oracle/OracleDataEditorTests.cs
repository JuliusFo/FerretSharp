using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Oracle;

/// <summary>
/// The error exits of <see cref="OracleDataEditor"/> against <see cref="FakeWriteSession"/> (review 3.75.0 write path, C2):
/// whatever a write runs into, nothing of it stays – back to its savepoint – and the action list holds only what the
/// transaction still holds. The ways through Oracle itself are in the integration tests (<c>EditingTests</c> and others).
/// </summary>
public sealed class OracleDataEditorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ColumnInfo Col(string name, string type) => new(name, type, null, true, null, null, true, false, null, 0);

    private static readonly TableDetails Customers = new(
        new TableSummary("APP", "CUSTOMERS", TableKind.Table), [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2")], ["ID"], [], false);

    private static readonly RowKey Key = new RowKey.PrimaryKey([1m]);

    private readonly FakeWriteSession _session = new();

    private OracleDataEditor Editor() => new(_session);

    private static PendingOperation Operation(OperationKind kind) =>
        new(new RowChange(Key, [1m, "Old"]), kind, Key, kind == OperationKind.Delete ? new Dictionary<int, object?>() : new Dictionary<int, object?> { [1] = "New" }, new Dictionary<int, object?>());

    private Task<FlushResult> FlushAsync(OracleDataEditor editor, OperationKind kind = OperationKind.Update) =>
        editor.FlushAsync(Customers, [Operation(kind)], new FlushOptions(), Ct);

    private static QuerySpec Statement(string sql) => new(sql, []);

    /// <summary>
    /// Connection lost in the DML: the error goes on as it is (the workspace notices the loss), not as a write problem of the
    /// row. If even the rollback to the savepoint fails, that error is reported – the session is in doubt. Cancelled: back to
    /// the savepoint as well (a write the break did not stop may have run).
    /// </summary>
    [Theory]
    [InlineData("lost")]
    [InlineData("lost, rollback fails")]
    [InlineData("cancelled")]
    public async Task A_flush_that_does_not_get_through_goes_back_to_its_savepoint_and_says_why(string what)
    {
        var editor = Editor();
        _session.NonQuery = _ => what == "cancelled" ? throw new OperationCanceledException() : throw new DatabaseException("lost", "ORA-03113");
        if (what == "lost, rollback fails")
        {
            _session.RollbackToSavepointFails = new DatabaseException("gone", "ORA-03114");
        }

        var error = await Record.ExceptionAsync(() => FlushAsync(editor));

        switch (what)
        {
            case "cancelled":
                Assert.IsType<OperationCanceledException>(error);
                break;
            default:
                var lost = Assert.IsType<DatabaseException>(error);
                Assert.True(lost.IsConnectionLost);
                Assert.Equal(what == "lost" ? "ORA-03113" : "ORA-03114", lost.ErrorCode);
                break;
        }

        Assert.Equal(["BEGIN", "SAVEPOINT FS_FLUSH_1", "LOCK", "DML UPDATE", "ROLLBACK TO FS_FLUSH_1"], _session.Calls);
        Assert.Empty(editor.Actions);
    }

    /// <summary>A statement of the SQL editor likewise (C11): one the cancel did not stop would stay in the transaction, while the tab says it was taken back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_statement_that_fails_or_is_cancelled_goes_back_to_its_savepoint(bool cancelled)
    {
        var editor = Editor();
        _session.NonQuery = _ => cancelled ? throw new OperationCanceledException() : throw new DatabaseException("unique", "ORA-00001");

        var error = await Record.ExceptionAsync(() => editor.ExecuteAsync(Statement("UPDATE CUSTOMERS SET NAME = 'x'"), Ct));

        Assert.Equal(cancelled, error is OperationCanceledException);
        Assert.Equal(["BEGIN", "SAVEPOINT FS_EXEC_1", "DML UPDATE", "ROLLBACK TO FS_EXEC_1"], _session.Calls);
        Assert.Empty(editor.Actions);
    }

    /// <summary>The lock found the row, the DML then hit none or several (a key the lock did not see the same way).</summary>
    [Theory]
    [InlineData(OperationKind.Update, 0)]
    [InlineData(OperationKind.Delete, 0)]
    [InlineData(OperationKind.Update, 2)]
    [InlineData(OperationKind.Delete, 2)]
    public async Task A_write_that_hits_no_row_or_several_after_the_lock_leaves_nothing(OperationKind kind, int rows)
    {
        var editor = Editor();
        _session.NonQuery = _ => new NonQueryResult(rows, new Dictionary<string, object?>());

        var error = await Record.ExceptionAsync(() => FlushAsync(editor, kind));

        if (rows == 0)
        {
            Assert.IsType<RowGoneException>(error);
        }
        else
        {
            Assert.Equal(rows, Assert.IsType<KeyNotUniqueException>(error).Rows);
        }

        Assert.Equal("ROLLBACK TO FS_FLUSH_1", _session.Calls[^1]);
        Assert.Empty(editor.Actions);
    }

    /// <summary>A row the copy updates is gone at the lock, or the UPDATE hits no row or several (M14): the whole copy goes.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    public async Task A_copy_whose_row_is_gone_or_not_one_leaves_nothing(int locked, int updated)
    {
        var editor = Editor();
        _session.Lock = _ => new LockedRows(locked == 0 ? null : [], locked);
        _session.NonQuery = _ => new NonQueryResult(updated, new Dictionary<string, object?>());
        var batch = new BatchSpec("INSERT INTO CUSTOMERS", [], 2);
        var copy = new CopyWrite("Copy", [new CopyInsert(Customers, batch), new CopyUpdate(Customers, Key, new Dictionary<int, object?> { [1] = "New" })]);

        var error = await Assert.ThrowsAsync<CopyFailedException>(() => editor.CopyAsync(copy, Ct));

        Assert.Contains(DataText.RowGone, error.Message);
        Assert.Equal("ROLLBACK TO FS_COPY_1", _session.Calls[^1]);
        Assert.Empty(editor.Actions);
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, C1 and A45: a copy cancelled at its second step kept the rows of the first in the
    /// transaction, in no list – the next commit would have taken them; a target row changed since the preview was overwritten.
    /// </summary>
    [Theory]
    [InlineData("cancelled")]
    [InlineData("changed since")]
    [InlineData("locked session")]
    [InlineData("as the preview showed")]
    [InlineData("changed by a trigger of the copy's own insert")] // code review R20, K3: refused for good, reading again did not help
    public async Task A_copy_writes_all_its_steps_or_none(string what)
    {
        var editor = Editor();
        _session.Lock = _ => new LockedRows([what switch
        {
            "changed since" => "Someone else's",
            "changed by a trigger of the copy's own insert" when _session.Calls.Contains("BATCH") => "By the trigger",
            _ => "Old",
        }], 1);
        _session.NonQuery = sql => what == "cancelled" && sql.StartsWith("UPDATE", StringComparison.Ordinal)
            ? throw new OperationCanceledException()
            : new NonQueryResult(1, new Dictionary<string, object?>());
        var copy = new CopyWrite("Copy", [
            new CopyInsert(Customers, new BatchSpec("INSERT INTO CUSTOMERS", [], 2)),
            new CopyUpdate(Customers, Key, new Dictionary<int, object?> { [1] = "New" }) { Expected = new Dictionary<int, object?> { [1] = "Old" } },
        ]);
        if (what == "locked session")
        {
            _session.Transaction = new TransactionInfo(TransactionMode.ReadOnly, DateTimeOffset.Now);
        }

        var error = await Record.ExceptionAsync(() => editor.CopyAsync(copy, Ct));

        if (what is "as the preview showed" or "changed by a trigger of the copy's own insert")
        {
            Assert.Null(error);
            Assert.Equal(2, Assert.Single(editor.Actions).Rows); // the session counts one per statement here
            return;
        }

        Assert.Equal(what switch { "cancelled" => typeof(OperationCanceledException), "changed since" => typeof(CopyFailedException), _ => typeof(RefusedException) }, error!.GetType());
        Assert.Equal(what == "locked session" ? [] : ["ROLLBACK TO FS_COPY_1"], _session.Calls.TakeLast(1));
        Assert.Empty(editor.Actions);
    }

    /// <summary>
    /// A PL/SQL block that failed goes back to its savepoint, the writes before it stay. One that ended the transaction –
    /// failing afterwards (M23) or not – took its savepoint and every write before it along: the list forgets them, also
    /// while the session goes on in the new transaction the block opened.
    /// </summary>
    [Theory]
    [InlineData("failed")]
    [InlineData("failed after ending the transaction")]
    [InlineData("ended the transaction")]
    public async Task A_plsql_block_that_fails_or_ends_the_transaction_leaves_the_list_as_the_transaction_is(string what)
    {
        var editor = Editor();
        var before = await editor.ExecuteAsync(Statement("UPDATE CUSTOMERS SET NAME = 'x'"), Ct);
        _session.PlSql = () => what switch
        {
            "ended the transaction" => new PlSqlResult([], false, TransactionEnded: true),
            _ => throw new PlSqlException(new DatabaseException("boom", "ORA-06510"), [], false, transactionEnded: what != "failed"),
        };

        var error = await Record.ExceptionAsync(() => editor.ExecutePlSqlAsync(Statement("BEGIN pkg.run; END;"), Ct));

        Assert.Equal(what != "ended the transaction", error is PlSqlException);
        Assert.Equal(what == "failed" ? [before] : [], editor.Actions);
        Assert.Equal(what == "failed", _session.Calls[^1] == "ROLLBACK TO FS_PLSQL_2");
    }

    /// <summary>
    /// A grid flush and a statement of one workspace at once (R3a: one could fail with "a transaction is open already" or lose
    /// its action): the statement waits until the flush is done, then both are actions of one transaction. Review 3.75.0
    /// write path, C9: here the statement starts while the flush is held at its savepoint; against Oracle the race was met
    /// only by chance (<c>EditingTests</c>).
    /// </summary>
    [Fact]
    public async Task A_flush_and_a_statement_at_once_run_one_after_the_other_in_one_transaction()
    {
        var editor = Editor();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource();
        _session.HoldSavepoint = () => { reached.SetResult(); return held.Task; };
        var flush = FlushAsync(editor);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var statement = editor.ExecuteAsync(Statement("DELETE FROM CUSTOMERS"), Ct);

        Assert.False(statement.IsCompleted);
        Assert.Equal(["BEGIN", "SAVEPOINT FS_FLUSH_1"], _session.Calls);
        held.SetResult();
        var written = (await flush).Action!;
        Assert.Equal([written, await statement], editor.Actions);
        Assert.Single(_session.Calls, "BEGIN");
    }

    /// <summary>
    /// The transaction ended elsewhere (a lost connection, M05): the next write begins a new one, and the actions of the old
    /// one are gone with their savepoints – an undo would roll back to one that no longer exists.
    /// </summary>
    [Fact]
    public async Task A_new_transaction_starts_without_the_actions_of_one_that_ended_elsewhere()
    {
        var editor = Editor();
        await editor.ExecuteAsync(Statement("UPDATE CUSTOMERS SET NAME = 'x'"), Ct);
        _session.EndElsewhere();

        var after = await editor.ExecuteAsync(Statement("DELETE FROM CUSTOMERS"), Ct);

        Assert.Equal([after], editor.Actions);
        Assert.Equal(2, _session.Calls.Count(c => c == "BEGIN"));
    }

    /// <summary>
    /// A trigger without an owner asks for the current schema first. A connection lost there goes on as the database's
    /// error – an AggregateException around it was neither a lost connection nor a cancel to the caller (code review R11 #3).
    /// </summary>
    [Theory]
    [InlineData("lost")]
    [InlineData("cancelled")]
    public async Task A_trigger_whose_schema_cannot_be_read_reports_the_error_as_it_is(string what)
    {
        _session.ReadText = _ => what == "cancelled" ? throw new OperationCanceledException() : throw new DatabaseException("lost", "ORA-03113");

        var ddl = Editor().ExecuteDdlAsync("CREATE TRIGGER trg BEFORE INSERT ON customers FOR EACH ROW BEGIN NULL; END;", Ct);

        if (what == "cancelled")
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => ddl);
        }
        else
        {
            Assert.True((await Assert.ThrowsAsync<DatabaseException>(() => ddl)).IsConnectionLost);
        }

        Assert.DoesNotContain(_session.Calls, c => c.StartsWith("DDL", StringComparison.Ordinal));
    }

    /// <summary>Review 3.83.0 SQL run, A27: the trigger exists, only its status could not be read – "failed" alone said that nothing had changed.</summary>
    [Fact]
    public async Task A_trigger_whose_status_cannot_be_read_is_reported_as_created()
    {
        _session.ReadText = _ => throw new DatabaseException("lost", "ORA-03113");

        var error = await Assert.ThrowsAsync<TriggerNotCheckedException>(() =>
            Editor().ExecuteDdlAsync("CREATE TRIGGER app.trg BEFORE INSERT ON customers FOR EACH ROW BEGIN NULL; END;", Ct));

        Assert.True(error.IsConnectionLost);
        Assert.Contains("APP.TRG", error.Message, StringComparison.Ordinal);
        Assert.Contains("DDL", _session.Calls);
    }

    /// <summary>Code review R17, 5: "Disconnect session" while the check hangs said "cancelled", as if there were no trigger.</summary>
    [Fact]
    public async Task A_trigger_whose_check_ends_with_the_session_is_reported_as_created()
    {
        _session.ReadText = _ => throw new OperationCanceledException("closed");

        var error = await Assert.ThrowsAsync<TriggerNotCheckedException>(() =>
            Editor().ExecuteDdlAsync("CREATE TRIGGER app.trg BEFORE INSERT ON customers FOR EACH ROW BEGIN NULL; END;", Ct));

        Assert.False(error.IsConnectionLost); // the user's own step
        Assert.Contains("die Session wurde getrennt", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.84.0 write path, C: "overwrite" is chosen for one row – the others of the write are compared as ever.</summary>
    [Fact]
    public async Task Overwriting_one_row_does_not_overwrite_the_next()
    {
        var editor = Editor();
        PendingOperation Changed(decimal id) => new(new RowChange(new RowKey.PrimaryKey([id]), [id, "Old"]), OperationKind.Update, new RowKey.PrimaryKey([id]),
            new Dictionary<int, object?> { [1] = "New" }, new Dictionary<int, object?> { [1] = "Old" });
        var (first, second) = (Changed(1m), Changed(2m));
        _session.Lock = columns => new LockedRows([.. columns.Select(object? (_) => "Someone's")], 1);

        var conflict = await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            editor.FlushAsync(Customers, [first, second], new FlushOptions { Overwrite = new HashSet<Guid> { first.Change.Id } }, Ct));

        Assert.Same(second, conflict.Operation);
    }

    [Fact]
    public async Task A_commit_that_fails_with_the_transaction_still_open_keeps_what_can_be_undone()
    {
        var editor = Editor();
        await FlushAsync(editor);
        _session.CommitFails = new DatabaseException("internal error", "ORA-00600");

        await Assert.ThrowsAsync<DatabaseException>(() => editor.CommitAsync(Ct));

        Assert.Single(editor.Actions);
    }
}
