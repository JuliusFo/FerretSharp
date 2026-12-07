using FerretSharp.Core.Query;

namespace FerretSharp.Core.Tests.Query;

/// <summary>WP-94, ADR 0053: the text check of a PL/SQL block, and how the SQL editor plans blocks and CALLs.</summary>
public sealed class SqlPlSqlTests
{
    private const string ClosingCommitBlock = """
        -- debug data for one row (not processed)
        declare
          v_id number;
        begin
          insert into orders (status, created) values (1, systimestamp)
          returning order_id into v_id;

          insert into order_lines (order_id, item_id) values (v_id, :item_id);

          commit;
          dbms_output.put_line('created: ' || v_id);
        end;
        """;

    [Theory]
    [InlineData("BEGIN NULL; END;")]
    [InlineData("BEGIN DBMS_OUTPUT.PUT_LINE('COMMIT; ROLLBACK;'); END;")] // in a string
    [InlineData("BEGIN NULL; -- COMMIT;\n/* ROLLBACK; */ END;")] // in comments
    [InlineData("BEGIN commit_log(1); pkg.commit; v.rollback := 1; END;")] // names, a package's method
    [InlineData("DECLARE drop_count NUMBER := 0; BEGIN NULL; END;")]
    [InlineData("BEGIN x := CASE WHEN a = 1 THEN 2 ELSE 3 END; END;")]
    [InlineData("BEGIN \"COMMIT\"; END;")] // a quoted name is no statement word
    [InlineData("BEGIN EXECUTE IMMEDIATE 'COMMIT'; END;")] // dynamic SQL: only the transaction ID tells
    public void A_block_without_transaction_control_has_no_problem(string block) => Assert.Null(SqlPlSql.ProblemOf(block));

    [Theory]
    [InlineData("BEGIN INSERT INTO t VALUES (1); ROLLBACK; END;", "ROLLBACK")]
    [InlineData("BEGIN UPDATE t SET a = 1; EXCEPTION WHEN OTHERS THEN ROLLBACK; RAISE; END;", "ROLLBACK")]
    [InlineData("BEGIN SAVEPOINT a; END;", "SAVEPOINT")]
    [InlineData("begin set transaction read only; end;", "SET")]
    [InlineData("BEGIN IF a THEN ALTER SESSION SET nls_language = 'GERMAN'; END IF; END;", "ALTER")]
    [InlineData("BEGIN LOOP drop table t; END LOOP; END;", "DROP")]
    [InlineData("BEGIN <<again>> TRUNCATE TABLE t; END;", "TRUNCATE")]
    [InlineData("BEGIN NULL; ELSE GRANT SELECT ON t TO u; END;", "GRANT")]
    [InlineData("BEGIN COMMIT; INSERT INTO t VALUES (1); END;", "COMMIT")]
    [InlineData("BEGIN $IF TRUE $THEN NULL; $END COMMIT; NULL; END;", "COMMIT")] // review WP-94, 2: after conditional compilation
    [InlineData("BEGIN $IF a $THEN NULL; $ELSE ROLLBACK; $END NULL; END;", "ROLLBACK")]
    // Review 3.75.0, A9 (measured): an autonomous transaction commits past DISABLE COMMIT IN PROCEDURE, the ID stays.
    [InlineData("DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN DELETE FROM t; EXECUTE IMMEDIATE 'COMMIT'; END;", SqlPlSql.AutonomousTransaction)]
    [InlineData("DECLARE PROCEDURE log IS pragma autonomous_transaction; BEGIN NULL; END; BEGIN log; END;", SqlPlSql.AutonomousTransaction)]
    [InlineData("DECLARE PRAGMA \"AUTONOMOUS_TRANSACTION\"; BEGIN COMMIT; END;", SqlPlSql.AutonomousTransaction)] // code review R10 #5: Oracle takes it quoted
    public void A_statement_that_ends_the_transaction_is_found(string block, string word)
    {
        var problem = SqlPlSql.ProblemOf(block);

        Assert.NotNull(problem);
        Assert.Equal(word, problem.Word);
        Assert.Equal(word, block.Substring(problem.Start, problem.Length).Replace("\"", "", StringComparison.Ordinal).ToUpperInvariant());
        Assert.False(problem.ClosingCommit);
        Assert.Null(SqlPlSql.WithoutClosingCommit(block));
    }

    /// <summary>The user's decision: a COMMIT right before the last END is offered to run without it.</summary>
    [Theory]
    [InlineData("BEGIN INSERT INTO t VALUES (1); COMMIT; END;", "BEGIN INSERT INTO t VALUES (1);  END;")]
    [InlineData("BEGIN INSERT INTO t VALUES (1);\n  commit work;\nend demo;", "BEGIN INSERT INTO t VALUES (1);\n  \nend demo;")]
    [InlineData("BEGIN NULL; COMMIT; -- done\nEND;\n", "BEGIN NULL;  -- done\nEND;\n")]
    public void A_closing_commit_can_be_left_out(string block, string without)
    {
        Assert.True(SqlPlSql.ProblemOf(block)!.ClosingCommit);
        Assert.Equal(without, SqlPlSql.WithoutClosingCommit(block));
    }

    [Theory]
    [InlineData("BEGIN BEGIN NULL; COMMIT; END; NULL; END;")] // an inner block's COMMIT is not the last statement
    [InlineData("BEGIN ROLLBACK; COMMIT; END;")] // another problem before it
    [InlineData("BEGIN COMMIT WRITE NOWAIT; END;")]
    [InlineData("BEGIN COMMIT; DBMS_OUTPUT.PUT_LINE('x'); END;")]
    public void Only_a_commit_as_the_last_statement_and_the_only_problem_is_offered(string block)
    {
        Assert.NotNull(SqlPlSql.ProblemOf(block));
        Assert.Null(SqlPlSql.WithoutClosingCommit(block));
    }

    [Fact]
    public void An_autonomous_block_is_refused_with_its_own_reason()
    {
        var info = SqlScript.Analyze("DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN DELETE FROM t; COMMIT; END;");

        Assert.StartsWith("Eine autonome Transaktion (PRAGMA AUTONOMOUS_TRANSACTION) im Block committet selbst", info.Rejection);
    }

    [Fact]
    public void A_commit_before_the_last_statement_is_not_offered_to_be_left_out()
    {
        var info = SqlScript.Analyze(ClosingCommitBlock);

        Assert.True(info.IsPlSql);
        Assert.False(info.BlockProblem!.ClosingCommit);
        Assert.StartsWith("COMMIT im Block würde die Transaktion des Workspaces beenden", info.Rejection);
        Assert.Equal(["item_id"], info.Binds);
    }

    [Fact]
    public void Blocks_and_call_run_exec_does_not()
    {
        Assert.Null(SqlScript.Analyze("BEGIN NULL; END;").Rejection);
        Assert.Null(SqlScript.Analyze("CALL pkg.proc(1)").Rejection);
        Assert.True(SqlScript.Analyze("call p()").IsPlSql);
        Assert.Equal("EXEC ist ein SQL*Plus-Befehl – als Block (BEGIN … END;) oder als CALL name(…) schreiben.", SqlScript.Analyze("exec p(1)").Rejection);
        Assert.False(SqlScript.Analyze("EXEC p(1)").IsPlSql);
        Assert.StartsWith("Der Block endet mit COMMIT", SqlScript.Analyze("BEGIN NULL; COMMIT; END;").Rejection);
        Assert.True(SqlScript.Analyze("BEGIN NULL; END;").Writes);
        Assert.False(SqlScript.Analyze("BEGIN NULL; END;").IsDml);
    }

    [Fact]
    public void A_block_with_a_closing_commit_is_planned_with_the_offer_and_the_place()
    {
        var script = "SELECT 1 FROM dual;\nBEGIN\n  INSERT INTO t VALUES (1);\n  COMMIT;\nEND;\n/\n";
        var plan = SqlScriptPlan.Prepare(SqlScript.Split(script), [], writable: true, single: false);

        var problem = plan.Problem!;
        Assert.Empty(plan.Statements);
        Assert.StartsWith("Statement 2 – nichts ausgeführt: Der Block endet mit COMMIT", problem.Message);
        Assert.Equal("COMMIT", script.Substring(problem.Mark!.Value.Start, problem.Mark.Value.Length));
        Assert.Equal("BEGIN\n  INSERT INTO t VALUES (1);\n  \nEND;", problem.WithoutClosingCommit);

        // The editor runs the statement again with that text: it plans.
        var again = SqlScriptPlan.Prepare([problem.Statement with { Text = problem.WithoutClosingCommit! }], [], writable: true, single: true);
        Assert.Null(again.Problem);
        Assert.True(Assert.Single(again.Statements).Info.IsPlSql);
    }

    [Fact]
    public void Another_problem_in_a_block_is_marked_without_offer()
    {
        var plan = SqlScriptPlan.Prepare(SqlScript.Split("BEGIN ROLLBACK; END;"), [], writable: true, single: true);

        Assert.Equal((6, 8), plan.Problem!.Mark);
        Assert.Null(plan.Problem.WithoutClosingCommit);
    }

    [Fact]
    public void A_block_needs_a_writable_workspace_and_binds_its_variables()
    {
        var locked = SqlScriptPlan.Prepare(SqlScript.Split("BEGIN NULL; END;"), [], writable: false, single: true);
        Assert.Equal("Ein PL/SQL-Block läuft nur in einem beschreibbaren Workspace – dieser ist schreibgeschützt.", locked.Problem!.Message);
        Assert.True(locked.Problem.NeedsUnlock);
        Assert.Null(locked.Problem.Mark);

        var bound = SqlScriptPlan.Prepare(SqlScript.Split("BEGIN p(:id); END;"), [new SqlVariable("id", SqlVariableType.Number, "7")], writable: true, single: true);
        Assert.Equal(7m, Assert.Single(Assert.Single(bound.Statements).Query.Parameters).Value);
    }

    [Fact]
    public void A_block_is_asked_on_prod_and_never_runs_before_ddl()
    {
        var block = SqlScriptPlan.Prepare(SqlScript.Split("BEGIN NULL; END;"), [], writable: true, single: true);
        Assert.True(block.NeedsConfirmation(prod: true));
        Assert.False(block.NeedsConfirmation(prod: false));

        var beforeDdl = SqlScriptPlan.Prepare(SqlScript.Split("BEGIN NULL; END;\n/\nCREATE TABLE x (id NUMBER);"), [], writable: true, single: false);
        Assert.StartsWith("Statement 2 – nichts ausgeführt: CREATE (DDL) würde die Änderungen von Statement 1", beforeDdl.Problem!.Message);
    }
}
