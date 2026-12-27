using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// R4b: the one way statements of the SQL editor, the designer and the LINQ console run – read, write and DDL with the
/// SQL history, the change overview, lock holders and what follows afterwards.
/// </summary>
public sealed class StatementRunnerTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestApp _app = new();

    private StatementRunner Runner => _app.Lifecycle.Statements;

    private static readonly SqlVariable Id = new("id", SqlVariableType.Number, "4711");

    private static StatementLog Log(string sql) => new(sql, [Id]);

    [Fact]
    public async Task A_query_reads_its_first_page_and_goes_into_the_history_with_its_variables()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        QuerySpec? read = null;
        _app.ReadSql = (query, _) =>
        {
            read = query;
            return Task.FromResult(new SqlPage([], [[1m], [2m]], IsLastPage: false, TimeSpan.FromMilliseconds(42)));
        };
        var query = new QuerySpec("SELECT * FROM kunden WHERE id = :id", []);

        var outcome = await Runner.ReadAsync(scope.Workspaces.Active!.Id, query, 500, Log("SELECT * FROM kunden WHERE id = :id"), Ct);

        Assert.Same(query, read);
        Assert.Equal(2, outcome.FirstPage?.Rows.Count);
        var entry = Assert.Single(outcome.History!);
        Assert.Equal((2, true, false, TimeSpan.FromMilliseconds(42)), (entry.Rows, entry.MoreRows, entry.Changed, entry.Elapsed));
        Assert.Equal([Id], entry.Variables);
        Assert.Equal([query.Sql], (await _app.History.LoadAsync(profile.Id, Ct)).Select(h => h.Sql));
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS4: a history on a share that does not answer held up each result. It is waited for once, and the
    /// entries are written in order when it answers.
    /// </summary>
    [Fact]
    public async Task A_history_that_does_not_answer_holds_up_no_result()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var workspace = scope.Workspaces.Active!.Id;
        _app.ReadSql = (_, _) => Task.FromResult(new SqlPage([], [], IsLastPage: true, TimeSpan.Zero));
        var answer = new TaskCompletionSource();
        _app.History.Adding = () => answer.Task;

        foreach (var sql in new[] { "SELECT 1 FROM dual", "SELECT 2 FROM dual", "SELECT 3 FROM dual" })
        {
            var outcome = await Runner.ReadAsync(workspace, new QuerySpec(sql, []), 500, new StatementLog(sql, []), Ct).WaitAsync(Wait.Limit, Ct);
            Assert.NotNull(outcome.FirstPage);
            Assert.Null(outcome.History);
        }

        answer.SetResult();
        Assert.Equal(["SELECT 3 FROM dual", "SELECT 2 FROM dual", "SELECT 1 FROM dual"], (await _app.History.LoadAsync(profile.Id, Ct)).Select(h => h.Sql));
    }

    /// <summary>Code review of R28, 5: two statements ending together – the first took the second's entry for its own, and lost its history.</summary>
    [Fact]
    public async Task Two_statements_at_once_both_get_their_history()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        _app.ReadSql = (_, _) => Task.FromResult(new SqlPage([], [], IsLastPage: true, TimeSpan.Zero));
        TaskCompletionSource[] started = [new(), new()], go = [new(), new()];
        Runner.HistoryWait = Wait.Limit; // on a busy machine the entry held here took longer than the second of the app
        var next = 0;
        _app.History.Adding = () =>
        {
            var i = next++;
            started[i].SetResult();
            return go[i].Task;
        };

        var one = Runner.ReadAsync(a.Workspaces.Active!.Id, new QuerySpec("SELECT 1 FROM dual", []), 500, new StatementLog("SELECT 1 FROM dual", []), Ct);
        await started[0].Task.WaitAsync(Wait.Limit, Ct);
        var two = Runner.ReadAsync(b.Workspaces.Active!.Id, new QuerySpec("SELECT 2 FROM dual", []), 500, new StatementLog("SELECT 2 FROM dual", []), Ct);
        await Task.Delay(50, Ct); // time for the second to take its place
        go[0].SetResult();

        Assert.Equal(["SELECT 1 FROM dual"], (await one.WaitAsync(Wait.Limit, Ct)).History?.Select(h => h.Sql));
        go[1].SetResult();
        Assert.NotNull((await two.WaitAsync(Wait.Limit, Ct)).History);
    }

    [Fact]
    public async Task On_prod_the_history_keeps_no_values_and_without_a_log_nothing_goes_into_it()
    {
        var profile = TestApp.Profile("Prod", ConnectionKind.Prod);
        var scope = await _app.OpenAsync(profile);
        var workspace = scope.Workspaces.Active!.Id;

        await Runner.ReadAsync(workspace, new QuerySpec("SELECT 1 FROM dual", []), 500, null, Ct); // the LINQ console
        var logged = await Runner.ReadAsync(workspace, new QuerySpec("SELECT :id FROM dual", []), 500, Log("SELECT :id FROM dual"), Ct);

        Assert.Equal("", Assert.Single(Assert.Single(logged.History!).Variables).Value);
        Assert.Single(await _app.History.LoadAsync(profile.Id, Ct));

        // Oracle 23 writes the row's values into its message (C9): only the codes stay.
        _app.ReadSql = (_, _) => throw new DatabaseException("ORA-01722: unable to convert string value containing 'Muster' to a number", "ORA-01722");
        var failed = await Runner.ReadAsync(workspace, new QuerySpec("SELECT 1 FROM dual", []), 500, Log("SELECT 1 FROM dual"), Ct);
        Assert.Equal("ORA-01722", failed.History![0].Error);
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS8: marked as production later, a connection kept the values of the entries from before in its history,
    /// and each statement wrote them again.
    /// </summary>
    [Fact]
    public async Task On_prod_the_entries_from_before_lose_their_values_too()
    {
        var profile = TestApp.Profile("Prod", ConnectionKind.Prod);
        await _app.History.AddAsync(profile.Id, new FerretSharp.Core.Workspaces.SqlHistoryEntry("SELECT :id FROM dual", DateTimeOffset.Now, TimeSpan.Zero, null, false, false,
            "ORA-01722: unable to convert string value containing 'Muster' to a number", [Id]), Ct);
        var scope = await _app.OpenAsync(profile);

        await Runner.ReadAsync(scope.Workspaces.Active!.Id, new QuerySpec("SELECT 1 FROM dual", []), 500, new StatementLog("SELECT 1 FROM dual", []), Ct);

        var before = (await _app.History.LoadAsync(profile.Id, Ct))[1];
        Assert.Equal(("SELECT :id FROM dual", "ORA-01722", ""), (before.Sql, before.Error, Assert.Single(before.Variables).Value));
    }

    /// <summary>
    /// Deep review 3.83.0 SQL run, C3: each way could lose the token – "Cancel" then did nothing. Nothing stays of a cancelled statement,
    /// and the workspace is free again.
    /// </summary>
    [Theory]
    [InlineData("query")]
    [InlineData("dml")]
    [InlineData("block")]
    [InlineData("ddl")]
    public async Task A_cancel_reaches_the_statement_at_the_database(string kind)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task HangAsync()
        {
            reached.TrySetResult();
            return new TaskCompletionSource().Task;
        }

        _app.OnExecute = _app.OnDdl = HangAsync;
        _app.ReadSql = async (_, ct) =>
        {
            await HangAsync().WaitAsync(ct);
            throw new InvalidOperationException("not reached");
        };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var running = kind switch
        {
            "query" => Runner.ReadAsync(workspace.WorkspaceId, new QuerySpec("SELECT 1 FROM dual", []), 500, null, cancel.Token),
            "dml" => Runner.WriteAsync(sql, new QuerySpec("DELETE FROM kunden", []), null, cancel.Token),
            "block" => Runner.PlSqlAsync(sql, new QuerySpec("BEGIN p; END;", []), null, cancel.Token),
            _ => Runner.DdlAsync(workspace.WorkspaceId, "DROP TABLE kunden", null, cancel.Token),
        };
        await reached.Task.WaitAsync(Wait.Limit, Ct);
        await cancel.CancelAsync();
        var outcome = await running.WaitAsync(Wait.Limit, Ct);

        Assert.True(outcome.Cancelled);
        Assert.Empty(_app.RanDdl);
        Assert.Empty(scope.Workspaces.ActionsOf(workspace.WorkspaceId));
        var (free, _) = _app.Editing.TryBegin(workspace.WorkspaceId, WorkKind.Ddl);
        Assert.NotNull(free);
        free.Dispose();
    }

    /// <summary>A27: a trigger that exists but could not be checked changed the schema like one that does not compile.</summary>
    [Fact]
    public async Task A_trigger_that_could_not_be_checked_changed_the_schema()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailDdl = _ => new TriggerNotCheckedException("APP_USER", "TRG", new DatabaseException("busy", "ORA-00054"));

        var outcome = await Runner.DdlAsync(scope.Workspaces.Active!.Id, "CREATE TRIGGER trg BEFORE INSERT ON kunden BEGIN NULL; END;", null, Ct);

        Assert.Equal((true, "ORA-00054"), (outcome.SchemaChanged, outcome.Error?.ErrorCode));
    }

    /// <summary>
    /// What the SQL editor says about a write afterwards (review 3.54.0, C5: only "open" had a test): undone in the same
    /// transaction, or gone with the transaction.
    /// </summary>
    [Fact]
    public async Task A_write_undone_is_undone_and_one_rolled_back_has_ended()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        await Runner.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'a'", []), Log("UPDATE kunden SET name = 'a'"), Ct); // keeps the transaction open
        var outcome = await Runner.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'x'", []), Log("UPDATE kunden SET name = 'x'"), Ct);
        var written = Assert.IsType<WriteAction>(outcome.Written);
        WriteFate Fate() => WorkspaceEditing.FateOf(scope.Workspaces, workspace.WorkspaceId, written.Id, outcome.Transaction);

        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.Equal(WriteFate.Undone, Fate());

        Assert.True(await _app.Editing.RollbackAsync(workspace));
        Assert.Equal(WriteFate.Ended, Fate());
    }

    [Fact]
    public async Task A_write_goes_into_the_transaction_and_the_change_overview_learns_its_tab()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        var table = _app.AddPendingWork(scope);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (tab, command) =>
        {
            if (command == TabCommand.ReloadAfterTyping)
            {
                reloaded.Add(tab);
            }
        };

        var outcome = await Runner.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'x'", []), Log("UPDATE kunden SET name = 'x'"), Ct);

        var written = Assert.IsType<WriteAction>(outcome.Written);
        Assert.Same(sql, _app.Editing.SourceOf(workspace, written));
        Assert.Equal(scope.Workspaces.TransactionOf(workspace.WorkspaceId)?.StartedAt, outcome.Transaction);
        Assert.Equal(WriteFate.Open, WorkspaceEditing.FateOf(scope.Workspaces, workspace.WorkspaceId, written.Id, outcome.Transaction));
        var entry = Assert.Single(outcome.History!);
        Assert.Equal((1, true), (entry.Rows, entry.Changed));
        Assert.Empty(reloaded); // the caller says when its statements are done

        await Runner.FinishAsync(workspace.WorkspaceId, wrote: true, changedSchema: false);

        Assert.Equal([table], reloaded);
        Assert.Null(_app.Shell.Notice); // no DDL: the schema stays
    }

    /// <summary>
    /// WP-100 (code review): an exception left a SQL editor run while an UPDATE ran – the tabs still reload as if it had
    /// written; when following fails too, that is only logged, the editor throws the first exception on.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_an_exception_left_a_run_the_statement_in_flight_still_reloads_the_tabs(bool followingFails)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var table = _app.AddPendingWork(scope);
        var reloaded = new List<WorkspaceTab>();
        _app.Shell.TabCommandRequested += (tab, command) =>
        {
            if (command == TabCommand.ReloadAfterTyping)
            {
                reloaded.Add(tab);
                if (followingFails)
                {
                    throw new InvalidOperationException("The tab is gone.");
                }
            }
        };

        await Runner.FinishAfterErrorAsync(workspace.WorkspaceId, [], SqlScript.Analyze("UPDATE kunden SET name = 'x'"));

        Assert.Equal([table], reloaded);
    }

    /// <summary>WP-94: a PL/SQL block runs like a write – its output comes along, ↶ takes it back, it is never redone.</summary>
    [Fact]
    public async Task A_plsql_block_runs_in_the_transaction_with_its_output_and_is_undone_but_not_redone()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        const string block = "BEGIN p(:id); END;";
        await Runner.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'a'", []), null, Ct); // opens the session
        _app.Editors[^1].PlSqlOutput = ["done", null];

        var outcome = await Runner.PlSqlAsync(sql, new QuerySpec(block, [new QueryParameter("id", 4711m)]), Log(block), Ct);

        var run = Assert.IsType<PlSqlRun>(outcome.PlSql);
        Assert.Equal(["done", null], run.Output);
        Assert.False(run.TransactionEnded);
        var written = Assert.IsType<WriteAction>(outcome.Written);
        Assert.Equal((WriteActionKind.PlSql, "PL/SQL-Block"), (written.Kind, written.Description));
        Assert.Same(sql, _app.Editing.SourceOf(workspace, written));
        Assert.Equal(WriteFate.Open, WorkspaceEditing.FateOf(scope.Workspaces, workspace.WorkspaceId, written.Id, outcome.Transaction));
        var entry = Assert.Single(outcome.History!, h => h.Sql == block);
        Assert.Equal((null, true), (entry.Rows, entry.Changed));

        Assert.True(await _app.Editing.UndoLastAsync(workspace));
        Assert.Equal(WriteFate.Undone, WorkspaceEditing.FateOf(scope.Workspaces, workspace.WorkspaceId, written.Id, outcome.Transaction));
        Assert.Equal("Ein PL/SQL-Block wird nicht wiederholt – im SQL-Editor neu ausführen.", _app.Editing.RedoBlocker(workspace));

        // WP-100: the buttons check this only when drawn – a click as they redraw is refused with the same notice, not asked
        // about, and a confirmation that reaches the redo anyway runs nothing.
        await _app.Lifecycle.RequestRedo(workspace, written);
        Assert.Null(_app.Lifecycle.ConfirmRedo);
        Assert.Null(await _app.Editing.RedoStatementAsync(workspace, written.Id, TestContext.Current.CancellationToken));
        Assert.Equal("Ein PL/SQL-Block wird nicht wiederholt – im SQL-Editor neu ausführen.", _app.Shell.Notice?.Text);
        Assert.Equal(WriteFate.Undone, WorkspaceEditing.FateOf(scope.Workspaces, workspace.WorkspaceId, written.Id, outcome.Transaction));
    }

    /// <summary>
    /// Review WP-94, 1: after a block committed through dynamic SQL, the grid still showed its write as written – a commit
    /// then made it pending again ("transaction ended without commit"), and writing it again inserted the row twice. The
    /// same when the block failed after it had ended the transaction (review 3.75.0 write path, C3, M18).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grid_writes_are_forgotten_when_a_plsql_block_ended_the_transaction_and_a_commit_keeps_them_out(bool failedAfter)
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var table = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        table.Changes!.AddRow(); // pending, not written: stays
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        if (failedAfter)
        {
            _app.Editors[^1].FailPlSql = _ => new PlSqlException(new DatabaseException("unhandled", "ORA-06510"), [], false, transactionEnded: true);
        }
        else
        {
            _app.Editors[^1].PlSqlEndsTransaction = true;
        }

        var reloads = 0;
        _app.Shell.TabCommandRequested += (tab, command) => reloads += tab == table && command == TabCommand.ReloadAfterTyping ? 1 : 0;

        var outcome = await Runner.PlSqlAsync(sql, new QuerySpec("BEGIN EXECUTE IMMEDIATE 'COMMIT'; RAISE PROGRAM_ERROR; END;", []), null, Ct);

        Assert.Equal((!failedAfter, failedAfter), (outcome.PlSql?.TransactionEnded == true, outcome.Error is PlSqlException { TransactionEnded: true }));
        Assert.Null(outcome.Written);
        Assert.Empty(scope.Workspaces.ActionsOf(workspace.WorkspaceId));
        Assert.Equal((1, 0), (table.Changes.PendingCount, table.Changes.FlushedCount));
        await Runner.FinishAsync(workspace.WorkspaceId, wrote: true, changedSchema: false);
        Assert.Equal(1, reloads); // once, after the run (review WP-94, second pass C)
        Assert.True(await _app.Editing.CommitAsync(workspace));
        Assert.Equal("Änderungen committet.", _app.Shell.Notice?.Text);
    }

    /// <summary>Deep review 3.84.0 write path, C: what was typed over a row the ended transaction had inserted goes with it – and is said.</summary>
    [Fact]
    public async Task Edits_dropped_with_the_transaction_a_block_ended_are_named()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var table = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        var written = Assert.Single(table.Changes!.Changes);
        table.Changes.SetValue(new RowData(written.Key, [1m]), 0, "7");
        Assert.Equal(1, table.Changes.PendingCount);

        _app.Editing.TransactionEndedOutside(workspace.WorkspaceId);

        Assert.Equal(0, table.Changes.PendingCount);
        Assert.Equal(TextFormat.Plural(1, GridText.Editing_PendingDroppedWithTransactionOne, GridText.Editing_PendingDroppedWithTransactionOther), _app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task A_failed_plsql_block_brings_its_output_and_a_locked_workspace_refuses_it()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var sql = new SqlTab(workspace.WorkspaceId, "SQL 1");
        workspace.Add(sql);
        await Runner.WriteAsync(sql, new QuerySpec("UPDATE kunden SET name = 'a'", []), null, Ct);
        _app.Editors[^1].FailPlSql = _ => new PlSqlException(new DatabaseException("stop here", "ORA-20001"), ["before"], false, transactionEnded: false);

        var failed = await Runner.PlSqlAsync(sql, new QuerySpec("BEGIN p; END;", []), null, Ct);

        var error = Assert.IsType<PlSqlException>(failed.Error);
        Assert.Equal("ORA-20001", error.ErrorCode);
        Assert.Equal(["before"], error.Output);
        Assert.False(failed.Refused);

        _app.Editors[^1].ReadOnly = true;
        var refused = await Runner.PlSqlAsync(sql, new QuerySpec("BEGIN p; END;", []), null, Ct);
        Assert.True(refused.Refused);
    }

    [Fact]
    public async Task Ddl_changes_the_schema_and_finishing_reloads_it()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        const string ddl = """ALTER TABLE "APP_USER"."KUNDEN" ADD ("FAX" VARCHAR2(30 BYTE))""";

        var outcome = await Runner.DdlAsync(scope.Workspaces.Active!.Id, ddl, StatementLog.Of(ddl), Ct);

        Assert.True(outcome.SchemaChanged);
        Assert.Equal([ddl], _app.RanDdl);
        Assert.True(Assert.Single(outcome.History!).Ddl);

        await Runner.FinishAsync(scope.Workspaces.Active!.Id, wrote: false, changedSchema: true);
        Assert.Equal("Schema geändert – Explorer und offene Tabs zeigen den neuen Stand.", _app.Shell.Notice?.Text);
    }

    /// <summary>Review 3.31.0, A10: the password of ALTER USER stood in the history (and on failure in the log).</summary>
    [Fact]
    public async Task A_password_in_the_text_does_not_go_into_the_history()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        const string ddl = "ALTER USER app IDENTIFIED BY geheim";

        var outcome = await Runner.DdlAsync(scope.Workspaces.Active!.Id, ddl, StatementLog.Of(ddl), Ct);

        Assert.Equal([ddl], _app.RanDdl); // runs as typed
        Assert.Equal("ALTER USER app IDENTIFIED BY ***", Assert.Single(outcome.History!).Sql);
        Assert.DoesNotContain("geheim", Assert.Single(await _app.History.LoadAsync(profile.Id, Ct)).Sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ddl_on_a_table_another_session_holds_names_who_it_is()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var holder = new LockHolder(42, "APP_USER", "jdoe", "PC-1234", "MeineApp.exe", null, null);
        _app.LockHolders = [holder];
        _app.FailDdl = _ => new DatabaseException("ORA-00054: Ressource belegt", "ORA-00054");
        const string ddl = """ALTER TABLE "APP_USER"."KUNDEN" DROP COLUMN "FAX" """;

        var outcome = await Runner.DdlAsync(scope.Workspaces.Active!.Id, ddl.TrimEnd(), StatementLog.Of(ddl.TrimEnd()), Ct);

        Assert.False(outcome.SchemaChanged);
        Assert.Equal("ORA-00054", outcome.Error?.ErrorCode);
        Assert.Equal(TestApp.Kunden.Ref, outcome.Lock?.Table);
        Assert.Equal([holder], outcome.Lock?.Holders);
        var entry = Assert.Single(outcome.History!);
        Assert.False(entry.Ddl);
        Assert.NotNull(entry.Error);
    }

    [Fact]
    public async Task An_error_goes_into_the_history_a_refusal_and_a_cancel_do_not()
    {
        var profile = TestApp.Profile("Test");
        var scope = await _app.OpenAsync(profile);
        var workspace = scope.Workspaces.Active!.Id;
        var query = new QuerySpec("SELECT * FROM gibt_es_nicht", []);

        _app.ReadSql = (_, _) => Task.FromException<SqlPage>(new DatabaseException("ORA-00942: Tabelle oder View nicht vorhanden", "ORA-00942"));
        var failed = await Runner.ReadAsync(workspace, query, 500, Log(query.Sql), Ct);
        _app.ReadSql = (_, _) => Task.FromException<SqlPage>(new RefusedException("Nicht erlaubt."));
        var refused = await Runner.ReadAsync(workspace, query, 500, Log(query.Sql), Ct);
        _app.ReadSql = (_, _) => Task.FromCanceled<SqlPage>(new CancellationToken(canceled: true));
        var cancelled = await Runner.ReadAsync(workspace, query, 500, Log(query.Sql), Ct);

        Assert.Equal(("ORA-00942", false, false), (failed.Error?.ErrorCode, failed.Refused, failed.Cancelled));
        Assert.Equal(("Nicht erlaubt.", true), (refused.Error?.Message, refused.Refused));
        Assert.Null(refused.History);
        Assert.True(cancelled.Cancelled);
        Assert.Null(cancelled.Error);
        Assert.Null(cancelled.History);
        Assert.NotNull(Assert.Single(await _app.History.LoadAsync(profile.Id, Ct)).Error);
    }

    [Fact]
    public async Task Discarding_the_transaction_before_ddl_rolls_back_the_writes_and_keeps_pending_edits()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var workspace = _app.WorkspaceOf(scope);
        var tab = _app.AddPendingWork(scope);
        Assert.True(await _app.Editing.FlushAsync(workspace));
        tab.Changes!.AddRow();

        Assert.True(await Runner.DiscardTransactionAsync(workspace));

        Assert.Equal((2, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Null(_app.Lifecycle.OpenTransactionOf(workspace.WorkspaceId));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
