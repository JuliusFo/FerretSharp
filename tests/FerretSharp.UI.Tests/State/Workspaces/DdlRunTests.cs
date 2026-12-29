using FerretSharp.Core.Ddl;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// DDL of the table designer (WP-23) through <see cref="StatementRunner.RunDdlAsync"/>: statement by statement in the
/// workspace's session, stopping at the first failure, uncommitted changes rolled back first after the confirmation, the
/// schema reloaded and the history written as after DDL in the SQL editor.
/// </summary>
public sealed class DdlRunTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string First = """CREATE INDEX "APP_USER"."IX_A" ON "APP_USER"."KUNDEN" ("ID")""";
    private const string Second = """COMMENT ON TABLE "APP_USER"."KUNDEN" IS 'x'""";
    private const string Third = """ALTER TABLE "APP_USER"."KUNDEN" ADD ("FAX" VARCHAR2(30 BYTE))""";

    [Fact]
    public async Task All_statements_run_in_order_the_schema_is_reloaded_and_the_history_written()
    {
        await using var app = new TestApp();
        var profile = TestApp.Profile("Test");
        var scope = await app.OpenAsync(profile);
        var workspace = scope.Workspaces.Active!.Id;
        var started = new List<string>();
        (DdlRunResult Result, Notice? Notice)? ended = null;

        var result = await app.Lifecycle.Statements.RunDdlAsync(workspace, Steps(First, Second), null, started.Add, r => ended = (r, app.Shell.Notice), Ct);

        // R4a: also a run that succeeded is told before the schema is reloaded – the designer drops its session then.
        Assert.Equal((result, (Notice?)null), ended);
        Assert.True(result.Succeeded);
        Assert.Equal([First, Second], result.Ran);
        Assert.Equal([First, Second], app.RanDdl);
        Assert.Equal([First, Second], started);
        Assert.Equal("Schema geändert – Explorer und offene Tabs zeigen den neuen Stand.", app.Shell.Notice?.Text);
        var history = await app.History.LoadAsync(profile.Id, Ct);
        Assert.Equal([Second, First], history.Select(h => h.Sql)); // newest first
        Assert.All(history, h => Assert.True(h.Ddl));
    }

    /// <summary>
    /// Review 3.40.0, C1: the fake session refuses DDL while a write is open, as Oracle's session does – the run rolls
    /// back after the confirmation, so it goes through; skipping that rollback would fail here instead of staying green.
    /// </summary>
    [Fact]
    public async Task Ddl_runs_after_the_rollback_and_the_session_refuses_it_while_a_write_is_open()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        var editor = await scope.Workspaces.GetEditorAsync(workspace, Ct);
        await editor.ExecuteAsync(new FerretSharp.Core.Query.QuerySpec("UPDATE KUNDEN SET NAME = 'x'", []), Ct);

        var refused = await Assert.ThrowsAsync<RefusedException>(() => editor.ExecuteDdlAsync(First, Ct));
        Assert.StartsWith("DDL läuft nur ohne offene Transaktion", refused.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => editor.ExecuteDdlAsync("TRUNCATE TABLE KUNDEN", Ct));

        var result = await app.Lifecycle.Statements.RunDdlAsync(workspace, Steps(First), app.Lifecycle.OpenTransactionOf(workspace), null, _ => { }, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal([First], app.RanDdl);
    }

    /// <summary>
    /// Review WP-83: cancelling while the open write transaction is rolled back first lets the rollback finish – half a
    /// rollback would leave the transaction unclear – and runs no DDL after it.
    /// </summary>
    [Fact]
    public async Task Cancelling_during_the_rollback_finishes_it_and_runs_no_ddl()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        var editor = await scope.Workspaces.GetEditorAsync(workspace, Ct);
        await editor.ExecuteAsync(new FerretSharp.Core.Query.QuerySpec("UPDATE KUNDEN SET NAME = 'x'", []), Ct);
        using var cancelled = new CancellationTokenSource();
        var (rollingBack, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        app.Editors.Single(e => e.Actions.Count > 0).HoldRollback = () =>
        {
            rollingBack.SetResult();
            return release.Task;
        };

        var running = app.Lifecycle.Statements.RunDdlAsync(workspace, Steps(First), app.Lifecycle.OpenTransactionOf(workspace), null, _ => { }, cancelled.Token);
        await rollingBack.Task.WaitAsync(Wait.Limit, Ct);
        await cancelled.CancelAsync();
        release.SetResult();
        var result = await running;

        Assert.True(result.Cancelled);
        Assert.Empty(result.Ran);
        Assert.Empty(app.RanDdl);
        Assert.Null(app.Lifecycle.OpenTransactionOf(workspace)); // rolled back all the same
    }

    /// <summary>
    /// The other windows are asked first whether a value is being typed (up to 2 s): cancelled, or written in meanwhile, the open transaction
    /// was rolled back all the same (review of `fix-backlog-input-selection`).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_is_rolled_back_if_the_run_was_cancelled_or_more_was_written_while_another_window_was_asked(bool cancel)
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        await app.WriteAsync(scope);
        using var cancelled = new CancellationTokenSource();
        app.Shell.ShowInOwnWindow(app.AddPendingWork(scope))!.Typing = async () =>
        {
            await (cancel ? cancelled.CancelAsync() : app.WriteAsync(scope));
            return false;
        };

        var result = await app.Lifecycle.Statements.RunDdlAsync(workspace, Steps(First), app.Lifecycle.OpenTransactionOf(workspace), null, _ => { }, cancelled.Token);

        Assert.Equal((cancel, false), (result.Cancelled, result.Succeeded));
        Assert.Equal(cancel ? 1 : 2, app.Lifecycle.OpenTransactionOf(workspace)?.Summary.Actions.Count);
        Assert.Empty(app.RanDdl);
    }

    /// <summary>
    /// Deep review 3.84.0 write path, A15: compared was what stood in the transaction at the click, not what the confirmation had shown – a
    /// statement that ended while it was read went with the rollback, or DDL failed on a transaction nobody had been told of.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_written_while_the_confirmation_was_read_is_not_rolled_back(bool transactionShown)
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        if (transactionShown)
        {
            await app.WriteAsync(scope);
        }

        var shown = app.Lifecycle.OpenTransactionOf(workspace);
        await app.WriteAsync(scope);
        var result = await app.Lifecycle.Statements.RunDdlAsync(workspace, Steps(First), shown, null, null, Ct);

        Assert.Equal(SchemaViewText.Ddl_WrittenMeanwhile, result.Error?.Message);
        Assert.Equal(transactionShown ? 2 : 1, app.Lifecycle.OpenTransactionOf(workspace)?.Summary.Actions.Count);
        Assert.Empty(app.RanDdl);
    }

    /// <summary>
    /// R4a: a statement the schema path refuses stopped the run with an unhandled programming error, after the statements
    /// before it had run (DDL commits each one). All are checked first; nothing runs, nothing is rolled back.
    /// </summary>
    [Fact]
    public async Task A_statement_the_schema_path_refuses_stops_the_run_before_anything_ran()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var pending = app.AddPendingWork(scope);
        const string twoStatements = """ALTER TABLE "APP_USER"."KUNDEN" ADD CHECK (STATUS IN ('A','B');)""";
        DdlRunResult? stopped = null;

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First, twoStatements), app.Lifecycle.OpenTransactionOf(scope.Workspaces.Active!.Id), null, r => stopped = r, Ct);

        Assert.Same(result, stopped);
        Assert.Empty(result.Ran);
        Assert.Equal(twoStatements, result.Failed);
        Assert.Equal("Das sind mehrere Anweisungen – ein „;“ oder eine Zeile nur mit „/“ darin beendet die Anweisung dort.", result.Error?.Message);
        Assert.Empty(app.RanDdl);
        Assert.Equal(1, pending.Changes!.PendingCount); // not discarded: nothing was going to run
    }

    [Fact]
    public async Task The_first_failure_stops_the_rest_and_names_who_holds_the_table()
    {
        await using var app = new TestApp();
        var profile = TestApp.Profile("Test");
        var scope = await app.OpenAsync(profile);
        var holder = new LockHolder(42, "APP_USER", "jdoe", "PC-1234", "MeineApp.exe", "FerretSharp", "Workspace 2");
        app.LockHolders = [holder];
        app.FailDdl = sql => sql == Second ? new DatabaseException("Sperre …", "ORA-00054") : null;

        (DdlRunResult Result, Notice? Notice)? stopped = null;
        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First, Second, Third), null, null, r => stopped = (r, app.Shell.Notice), Ct);

        // Told before the schema is reloaded (which may rebuild the designer's tab), with the same result.
        Assert.Equal((result, (Notice?)null), stopped);
        Assert.Equal(3, result.Total);
        Assert.False(result.Succeeded);
        Assert.Equal([First], result.Ran);
        Assert.Equal(Second, result.Failed);
        Assert.Equal("ORA-00054", result.Error?.ErrorCode);
        Assert.Equal([holder], result.Lock?.Holders);
        Assert.Equal([First], app.RanDdl); // the third did not run
        Assert.NotNull(app.Shell.Notice); // what ran changed the schema: reloaded
        var history = await app.History.LoadAsync(profile.Id, Ct);
        Assert.Equal([(Second, false), (First, true)], history.Select(h => (h.Sql, h.Ddl)));
        Assert.NotNull(history[0].Error);
    }

    /// <summary>
    /// WP-26: a trigger that does not compile is created all the same (disabled). The run stops there with its message, and
    /// the schema is reloaded although no statement succeeded – the explorer shows the new, invalid trigger.
    /// </summary>
    [Fact]
    public async Task A_trigger_that_does_not_compile_stops_the_run_and_still_reloads_the_schema()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        const string trigger = """CREATE OR REPLACE TRIGGER "APP_USER"."KUNDEN_AUD" AFTER INSERT ON "APP_USER"."KUNDEN" FOR EACH ROW BEGIN x; END;""";
        var compileError = new TriggerCompileException("APP_USER", "KUNDEN_AUD",
            [new PlSqlError(PlSqlPart.Spec, 1, 99, "PLS-00201: Bezeichner 'X' muss deklariert werden", false)], isEnabled: false, statement: null);
        app.FailDdl = sql => sql == trigger ? compileError : null;
        var noted = new List<(Guid, string)>();
        app.Lifecycle.DdlRan = (connection, sql) => noted.Add((connection.Id, sql));

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(trigger, Second), null, null, null, Ct);

        Assert.Equal([(scope.Id, trigger)], noted); // it is there, so it is the user's own change in the schema history (review 3.86.0, C3)

        Assert.Empty(result.Ran);
        Assert.Equal(trigger, result.Failed);
        Assert.Same(compileError, result.Error);
        Assert.Contains("1:99 PLS-00201", result.Error!.Display, StringComparison.Ordinal);
        Assert.Empty(app.RanDdl); // the comment after it did not run
        Assert.Equal("Schema geändert – Explorer und offene Tabs zeigen den neuen Stand.", app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task A_cancelled_statement_is_no_error_and_the_schema_says_what_became_of_it()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        app.FailDdl = _ => new OperationCanceledException();

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First, Second), null, null, null, Ct);

        Assert.True(result.Cancelled);
        Assert.Null(result.Error);
        Assert.Equal(First, result.Failed);
        Assert.Empty(result.Ran);
        Assert.True(result.Uncertain); // Oracle commits DDL at once: it may have run (review 3.83.0 table-design, A11)
        Assert.NotNull(app.Shell.Notice);
    }

    [Fact]
    public async Task Cancelled_before_a_statement_starts_it_did_not_run()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First), null, null, null, cts.Token);

        Assert.True(result is { Cancelled: true, Uncertain: false });
        Assert.Null(app.Shell.Notice);
    }

    /// <summary>The rollback the confirmation promised fails: nothing runs, and the caller hears of it like of any end.</summary>
    [Fact]
    public async Task A_rollback_that_fails_runs_no_ddl()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        await app.WriteAsync(scope);
        app.Editors.Single(e => e.Actions.Count > 0).HoldRollback = () => throw TestApp.LostError();
        DdlRunResult? ended = null;

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First), app.Lifecycle.OpenTransactionOf(scope.Workspaces.Active!.Id), null, r => ended = r, Ct);

        Assert.True(result.NotDiscarded);
        Assert.Equal(result, ended);
        Assert.Empty(app.RanDdl);
    }

    /// <summary>Review 3.83.0 table-design, A2: it counted as a run that succeeded, and rolled the transaction back for nothing.</summary>
    [Fact]
    public async Task Nothing_to_run_is_no_success_and_leaves_the_transaction()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        DdlRunResult? ended = null;

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, [], app.Lifecycle.OpenTransactionOf(scope.Workspaces.Active!.Id), null, r => ended = r, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(result, ended);
        Assert.Null(app.Shell.Notice);
    }

    /// <summary>
    /// R4a: the confirmation discarded every pending edit of the workspace, although DDL commits only the transaction. Now
    /// it rolls back the transaction: written grid changes become pending again, pending ones stay.
    /// </summary>
    [Fact]
    public async Task The_open_transaction_is_rolled_back_first_and_pending_edits_stay()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var tab = app.AddPendingWork(scope);
        var workspaceId = scope.Workspaces.Active!.Id;
        Assert.True(await app.Editing.FlushAsync(app.WorkspaceOf(scope)));
        tab.Changes!.AddRow();
        var (workspace, summary) = app.Lifecycle.OpenTransactionOf(workspaceId)!.Value;
        Assert.Equal((1, 1), (summary.Pending, summary.Flushed));

        var result = await app.Lifecycle.Statements.RunDdlAsync(workspaceId, Steps(First), app.Lifecycle.OpenTransactionOf(workspaceId), null, null, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal((2, 0), (tab.Changes.PendingCount, tab.Changes.FlushedCount));
        Assert.Null(app.Lifecycle.OpenTransactionOf(workspaceId));
        Assert.Equal([First], app.RanDdl);
    }

    [Fact]
    public async Task Pending_edits_alone_are_no_open_transaction_and_stay()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspaceId = scope.Workspaces.Active!.Id;
        Assert.Null(app.Lifecycle.OpenTransactionOf(workspaceId));
        var tab = app.AddPendingWork(scope);

        Assert.Null(app.Lifecycle.OpenTransactionOf(workspaceId));
        Assert.True((await app.Lifecycle.Statements.RunDdlAsync(workspaceId, Steps(First), null, null, null, Ct)).Succeeded);
        Assert.Equal(1, tab.Changes!.PendingCount);
    }

    /// <summary>
    /// WP-47 (decision of the user: what builds on the schema waits for the check): with the schema shown from the cache,
    /// DDL runs only once the check read it again – the explorer then shows the database, not the cached list.
    /// </summary>
    [Fact]
    public async Task Ddl_waits_until_the_cached_schema_was_read_again()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var schema = scope.Active.Schema!;
        schema.Fill(new SchemaState(schema.Owner, DateTimeOffset.Now.AddDays(-1), [new TableSummary(schema.Owner, "ALT", TableKind.Table)], [], [], []));
        bool? checkingAtDdl = null;
        app.FailDdl = _ =>
        {
            checkingAtDdl = schema.IsChecking;
            return null;
        };

        var running = app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(Second), null, null, _ => { }, Ct);
        await Task.Delay(100, Ct); // room for the DDL to run too early – it must not
        Assert.Null(checkingAtDdl);
        Assert.False(running.IsCompleted);

        await app.Lifecycle.CheckCachedSchemaAsync(scope, schema);
        var result = await running.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.True(result.Succeeded);
        Assert.False(checkingAtDdl);
        Assert.False(schema.IsFromCache);
        Assert.Equal([TestApp.Kunden], schema.Tables);
    }

    /// <summary>
    /// Review 3.76.0 structure, B13: DDL ran on the workspace's session but counted nowhere – the leave dialog and the
    /// auto-reconnect did not see it hold the session, and a commit waited behind it without a word. It counts like a write,
    /// and it does not start beside one.
    /// </summary>
    [Fact]
    public async Task Ddl_holds_the_session_like_a_write_and_does_not_start_beside_one()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        var workspace = scope.Workspaces.Active!.Id;
        bool? held = null;
        app.FailDdl = _ =>
        {
            held = app.Editing.HoldsSession(workspace) && app.Editing.IsBusy(workspace);
            return null;
        };

        Assert.True((await app.Lifecycle.Statements.DdlAsync(workspace, First, null, Ct)).Error is null);
        Assert.True(held);
        Assert.False(app.Editing.HoldsSession(workspace));

        using (app.Editing.TryBegin(workspace, WorkKind.Write).Run)
        {
            var refused = await app.Lifecycle.Statements.DdlAsync(workspace, Second, null, Ct);
            Assert.True(refused.Refused);
            Assert.Equal([First], app.RanDdl);
        }
    }

    private static IReadOnlyList<DdlStep> Steps(params string[] statements) => [.. statements.Select(s => new DdlStep("KUNDEN", DdlStepKind.AddColumn, s))];

    /// <summary>Deep review 3.86.0 schema-objects, part C: every statement that ran is noted as the user's own for the schema history (WP-120), one that failed is not.</summary>
    [Fact]
    public async Task Ddl_that_ran_is_noted_for_the_schema_history_and_ddl_that_failed_is_not()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        app.FailDdl = sql => sql == Third ? new DatabaseException("ORA-01430", "ORA-01430") : null;
        var noted = new List<(Guid, string)>();
        app.Lifecycle.DdlRan = (connection, sql) => noted.Add((connection.Id, sql));

        await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First, Second, Third), null, null, null, Ct);

        Assert.Equal([(scope.Id, First), (scope.Id, Second)], noted);
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A7: the connection went, or the run was cancelled, while the statement was at the database: it may have run all the same, and then the
    /// change is the user's own. One refused is not noted.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ddl_whose_end_is_not_known_is_noted_as_well(bool cancelled)
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        using var cancel = new CancellationTokenSource();
        app.OnDdl = cancelled ? () => cancel.CancelAsync() : null;
        app.FailDdl = _ => cancelled ? null : TestApp.LostError();
        var noted = new List<string>();
        app.Lifecycle.DdlRan = (_, sql) => noted.Add(sql);

        var result = await app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First, Second), null, null, null, cancel.Token);

        Assert.True(result.Uncertain);
        Assert.Equal([First], noted);
    }

    /// <summary>Code review of R38, K4: cancelled while the run still waited for the check of the cached schema, the statement never reached the database.</summary>
    [Fact]
    public async Task Ddl_that_did_not_reach_the_database_is_not_noted()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Test"));
        scope.Active.Schema!.Fill(scope.Active.Schema.State!); // from the cache, not checked yet
        using var cancel = new CancellationTokenSource();
        var noted = new List<string>();
        app.Lifecycle.DdlRan = (_, sql) => noted.Add(sql);

        var running = app.Lifecycle.Statements.RunDdlAsync(scope.Workspaces.Active!.Id, Steps(First), null, null, null, cancel.Token);
        await cancel.CancelAsync();

        Assert.True((await running.WaitAsync(Wait.Limit, Ct)).Cancelled);
        Assert.Empty(noted);
    }
}
