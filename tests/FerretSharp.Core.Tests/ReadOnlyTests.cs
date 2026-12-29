using System.Reflection;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.ServerLoad;

namespace FerretSharp.Core.Tests;

/// <summary>
/// Reading stays separate from writing (CLAUDE.md, section 2; ADR 0006): the query path refuses anything but plain
/// queries, every statement FerretSharp builds passes that guard, the only write path is internal and refuses DDL, the
/// schema path (WP-22) is internal and takes nothing but single DDL statements, and transaction control exists on the session only.
/// </summary>
public class ReadOnlyTests
{
    [Theory]
    [InlineData("SELECT 1 FROM DUAL")]
    [InlineData("select * from t")]
    [InlineData("  \r\n SELECT * FROM t")]
    [InlineData("-- comment\nSELECT * FROM t")]
    [InlineData("/* multi\nline */ WITH x AS (SELECT 1 FROM DUAL) SELECT * FROM x")]
    [InlineData("SELECT ';' AS semicolon, 'FOR UPDATE' AS text FROM DUAL")]
    [InlineData("SELECT * FROM t;")]
    [InlineData("SELECT \"FOR\" FROM t WHERE \"UPDATE_DATE\" > :p0")]
    // SQL editor (WP-17): comments and literals the editor accepts must not look like a second statement or a lock
    [InlineData("SELECT * FROM t -- the end;\nWHERE id = 1")]
    [InlineData("SELECT * FROM t /* not for update */")]
    [InlineData("SELECT q'[a;b]', q'{for update}' FROM DUAL")]
    [InlineData("SELECT \"A;B\" FROM t")]
    [InlineData("SELECT * FROM t;;")]
    [InlineData("SELECT JSON_OBJECT(name:q'[a;b]') FROM t")]
    [InlineData("SELECT U'a;b', uq'[it's; for update]', 1.5f x FROM t")]
    [InlineData("WITH function (a) AS (SELECT 1 FROM dual) SELECT a FROM function")]
    public void Plain_queries_are_allowed(string sql) => Assert.True(OracleSession.IsReadOnlyStatement(sql), sql);

    [Theory]
    [InlineData("DELETE FROM t")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET c = 1")]
    [InlineData("MERGE INTO t USING s ON (1 = 1) WHEN MATCHED THEN UPDATE SET c = 1")]
    [InlineData("BEGIN DELETE FROM t; END;")]
    [InlineData("DECLARE x NUMBER; BEGIN NULL; END;")]
    [InlineData("CALL p()")]
    [InlineData("ALTER SESSION SET CURRENT_SCHEMA = X")]
    [InlineData("DROP TABLE t")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("LOCK TABLE t IN EXCLUSIVE MODE")]
    [InlineData("COMMIT")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT * FROM t for  update nowait")]
    [InlineData("SELECT 1 FROM DUAL; DELETE FROM t")]
    [InlineData("-- SELECT\nDELETE FROM t")]
    [InlineData("/* SELECT */ DELETE FROM t")]
    [InlineData("SELECTED_ROWS")]
    [InlineData("")]
    [InlineData("-- only a comment")]
    [InlineData("SELECT * FROM t /* ; */ ; DELETE FROM t")]
    [InlineData("SELECT q'[x]' FROM t; DELETE FROM t")]
    // Deep review 3.84.0 outside input, OA1: Oracle ended these literals (measured), the tokenizer did not – and a function wrote.
    [InlineData("WITH FUNCTION f(p VARCHAR2 DEFAULT q'\U0001F600a\U0001F600') RETURN NUMBER IS PRAGMA AUTONOMOUS_TRANSACTION; BEGIN RETURN 1; END; SELECT f FROM dual")]
    [InlineData("WITH FUNCTION f(p VARCHAR2 DEFAULT q'\u00A0a'b\u00A0') RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual")]
    [InlineData("WITH FUNCTION f(p VARCHAR2 DEFAULT q'\u3000a'b\u3000') RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual")]
    [InlineData("SELECT /*+ WITH_PLSQL */ * FROM (WITH FUNCTION f(p VARCHAR2 DEFAULT q'\ra'b\r') RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1 END SELECT f FROM dual")] // whatever may hide the ";"
    [InlineData("SELECT q'\u03A9a\u2603' FROM t WHERE x = '\u03A9'")] // the same replacement character in an 8-bit database
    // Found while reviewing the fix of OA1, all measured on Oracle 23 (ReadGuardTests): more literals and names that end elsewhere.
    [InlineData("SELECT JSON_OBJECT(dummy:q'[a'b]') FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT uq'[a'b]' FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT \u2019a' FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT 1 \u201Da\" FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT \uFF51'[a'b]' FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT 1 \uFF0F* ' */ FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT 1 \uFF0D- '\n FROM (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f FROM dual)")]
    [InlineData("SELECT * FROM t WHERE 1=1dFOR UPDATE")]
    [InlineData("SELECT * FROM t FOR\0UPDATE")]
    [InlineData("SELECT * FROM t\uFF1B DELETE FROM t")]
    [InlineData("SELECT * FROM t FOR /* lock */ UPDATE")]
    [InlineData("(SELECT * FROM t)")]
    public void Everything_else_is_refused(string sql) => Assert.False(OracleSession.IsReadOnlyStatement(sql), sql);

    /// <summary>For SQL of agents nothing hangs on where a literal or a comment ends.</summary>
    [Theory]
    [InlineData("SELECT * FROM t WHERE name = 'M\u00FCller Stra\u00DFe' AND fk = 'withfunctional'", true)]
    [InlineData("WITH x AS (SELECT procedure_id, function$ FROM t) SELECT * FROM x", true)]
    [InlineData("SELECT with_x, function FROM t", true)]
    [InlineData("SELECT ' (WITH FUNCTION f ' FROM t", false)]
    [InlineData("SELECT function FROM (WITH/**/x AS (SELECT 1 FROM t) SELECT * FROM x)", false)] // the price of the rule: no order, no comments
    [InlineData("SELECT ' (WITH /* \u00D7/ b */ FUNCTION f ' FROM t", false)] // second pass of the review: a comment that seems to end
    [InlineData("SELECT ' (WITH /* *\u2044 b */ procedure f ' FROM t", false)]
    [InlineData("SELECT ' (\u0174ITH f\u00FC\u0143CTION ' FROM t", false)] // without accents: fuNCTION
    [InlineData("SELECT ' (\u0174ITH FU\u0143CTI\u00D3N ' FROM t", false)]
    [InlineData("SELECT 'x\uFF07' FROM t", false)] // may become a quote
    [InlineData("SELECT 'a\u00B4b' FROM t", false)]
    [InlineData("SELECT 'a\u2019b' FROM t", false)]
    [InlineData("SELECT '\uFF37\uFF29\uFF34\uFF28' FROM t", false)]
    [InlineData("SELECT ' (with--x\n\0/* a */ /**/procedure ' FROM t", false)]
    [InlineData("SELECT ' (\u0174ITH\u2217\u2215FU\u0143CTI\u00D8N ' FROM t", false)] // what WE8MSWIN1252 and others make ASCII of
    [InlineData("SELECT ' (with\u00B4* a *\u2215\uF8FDunction ) ' FROM t", false)]
    [InlineData("SELECT ' (WITH \u20A7ROC\u2107DURE ) ' FROM t", false)]
    [InlineData("SELECT job_function, LEVEL FROM t START WITH mgr IS NULL CONNECT BY PRIOR id = mgr", true)] // no word of its own
    [InlineData("SELECT * FROM t -- Kunden \u2013 aktiv, \u20AC\n WHERE a = 1 /* WITH FUNCTION, DBMS_XMLGEN */", true)] // comments are taken out
    [InlineData("SELECT /*+ WITH_PLSQL */ a FROM t", true)]
    [InlineData("SELECT * FROM t FOR \u00DAPDATE", false)] // a lock where the database takes the accent off
    [InlineData("SELECT external, access_type FROM all_tables", true)]
    [InlineData("SELECT * FROM EXTERNAL ((a NUMBER) DEFAULT DIRECTORY d ACCESS PARAMETERS (LOGFILE 'x.log'))", false)]
    [InlineData("SELECT * FROM EXTERNAL/**/((a NUMBER) LOCATION (d:'x.csv'))", false)]
    [InlineData("SELECT * FROM t external modify (ACCESS PARAMETERS (LOGFILE d:'x.log'))", false)]
    [InlineData("SELECT * FROM t EXTERNAL MODIFY (REJECT LIMIT UNLIMITED)", false)]
    // OA2: SQL in a literal can be put together, the name of what runs it cannot.
    [InlineData("SELECT DBMS_XMLGEN.GETXML(DBMS_XMLGEN.NEWCONTEXT('WI' || 'TH FUNC' || 'TION f ')) FROM dual", false)]
    [InlineData("SELECT sys.\"DBMS_XMLGEN\".getxml('SELECT 1 FROM dual') FROM dual", false)]
    [InlineData("SELECT 1fdbms_xmlgen.getxml('SELECT 1 FROM dual') FROM dual", false)]
    [InlineData("SELECT owa_util.x('SELECT 1 FROM dual') FROM dual", false)]
    [InlineData("SELECT DBMS_LOB.SUBSTR(text, 100), UTL_MATCH.JARO_WINKLER(a, b) FROM t WHERE ROWNUM < 5", true)]
    [InlineData("SELECT kupv$ft.x('SELECT 1 FROM dual') FROM dual", false)] // internal, its prefix ends with "$"
    [InlineData("SELECT * FROM kupplung JOIN my_dbms_log ON 1 = 1", true)]
    [InlineData("SELECT ctx_id, odm_name FROM t", true)]
    [InlineData("SELECT HTTPURITYPE('http://db01/').GETCLOB() FROM dual", false)]
    [InlineData("SELECT xmlparser.x('a') FROM dual", false)] // a public synonym of DBMS_XMLPARSER
    [InlineData("SELECT APEX_ITEM.SELECT_LIST_FROM_QUERY(1, 'x', 'SELECT 1 FROM dual') FROM dual", false)] // takes a query as text
    [InlineData("SELECT * FROM TABLE(SEM_MATCH('{?a ?b ?c}', NULL, NULL, NULL, '1 = 1'))", false)]
    [InlineData("SELECT application_name FROM apex_applications", true)]
    [InlineData("SELECT 1.fdbms_xmlgen.getxml('SELECT 1 FROM dual') FROM dual", false)] // a number ends behind its point, too
    [InlineData("SELECT t1.my_dbms_log FROM t t1", true)]
    [InlineData("SELECT 1 FROM dual; -- done", true)]
    [InlineData("SELECT * FROM t FOR UPDATE", false)]
    public void A_query_of_an_agent_holds_no_function_clause_and_nothing_that_may_be_read_otherwise(string sql, bool allowed) =>
        Assert.Equal(allowed, AgentSql.Check(sql).Text is not null);

    [Fact]
    public void A_query_of_an_agent_holds_no_half_character() => Assert.Null(AgentSql.Check($"SELECT '{'\uD83D'}' FROM t").Text);

    /// <summary>A script file may be up to 1 MB long, so the limit holds here and not only for the tool's argument.</summary>
    [Theory]
    [InlineData(AgentSql.MaxLength, true)]
    [InlineData(AgentSql.MaxLength + 1, false)]
    public void A_query_of_an_agent_has_a_longest_length(int length, bool allowed) =>
        Assert.Equal(allowed ? null : AgentSqlRefusal.TooLong, AgentSql.Check("SELECT 1 FROM dual".PadRight(length)).Refusal);

    /// <summary>A hint decides the plan the agent asks for; only remarks go.</summary>
    [Fact]
    public void Hints_stay_in_a_query_of_an_agent() =>
        Assert.Equal("SELECT /*+ FULL(t) */  a FROM t", AgentSql.Check("SELECT /*+ FULL(t) */ /*x*/a FROM t").Text);

    /// <summary>The second pass of the review: an expression for the clause took 25 s for 240 KB of <c>with/*</c>.</summary>
    [Fact]
    public void A_long_query_of_an_agent_is_checked_in_one_pass() =>
        Growth.AssertLinear(2_000, n => "SELECT '" + string.Concat(Enumerable.Repeat("with/*1dbms", n)) + "' FROM t", sql => Assert.NotNull(AgentSql.Check(sql).Text));

    [Theory]
    [InlineData("INSERT INTO t (a) VALUES (:p0)")]
    [InlineData("  update t set c = :p0 where id = :p1")]
    [InlineData("-- flush\nDELETE FROM t WHERE ROWID = :rid")]
    [InlineData("UPDATE t SET c = 'a;b' WHERE id = 1")]
    [InlineData("MERGE INTO t USING s ON (t.id = s.id) WHEN MATCHED THEN UPDATE SET c = s.c")] // SQL editor (ADR 0014)
    public void Write_path_accepts_single_dml(string sql) => Assert.True(OracleSession.IsWriteStatement(sql), sql);

    [Theory]
    [InlineData("CREATE TABLE t (id NUMBER)")]
    [InlineData("DROP TABLE t")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("ALTER TABLE t ADD c NUMBER")]
    [InlineData("GRANT SELECT ON t TO x")]
    [InlineData("COMMENT ON TABLE t IS 'x'")]
    [InlineData("MERGE INTO t USING s ON (1 = 1) WHEN MATCHED THEN UPDATE SET c = 1; DROP TABLE t")]
    [InlineData("BEGIN DELETE FROM t; END;")]
    [InlineData("SELECT * FROM t")]
    [InlineData("COMMIT")]
    [InlineData("DELETE FROM t; DROP TABLE t")]
    [InlineData("/* DELETE */ DROP TABLE t")]
    [InlineData("")]
    [InlineData("DELETE FROM t WHERE c = q'[;]'; DROP TABLE t")]
    [InlineData("DELETE FROM t -- ;\n; DROP TABLE t")]
    public void Write_path_refuses_ddl_plsql_and_everything_else(string sql) => Assert.False(OracleSession.IsWriteStatement(sql), sql);

    /// <summary>WP-22, ADR 0019: the schema path takes DDL the SQL editor runs – a single statement, nothing else.</summary>
    [Theory]
    [InlineData("CREATE TABLE t (id NUMBER PRIMARY KEY, name VARCHAR2(40 CHAR))")]
    [InlineData("  alter table t add (c number default 0 not null)")]
    [InlineData("-- schema\nDROP TABLE t")]
    [InlineData("COMMENT ON COLUMN t.c IS 'a;b'")]
    [InlineData("CREATE OR REPLACE VIEW v AS SELECT * FROM t")]
    [InlineData("CREATE INDEX t_c ON t (c);")]
    [InlineData("ALTER DATABASE LINK remote CONNECT TO app IDENTIFIED BY geheim")] // review 3.54.0, A13: a link, not the database
    [InlineData("GRANT SELECT ON t TO x")]
    [InlineData("ALTER TRIGGER t_bi DISABLE")]
    [InlineData("CREATE TRIGGER t_bi BEFORE INSERT ON t BEGIN NULL; END;")] // WP-26, ADR 0021
    [InlineData("""
        CREATE OR REPLACE TRIGGER "APP"."KUNDE_AUDIT"
        AFTER DELETE OR INSERT OR UPDATE ON KUNDE
        REFERENCING OLD AS OLD NEW AS NEW
        FOR EACH ROW
        DECLARE
        trans CHAR(1);
        BEGIN
        IF DELETING THEN
        INSERT INTO AUDIT_KUNDE (AUDIT_ID, AUDIT_TRANS, KUNDE_ID) VALUES (AUDIT_ID_SEQ.NEXTVAL, 'D', :old.KUNDE_ID);
        ELSE
        IF INSERTING THEN trans := 'I';
        ELSIF :new.NAME <> :old.NAME OR (:new.NAME IS NULL AND :old.NAME IS NOT NULL) THEN trans := 'U';
        ELSE GOTO ende;
        END IF;
        INSERT INTO AUDIT_KUNDE (AUDIT_ID, AUDIT_TRANS, KUNDE_ID) VALUES (AUDIT_ID_SEQ.NEXTVAL, trans, :new.KUNDE_ID);
        END IF;
        <<ende>>
        NULL;
        END;
        """)]
    public void Schema_path_accepts_single_ddl(string sql) => Assert.True(OracleSession.IsDdlStatement(sql), sql);

    [Theory]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("ALTER TABLE t TRUNCATE PARTITION p2025")] // review 3.31.0, A9: like TRUNCATE
    [InlineData("ALTER TABLE t DROP SUBPARTITION sp1")]
    [InlineData("FLASHBACK TABLE t TO TIMESTAMP SYSTIMESTAMP")]
    [InlineData("PURGE RECYCLEBIN")]
    [InlineData("-- schema\nDROP TABLE t PURGE")] // review 3.40.0, SE-8: past the recycle bin
    [InlineData("DROP USER app CASCADE")]
    [InlineData("DROP TABLESPACE ts INCLUDING CONTENTS")] // review 3.44.0, A14
    [InlineData("DROP CLUSTER c INCLUDING TABLES")]
    [InlineData("DROP PLUGGABLE DATABASE pdb1 INCLUDING DATAFILES")]
    [InlineData("ALTER TABLE t MOVE INCLUDING ROWS WHERE id <= 5")] // review 3.70.0, A3
    [InlineData("DROP TYPE pt FORCE")]
    [InlineData("ALTER TYPE at DROP ATTRIBUTE b CASCADE")]
    [InlineData("ALTER FLASHBACK ARCHIVE fa PURGE ALL")] // review 3.83.0, A20
    [InlineData("DROP FLASHBACK ARCHIVE fa")]
    [InlineData("ALTER TABLE t NO FLASHBACK ARCHIVE")] // review 3.83.0 SQL run, A21
    [InlineData("<<l>> DROP TABLE t")]
    [InlineData("ALTER DATABASE CLOSE")]
    [InlineData("ALTER SESSION SET CURRENT_SCHEMA = X")]
    [InlineData("ALTER SYSTEM KILL SESSION '1,2'")]
    [InlineData("CREATE OR REPLACE PROCEDURE p AS BEGIN NULL; END;")]
    [InlineData("CREATE OR REPLACE PACKAGE BODY p AS END;")]
    [InlineData("CREATE OR REPLACE TRIGGER x AFTER LOGON ON DATABASE BEGIN NULL; END;")]
    [InlineData("CREATE TRIGGER x BEFORE DDL ON app.SCHEMA BEGIN NULL; END;")]
    [InlineData("-- CREATE TRIGGER t BEFORE INSERT ON t\nBEGIN NULL; END;")]
    [InlineData("BEGIN EXECUTE IMMEDIATE 'DROP TABLE t'; END;")]
    [InlineData("CALL p()")]
    [InlineData("COMMIT")]
    [InlineData("DELETE FROM t")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("SELECT * FROM t")]
    [InlineData("CREATE TABLE t (id NUMBER); DROP TABLE u")]
    [InlineData("DROP TABLE t; DELETE FROM u")]
    [InlineData("COMMENT ON TABLE t IS 'x' -- ;\n; TRUNCATE TABLE t")]
    [InlineData("/* CREATE */ TRUNCATE TABLE t")]
    [InlineData("ALTER TABLE t MODIFY c DEFAULT :p0")]
    [InlineData("")]
    public void Schema_path_refuses_truncate_plsql_binds_and_everything_else(string sql) => Assert.False(OracleSession.IsDdlStatement(sql), sql);

    /// <summary>WP-94, ADR 0053: the PL/SQL path takes a block or a CALL – nothing in its text may end the transaction.</summary>
    [Theory]
    [InlineData("BEGIN NULL; END;")]
    [InlineData("-- note\nDECLARE n NUMBER; BEGIN SELECT 1 INTO n FROM dual; END;")]
    [InlineData("BEGIN INSERT INTO t VALUES (:id); DBMS_OUTPUT.PUT_LINE('commit; rollback'); END;")]
    [InlineData("BEGIN p_commit_log; x.commit; END;")] // a call named so, a method of a package
    [InlineData("BEGIN EXECUTE IMMEDIATE 'COMMIT'; END;")] // dynamic SQL: the transaction ID tells afterwards
    [InlineData("call pkg.proc(:a, 2)")]
    [InlineData("<<l>> BEGIN NULL; END;")] // review 3.83.0 SQL run, A32
    public void PlSql_path_accepts_a_block_or_a_call(string sql) => Assert.True(OracleSession.IsPlSqlStatement(sql), sql);

    [Theory]
    [InlineData("BEGIN INSERT INTO t VALUES (1); COMMIT; END;")]
    [InlineData("BEGIN UPDATE t SET a = 1; EXCEPTION WHEN OTHERS THEN ROLLBACK; RAISE; END;")]
    [InlineData("BEGIN SAVEPOINT a; END;")]
    [InlineData("BEGIN SET TRANSACTION READ ONLY; END;")]
    [InlineData("BEGIN IF 1 = 1 THEN ALTER SESSION SET CURRENT_SCHEMA = x; END IF; END;")]
    [InlineData("BEGIN <<l>> DROP TABLE t; END;")]
    [InlineData("BEGIN LOOP TRUNCATE TABLE t; END LOOP; END;")]
    [InlineData("BEGIN $IF TRUE $THEN NULL; $END COMMIT; END;")] // review WP-94, 2
    [InlineData("CALL p();")]
    [InlineData("CALL p(); DROP TABLE t")]
    [InlineData("EXEC p(1)")]
    [InlineData("EXECUTE p(1)")]
    [InlineData("CREATE OR REPLACE PROCEDURE p AS BEGIN NULL; END;")]
    [InlineData("CREATE OR REPLACE TRIGGER x BEFORE INSERT ON t BEGIN NULL; END;")]
    [InlineData("SELECT * FROM t")]
    [InlineData("DELETE FROM t")]
    [InlineData("DROP TABLE t")]
    [InlineData("COMMIT")]
    [InlineData("")]
    public void PlSql_path_refuses_what_ends_the_transaction_and_everything_else(string sql) =>
        Assert.False(OracleSession.IsPlSqlStatement(sql), sql);

    /// <summary>The other paths do not take PL/SQL: only its own does.</summary>
    [Theory]
    [InlineData("BEGIN NULL; END;")]
    [InlineData("CALL p()")]
    public void Only_the_plsql_path_takes_plsql(string sql)
    {
        Assert.False(OracleSession.IsReadOnlyStatement(sql));
        Assert.False(OracleSession.IsWriteStatement(sql));
        Assert.False(OracleSession.IsDdlStatement(sql));
        Assert.False(OracleSession.IsLockStatement(sql));
    }

    private static List<string> PlainPublicMethods(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    public static TheoryData<Type, string[]> PublicSurfaces => new()
    {
        {
            typeof(OracleSession), [
                "OpenAsync", "DisposeAsync", "SetActionAsync", "PingAsync", "PingIfIdleAsync", "ExecuteReaderAsync",
                "UseReadOnlySnapshotsAsync", "StopReadOnlySnapshotsAsync", "RefreshSnapshotAsync",
                "BeginTransactionAsync", "SavepointAsync", "RollbackToSavepointAsync", "CommitAsync", "RollbackAsync",
                "SendBreaksInBand", // process-wide driver setting before the first connection, ADR 0041
            ]
        },
        // WP-78: AsOf hands out the same read path, each table AS OF SCN; the points are SELECTs of SCN and database name.
        {
            typeof(IDataAccess), [
                "AsOf", "CountAsync", "CurrentPointAsync", "ExplainActualAsync", "PointBackAsync", "ReadAllAsync", "ReadAuditChangesAsync", "ReadByKeysAsync",
                "ReadColumnAllAsync", "ReadDiffAsync", "ReadLobAsync", "ReadPageAsync", "ReadRowVersionsAsync", "ReadSqlAllAsync", "ReadSqlAsync", "RefreshSnapshotAsync",
                "SinceDdlAsync", "UndoReachAsync",
            ]
        },
        { typeof(IRowLookup), ["LookupAsync"] },
        {
            typeof(ISchemaReader), [
                "ExplainAsync", "GetColumnStatisticsAsync", "GetColumnsAsync", "GetConstraintsAsync", "GetCursorAsync", "GetCursorByIdAsync", "GetDdlAsync", "GetDependenciesAsync",
                "GetDetailsAsync", "GetErrorsAsync", "GetExistingAsync", "GetForeignKeysAsync", "GetGrantsAsync", "GetIndexesAsync", "GetKeyNamedColumnsAsync", "GetLockHoldersAsync", "GetNameTakenAsync", "GetNamesElsewhereAsync", "GetObjectInfoAsync", "GetObjectStampsAsync",
                "GetPlSqlInfoAsync", "GetPlSqlObjectsAsync", "GetPrimaryKeysAsync", "GetSchemaGrantsAsync", "GetSchemaSynonymsAsync", "GetSequenceNumbersAsync", "GetSequencesAsync", "GetSessionActivityAsync", "GetSourceAsync", "GetSubprogramsAsync",
                "GetSynonymTargetsAsync", "GetSynonymsAsync", "GetTableTriggersAsync", "GetTablesAsync", "GetTablespacesAsync", "GetTriggerColumnsAsync", "GetUserNamesAsync", "ReadSnapshotAsync", "SearchSourceAsync",
            ]
        },
        { typeof(IDatabaseConnection), ["PingIfIdleAsync", "SetActionAsync", "StopReadOnlySnapshotsAsync", "UseReadOnlySnapshotsAsync"] },
        { typeof(IDatabaseConnector), ["OpenAsync"] },

        // WP-44, ADR 0047: the session beside the workspaces hands out only the read path (WP-78: also AS OF an SCN, and the current SCN;
        // review 3.70.0, A1: giving it up when a read hangs; WP-109: holding it open for watched tabs, and a read in a new read-only
        // snapshot – the read path again; WP-43: the dictionary reader for the data quality check).
        { typeof(ReadSession), ["AsOf", "CurrentPointAsync", "Hold", "ReadAsync", "ReadInNewSnapshotAsync", "ReadSchemaAsync", "Reset"] },
        {
            typeof(IServerLoadReader), [
                "ReadActiveSessionsAsync", "ReadBlockingSessionsAsync", "ReadCountersAsync", "ReadEnvironmentAsync", "ReadFullTextAsync", "ReadStatementInfoAsync", "ReadStatementsAsync", "ReadTopSinceLoadAsync",
            ]
        },
    };

    /// <summary>
    /// R5b: the exact public methods of the session and of the database interfaces – none writes, transaction control only
    /// on the session (not on what the UI sees). A new one fails here until it is added on purpose (review 3.40.0, C6: this
    /// replaced the checks by name, which only knew the names they listed).
    /// </summary>
    [Theory]
    [MemberData(nameof(PublicSurfaces))]
    public void Database_types_offer_exactly_the_known_methods(Type type, string[] expected) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), PlainPublicMethods(type));

    /// <summary>The Oracle classes behind the interfaces offer nothing beyond them (the UI gets the interface, a cast would not help).</summary>
    [Theory]
    [InlineData(typeof(OracleDataAccess), typeof(IDataAccess))]
    [InlineData(typeof(OracleSchemaReader), typeof(ISchemaReader))]
    [InlineData(typeof(OracleServerLoadReader), typeof(IServerLoadReader))]
    public void Oracle_classes_offer_nothing_beyond_their_interface(Type type, Type contract) =>
        Assert.Empty(PlainPublicMethods(type).Except(contract.GetInterfaces().Prepend(contract).SelectMany(PlainPublicMethods)));

    /// <summary>R5b: every path that runs a statement past the guarded reader stays internal – writes, DDL, EXPLAIN PLAN, locking reads.</summary>
    [Theory]
    [InlineData("ExecuteNonQueryAsync")]
    [InlineData("ExecuteDdlAsync")]
    [InlineData("ExplainPlanAsync")]
    [InlineData("ExecuteLockingReaderAsync")]
    [InlineData("ExecutePlSqlAsync")] // WP-94
    public void Statements_past_the_guarded_reader_run_through_internal_methods_only(string name)
    {
        var methods = typeof(OracleSession).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name == name)
            .ToList();

        Assert.NotEmpty(methods);
        Assert.All(methods, m => Assert.True(m.IsAssembly, name));
    }

    /// <summary>R11 B1: the data editor's seam carries the write, schema and PL/SQL paths – as internal as the methods it calls.</summary>
    [Theory]
    [InlineData(typeof(IWriteSession))]
    [InlineData(typeof(OracleWriteSession))]
    public void The_session_seam_of_the_data_editor_stays_internal(Type type) => Assert.False(type.IsVisible, type.Name);

    /// <summary>
    /// Review 3.44.0, C3: the reads of an export (WP-54) – the streaming reader and the queries it runs while its cursor is
    /// open – check the statement themselves; only a test against a database covered the first, nothing the second.
    /// </summary>
    [Theory]
    [InlineData("DELETE FROM kunden")]
    [InlineData("SELECT * FROM kunden FOR UPDATE")]
    [InlineData("SELECT 1 FROM dual; DROP TABLE kunden")]
    public async Task The_nested_reads_of_an_export_refuse_anything_but_a_query(string sql)
    {
        Assert.Throws<InvalidOperationException>(() => OracleSession.GuardReadOnly(sql));
        var nested = new OracleSession.NestedReader(null!); // the guard comes before the session is touched
        await Assert.ThrowsAsync<InvalidOperationException>(() => nested.ReadAsync(sql, [], (_, _) => Task.FromResult(0), TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Review 3.54.0, C1: the statement checks of the write path for many rows (WP-42), the locking reader and the savepoint
    /// name had no test – they come before the session is touched (the transaction checks: SessionTransactionTests).
    /// </summary>
    [Fact]
    public async Task The_batch_write_the_lock_and_the_savepoint_refuse_what_is_not_theirs_before_the_session_is_touched()
    {
        var session = (OracleSession)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OracleSession));
        var ct = TestContext.Current.CancellationToken;
        BatchSpec Batch(string sql) => new(sql, [new BatchParameter("p0", [1m], OracleTypeHint.Number)], 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteNonQueryAsync(Batch("DROP TABLE t"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteNonQueryAsync(Batch("BEGIN DELETE FROM t; END;"), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteNonQueryAsync(Batch("INSERT INTO t VALUES (:p0); DROP TABLE t"), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => session.ExecuteNonQueryAsync(new BatchSpec("INSERT INTO t VALUES (:p0)", [], 1), ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecuteLockingReaderAsync("SELECT * FROM t", [], (_, _) => Task.FromResult(0), lobPrefetch: 0, ct));
        await Assert.ThrowsAsync<ArgumentException>(() => session.SavepointAsync("X; DROP TABLE t", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecutePlSqlAsync("BEGIN DELETE FROM t; COMMIT; END;", [], ct)); // WP-94
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExecutePlSqlAsync("DELETE FROM t", [], ct));
    }

    /// <summary>
    /// Review 3.44.0, C4: a read is repeated in a new snapshot only in a locked session, only for an unusable snapshot, a
    /// few times – and never after rows were handed on: the export would write them a second time.
    /// </summary>
    [Theory]
    [InlineData(true, false, 1, 1555, true)] // snapshot too old
    [InlineData(true, false, 1, 1466, true)] // definition changed
    [InlineData(true, false, 3, 1555, true)]
    [InlineData(true, false, 4, 1555, false)] // given up
    [InlineData(true, true, 1, 1555, false)] // rows already in the file
    [InlineData(false, false, 1, 1555, false)] // not locked: no snapshot of ours
    [InlineData(true, false, 1, 942, false)] // another error
    [InlineData(true, false, 1, null, false)]
    [InlineData(true, false, 1, 1555, false, true)] // a scan of minutes outlived its own snapshot (deep review 3.86.0 connection-sessions, A16)
    [InlineData(true, false, 1, 1466, true, true)]
    public void A_read_runs_again_in_a_new_snapshot_only_before_rows_were_handed_on(
        bool readOnlySnapshots, bool handedOn, int attempt, int? error, bool again, bool longScan = false) =>
        Assert.Equal(again, OracleSession.ShouldRetry(readOnlySnapshots, handedOn, attempt, error, longScan));

    [Fact]
    public void Session_runs_statements_only_through_the_guarded_reader()
    {
        var executing = typeof(OracleSession).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.StartsWith("Execute", StringComparison.Ordinal))
            .Select(m => m.Name);

        Assert.Equal(["ExecuteReaderAsync"], executing);
    }

    /// <summary>
    /// The name alone says nothing: without the guard inside every unit test stayed green, only one with a database failed (deep
    /// review 3.83.0 read path, C10). Every way of the session that opens a reader for a caller's text checks it first.
    /// </summary>
    [Fact]
    public void Every_reader_of_the_session_checks_its_text_first()
    {
        var folder = Path.Combine(FerretSharp.Testing.Repository.Root, "src", "FerretSharp.Core", "Oracle");
        var bodies = Directory.EnumerateFiles(folder, "OracleSession*.cs").SelectMany(f =>
                System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f).ReplaceLineEndings("\n"),
                    @"(?:Execute\w*Reader\w*)<T>\(\n(?<rest>.*?)\n    \}", System.Text.RegularExpressions.RegexOptions.Singleline))
            .Select(m => m.Groups["rest"].Value).Where(b => b.Contains("\n    {", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(bodies);
        Assert.All(bodies, b => Assert.Matches(@"\A(GuardReadOnly\(|if \(!IsLockStatement\(sql\)\))", b[(b.IndexOf("\n    {", StringComparison.Ordinal) + 6)..].TrimStart())); // the locking SELECT has a check of its own
    }

    /// <summary>
    /// Every query text of the Oracle layer and of the query builders (review 3.86.0, C10) – constants and static fields of any type there that start with SELECT or WITH
    /// (data dictionary, plans, V$ views, the schema snapshot) – must pass the guard. Not only fields named …Sql of one
    /// class: before R3b the plan statements and the snapshot's built statement were not checked.
    /// </summary>
    [Fact]
    public void Oracle_layer_query_texts_are_plain_queries()
    {
        var statements = typeof(OracleSession).Assembly.GetTypes()
            .Where(t => (t.Namespace == typeof(OracleSession).Namespace || t.Namespace == typeof(QueryBuilder).Namespace) && !t.ContainsGenericParameters)
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(string))
                .Select(f => (Name: $"{t.Name}.{f.Name}", Sql: (string?)f.GetValue(null))))
            .Where(s => s.Sql?.TrimStart() is { } sql
                        && (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Contains(statements, s => s.Name == "OraclePlans.ActualSteps");
        Assert.Contains(statements, s => s.Name == "OraclePlans.CursorFigures");
        Assert.Contains(statements, s => s.Name == "OracleSession.PlanTableSql");
        Assert.Contains(statements, s => s.Name == "OracleSchemaReader.SchemaColumnsSql");
        Assert.Contains(statements, s => s.Name == "QueryBuilder.SinceDdlSql");
        Assert.All(statements, s => Assert.True(OracleSession.IsReadOnlyStatement(s.Sql!), s.Name));
    }

    /// <summary>
    /// The light column list of the C# model comparison reads with the same mapping as the full one: built from it, so it
    /// keeps every position (before R3b it was a hand copy).
    /// </summary>
    [Fact]
    public void Schema_columns_statement_keeps_the_positions_of_the_column_list()
    {
        static string Field(string name) =>
            (string)typeof(OracleSchemaReader).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        // Up to the outer FROM: since WP-42 the identity's sub-select has a FROM of its own, and cutting there compared only the first nine fields (review 3.54.0, C7).
        static int Commas(string sql) => sql[..sql.IndexOf("FROM all_tab_cols c", StringComparison.Ordinal)].Count(c => c == ',');

        Assert.Equal(Commas(Field("ColumnsSelect")), Commas(Field("SchemaColumnsSql")));
        Assert.DoesNotContain("data_default", Field("SchemaColumnsSql"), StringComparison.Ordinal);
    }

    private static ColumnInfo Col(string name, string type) => new(name, type, 20, false, null, null, true, false, null, 0);

    private static readonly TableDetails[] Tables =
    [
        new(new TableSummary("APP", "T", TableKind.Table),
            [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2"), Col("D", "DATE"), Col("C", "CLOB"), Col("B", "BLOB"), Col("R", "RAW"), Col("X", "XMLTYPE")],
            ["ID"], [], false),
        new(new TableSummary("APP", "V", TableKind.View), [Col("NAME", "VARCHAR2"), Col("D", "DATE")], [], [], false),
    ];

    /// <summary>Every operator on every column kind, with values that look like SQL – they end up as binds only.</summary>
    [Fact]
    public void Query_builder_statements_are_plain_queries_whatever_the_filter()
    {
        var hostile = "x'; DELETE FROM t; --";
        foreach (var table in Tables)
        {
            foreach (var column in table.Columns)
            {
                foreach (var op in FilterRules.OperatorsFor(ColumnCategories.Of(column)))
                {
                    var value = ColumnCategories.Of(column) switch
                    {
                        ColumnCategory.Number => "1",
                        ColumnCategory.Date => "01.10.2026",
                        ColumnCategory.Raw => "CAFE",
                        _ => hostile,
                    };
                    var values = FilterRules.ValueCount(op) switch { 0 => Array.Empty<string>(), 2 => [value, value], _ => [value] };
                    var row = new FilterCondition(column.Name, op, values);
                    var other = FilterCondition.Of(table.Columns[0].Name, FilterOperator.IsNotNull);

                    // Alone, in an OR group and in a NOT group (WP-50, review 3.40.0 C5).
                    foreach (var filters in new[]
                    {
                        new[] { row },
                        [row with { Group = new FilterGroup(1, FilterGroupKind.Any) }, other with { Group = new FilterGroup(1, FilterGroupKind.Any) }],
                        [row with { Group = new FilterGroup(1, FilterGroupKind.None) }, other with { Group = new FilterGroup(1, FilterGroupKind.None) }, other],
                    })
                    {
                        var select = QueryBuilder.BuildSelect(table, filters, [new SortSpec(table.Columns[0].Name, true)], new PageSpec(0, 500));
                        var count = QueryBuilder.BuildCount(table, filters);
                        var star = QueryBuilder.BuildSelectStar(table, filters, [new SortSpec(table.Columns[0].Name, true)]);

                        Assert.True(OracleSession.IsReadOnlyStatement(select.Sql), select.Sql);
                        Assert.True(OracleSession.IsReadOnlyStatement(count.Sql), count.Sql);
                        Assert.True(OracleSession.IsReadOnlyStatement(star.Sql), star.Sql);
                        Assert.DoesNotContain("DELETE", select.Sql, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
        }
    }

    /// <summary>Review 3.40.0, C5: reading back a new row by its ROWID and reading a whole LOB are plain queries too.</summary>
    [Fact]
    public void The_statements_by_rowid_and_for_a_lob_are_plain_queries()
    {
        var table = Tables[0];
        var byRowId = QueryBuilder.BuildSelectByRowId(table, "AAAR3sAAEAAAACXAAA");
        Assert.True(OracleSession.IsReadOnlyStatement(byRowId.Sql), byRowId.Sql);

        foreach (var key in new RowKey[] { new RowKey.PrimaryKey([1m]), new RowKey.RowId("AAAR3sAAEAAAACXAAA") })
        {
            foreach (var lob in new[] { 3, 4 }) // CLOB, BLOB
            {
                var read = QueryBuilder.BuildSelectLob(table, key, lob);
                Assert.True(OracleSession.IsReadOnlyStatement(read.Sql), read.Sql);
            }
        }
    }

    /// <summary>
    /// WP-99 (ADR 0058): the agent tools reach no row and no write – Core grants the MCP server no internals, and nothing in it or
    /// in <c>Core.Agent</c> holds, takes or returns a type that reads rows, writes or runs statements. The schema reader they use
    /// reads the data dictionary only.
    /// </summary>
    [Fact]
    public void The_agent_tools_hold_nothing_that_reads_rows_or_writes()
    {
        Type[] forbidden =
        [
            typeof(OracleSession), typeof(IDataAccess), typeof(IRowLookup), typeof(IDataEditor), typeof(ReadSession),
            typeof(IDatabaseConnection), typeof(IDatabaseConnector), typeof(IServerLoadReader),
        ];
        var mcp = typeof(FerretSharp.Mcp.FerretMcpServer).Assembly;
        var types = mcp.GetTypes().Concat(typeof(OracleSession).Assembly.GetTypes().Where(t => t.Namespace == "FerretSharp.Core.Agent")).ToList();
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        IEnumerable<Type> Used(Type type) =>
            type.GetFields(All).Select(f => f.FieldType)
                .Concat(type.GetProperties(All).Select(p => p.PropertyType))
                .Concat(type.GetMethods(All).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)))
                .Concat(type.GetConstructors(All).SelectMany(c => c.GetParameters().Select(p => p.ParameterType)))
                .SelectMany(Unwrapped);
        static IEnumerable<Type> Unwrapped(Type type) =>
            type.IsGenericType ? type.GetGenericArguments().SelectMany(Unwrapped).Prepend(type)
            : type.HasElementType ? Unwrapped(type.GetElementType()!)
            : [type];

        Assert.NotEmpty(types);
        Assert.Empty(types.SelectMany(t => Used(t).Where(forbidden.Contains).Select(f => $"{t.Name}: {f.Name}")).Distinct());
        Assert.DoesNotContain(typeof(OracleSession).Assembly.GetCustomAttributes<System.Runtime.CompilerServices.InternalsVisibleToAttribute>(),
            a => a.AssemblyName.StartsWith(mcp.GetName().Name!, StringComparison.Ordinal));
    }

    /// <summary>
    /// WP-99 M2 (ADR 0058): the one way the agent tools read rows is <see cref="FerretSharp.Core.Agent.IAgentRows"/> – a page, a
    /// count, a plain query – on the agents' own session, always in read-only snapshots. A further method there is a new way to
    /// the database and needs a decision of its own.
    /// </summary>
    [Fact]
    public void The_agent_tools_read_rows_only_through_three_reads_on_a_read_only_session_of_their_own()
    {
        var methods = typeof(FerretSharp.Core.Agent.IAgentRows).GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal);
        var implementations = typeof(OracleSession).Assembly.GetTypes()
            .Where(t => t.IsClass && typeof(FerretSharp.Core.Agent.IAgentRows).IsAssignableFrom(t))
            .ToList();

        Assert.Equal(["CountAsync", "ReadPageAsync", "ReadSqlAsync"], methods);
        var implementation = Assert.Single(implementations);
        Assert.False(implementation.IsPublic);
        Assert.Equal([typeof(ReadSession)], implementation.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single().GetParameters().Select(p => p.ParameterType));
        var active = typeof(ActiveConnection).GetProperty(nameof(ActiveConnection.AgentReads))!;
        Assert.Equal(typeof(ReadSession), active.PropertyType);
    }

    /// <summary>
    /// WP-99 M4 (ADR 0058): the one way the agent tools read the server's load is <see cref="FerretSharp.Core.Agent.IAgentDiagnostics"/>
    /// – the top statements and the sessions in a call or holding up others – on the agents' own session. Sessions reach the tools
    /// without OS user, machine and client info (decision of the user 2026-12-04). A further method is a new way to the database.
    /// </summary>
    [Fact]
    public void The_agent_tools_read_the_server_load_only_through_three_reads_without_machine_or_os_user()
    {
        var methods = typeof(FerretSharp.Core.Agent.IAgentDiagnostics).GetMethods();
        var implementation = Assert.Single(typeof(OracleSession).Assembly.GetTypes(),
            t => t.IsClass && typeof(FerretSharp.Core.Agent.IAgentDiagnostics).IsAssignableFrom(t));

        Assert.Equal(["ReadActiveSessionsAsync", "ReadBlockingSessionsAsync", "ReadTopStatementsAsync"], methods.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.False(implementation.IsPublic);
        Assert.Equal([typeof(ReadSession)], implementation.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single().GetParameters().Select(p => p.ParameterType));
        Assert.Empty(typeof(FerretSharp.Core.Agent.AgentSession).GetProperties().Select(p => p.Name)
            .Intersect([nameof(ActiveSession.OsUser), nameof(ActiveSession.Machine), nameof(ActiveSession.ClientInfo), nameof(ActiveSession.Serial)]));
        Assert.All(methods.Where(m => m.Name != "ReadTopStatementsAsync"),
            m => Assert.Equal(typeof(Task<IReadOnlyList<FerretSharp.Core.Agent.AgentSession>>), m.ReturnType));
        Assert.True(OracleSession.IsReadOnlyStatement(OracleServerLoadReader.TopSinceLoadSql(TopStatementSort.Cpu, filtered: true, asAgentsSee: true)));
    }

    /// <summary>
    /// WP-99 M3 (ADR 0058): what agents may do in the window is <see cref="FerretSharp.Core.Agent.IAgentUi"/> – a tab, SQL in a
    /// new editor tab, a proposal the user accepts or not – and its requests carry records only: no session, no delegate,
    /// nothing that could write past the user. A further method is a new way into the window and needs a decision of its own.
    /// </summary>
    [Fact]
    public void The_agent_tools_act_in_the_window_only_through_three_requests_of_records()
    {
        var methods = typeof(FerretSharp.Core.Agent.IAgentUi).GetMethods();
        var carried = methods.SelectMany(m => m.GetParameters()).Select(p => p.ParameterType).Where(t => t != typeof(CancellationToken)).ToList();

        Assert.Equal(["OpenSqlAsync", "OpenTableAsync", "ProposeChangesAsync"], methods.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.All(methods, m => Assert.Equal(typeof(Task<string>), m.ReturnType));
        Assert.All(carried, t => Assert.True(t.IsSealed && t.GetMethod("<Clone>$") is not null, $"{t.Name} is not a sealed record"));
        Assert.All(carried.SelectMany(t => t.GetProperties()), p => Assert.False(
            typeof(Delegate).IsAssignableFrom(p.PropertyType) || p.PropertyType.Namespace?.StartsWith("Oracle", StringComparison.Ordinal) == true,
            $"{p.DeclaringType!.Name}.{p.Name}"));
    }

    [Fact]
    public void Display_lookups_are_plain_queries()
    {
        foreach (var table in Tables)
        {
            foreach (var size in QueryBuilder.LookupSizes)
            {
                var keys = Enumerable.Range(0, size).Select(_ => (object)"x'; DELETE FROM t; --").ToList();
                var lookup = QueryBuilder.BuildLookup(table, 0, [table.Columns.Count - 1], keys);

                Assert.True(OracleSession.IsReadOnlyStatement(lookup.Sql), lookup.Sql);
            }
        }
    }
}
