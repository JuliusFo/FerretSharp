using FerretSharp.Core.Query;

namespace FerretSharp.Core.Tests.Query;

/// <summary>Review 3.31.0, A10: passwords in a statement's text went into the log and the SQL history, also on Prod.</summary>
public class SqlRedactionTests
{
    /// <summary>R15 review: every comment more doubled the time (24 took 1.2 s, 40 hours), with the UI thread waiting.</summary>
    [Fact]
    public void Many_comments_after_identified_are_read_once()
    {
        var sql = "BEGIN x := 'IDENTIFIED" + string.Concat(Enumerable.Repeat("/**/", 40)) + "X'; END;";

        Assert.Equal(sql, SqlRedaction.Redact(sql));
    }

    /// <summary>Review 3.83.0 SQL run, A19: 40,000 literals of a failed block took 21 s on the UI thread – each one moved the rest of the text.</summary>
    [Fact]
    public void Many_literals_are_masked_in_one_pass()
    {
        static string Block(int literals) => "BEGIN\n" + string.Concat(Enumerable.Repeat("INSERT INTO t VALUES ('a');\n", literals)) + "END;";

        Growth.AssertLinear(5_000, Block, sql => Assert.DoesNotContain("'a'", SqlRedaction.WithoutLiterals(sql), StringComparison.Ordinal));
        Growth.AssertLinear(5_000, Block, sql => Assert.DoesNotContain("'a'", SqlRedaction.WithoutValues(sql, numbers: false), StringComparison.Ordinal));
    }

    [Theory]
    // Review 3.83.0 SQL run, A16: typed without the quotes it needs, only its first part was masked – and just that fails and is logged.
    [InlineData("ALTER USER app IDENTIFIED BY 2024Winter", "ALTER USER app IDENTIFIED BY ***")]
    [InlineData("ALTER USER app IDENTIFIED BY Geheim!2024;", "ALTER USER app IDENTIFIED BY ***;")]
    [InlineData("ALTER USER app IDENTIFIED BY neu-1 REPLACE alt-99 ACCOUNT UNLOCK", "ALTER USER app IDENTIFIED BY *** REPLACE *** ACCOUNT UNLOCK")]
    [InlineData("GRANT CONNECT TO a, b IDENTIFIED BY x!1, y$-2", "GRANT CONNECT TO a, b IDENTIFIED BY ***, ***")]
    // A17 (decision of the user): what hands over credentials loses every literal, the one with IDENTIFIED BY from there on.
    [InlineData("BEGIN DBMS_CREDENTIAL.CREATE_CREDENTIAL('C1', 'app', 'geheim'); END;", "BEGIN DBMS_CREDENTIAL.CREATE_CREDENTIAL(***, ***, ***); END;")]
    [InlineData("CALL utl_http.set_authentication(:r, 'app', 'geheim')", "CALL utl_http.set_authentication(:r, ***, ***)")]
    [InlineData("DECLARE pw VARCHAR2(30) := 'geheim'; BEGIN EXECUTE IMMEDIATE 'ALTER USER a IDENTIFIED BY ' || pw; END;",
        "DECLARE pw VARCHAR2(30) := ***; BEGIN EXECUTE IMMEDIATE 'ALTER USER a IDENTIFIED BY ***' || pw; END;")]
    [InlineData("BEGIN v_password := 'geheim'; END;", "BEGIN v_password := ***; END;")]
    // Review 3.86.0, A2: names the list did not have, and AUTH only of UTL_SMTP.
    [InlineData("BEGIN utl_http.set_wallet('file:/w', 'geheim'); END;", "BEGIN utl_http.set_wallet(***, ***); END;")]
    [InlineData("BEGIN r := dbms_ldap.simple_bind_s(s, 'cn=app', 'geheim'); END;", "BEGIN r := dbms_ldap.simple_bind_s(s, ***, ***); END;")]
    [InlineData("BEGIN utl_smtp.auth(c, 'app', 'geheim'); END;", "BEGIN utl_smtp.auth(c, ***, ***); END;")]
    [InlineData("BEGIN v_passwort := 'geheim'; END;", "BEGIN v_passwort := ***; END;")]
    [InlineData("BEGIN v_kennwort := 'geheim'; END;", "BEGIN v_kennwort := ***; END;")]
    [InlineData("BEGIN anmelden(p_pwd => 'geheim'); END;", "BEGIN anmelden(p_pwd => ***); END;")]
    // A query and DML lose only what they hand over.
    [InlineData("SELECT f(p_password => 'geheim', p_user => 'app') FROM dual WHERE x = 'a'", "SELECT f(p_password => ***, p_user => ***) FROM dual WHERE x = 'a'")]
    [InlineData("WITH q AS (SELECT pkg.check_pwd('geheim') r FROM dual) SELECT * FROM q WHERE r = 'J'", "WITH q AS (SELECT pkg.check_pwd(***) r FROM dual) SELECT * FROM q WHERE r = 'J'")]
    [InlineData("INSERT INTO t (a, b) VALUES (hash_password('geheim'), 'x')", "INSERT INTO t (a, b) VALUES (hash_password(***), 'x')")]
    [InlineData("UPDATE t SET h = hash_password('geheim') WHERE n = 'x'", "UPDATE t SET h = hash_password(***) WHERE n = 'x'")]
    // Code review R36, 1: the explain plan of a query, a query in parentheses, a function behind a database link.
    [InlineData("EXPLAIN PLAN SET STATEMENT_ID = 'FS1' INTO SYS.PLAN_TABLE$ FOR SELECT f(p_password => 'geheim') FROM dual WHERE x = 'a'",
        "EXPLAIN PLAN SET STATEMENT_ID = 'FS1' INTO SYS.PLAN_TABLE$ FOR SELECT f(p_password => ***) FROM dual WHERE x = 'a'")]
    [InlineData("(SELECT f(p_pwd => 'geheim') FROM dual)", "(SELECT f(p_pwd => ***) FROM dual)")]
    [InlineData("SELECT pkg.check_password@erp.world('geheim') FROM dual WHERE x = 'a'", "SELECT pkg.check_password@erp.world(***) FROM dual WHERE x = 'a'")]
    // A trigger loses only what it hands over: it is DDL the history has to keep, and an audit trigger may name a column PASSWORD.
    [InlineData("CREATE TRIGGER t AFTER INSERT ON k BEGIN utl_http.set_authentication(r, 'app', NVL('geheim', x)); INSERT INTO log VALUES ('I'); END;",
        "CREATE TRIGGER t AFTER INSERT ON k BEGIN utl_http.set_authentication(r, ***, NVL(***, x)); INSERT INTO log VALUES ('I'); END;")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON k BEGIN DBMS_CREDENTIAL.UPDATE_ATTRIBUTE('C1', 'password', 'geheim'); ruf('x', p_password => 'geheim'); ruf('x'); END;",
        "CREATE TRIGGER t AFTER INSERT ON k BEGIN DBMS_CREDENTIAL.UPDATE_ATTRIBUTE(***, ***, ***); ruf(***, p_password => ***); ruf('x'); END;")]
    [InlineData("ALTER USER app IDENTIFIED BY \"Neu#2026\"", "ALTER USER app IDENTIFIED BY ***")]
    [InlineData("create user x identified by geheim default tablespace users", "create user x identified by *** default tablespace users")]
    [InlineData("ALTER USER app IDENTIFIED BY \"neu\"REPLACE \"alt\" ACCOUNT UNLOCK", "ALTER USER app IDENTIFIED BY ***REPLACE *** ACCOUNT UNLOCK")] // code review R17, 3
    [InlineData("ALTER USER app IDENTIFIED BY neu/**/REPLACE alt ACCOUNT UNLOCK", "ALTER USER app IDENTIFIED BY ***REPLACE *** ACCOUNT UNLOCK")]
    [InlineData("ALTER USER app IDENTIFIED BY \"neu\"REPLACE\"alt\" ACCOUNT UNLOCK", "ALTER USER app IDENTIFIED BY ***REPLACE*** ACCOUNT UNLOCK")]
    [InlineData("ALTER USER app IDENTIFIED BY neu REPLACE alt", "ALTER USER app IDENTIFIED BY *** REPLACE ***")]
    [InlineData("ALTER USER app IDENTIFIED BY VALUES 'S:ABCDEF'", "ALTER USER app IDENTIFIED BY VALUES ***")]
    [InlineData("CREATE DATABASE LINK l CONNECT TO u IDENTIFIED BY pw USING 'PROD'", "CREATE DATABASE LINK l CONNECT TO u IDENTIFIED BY *** USING 'PROD'")]
    [InlineData("CREATE USER x IDENTIFIED /* hm */ BY\n  pw", "CREATE USER x IDENTIFIED /* hm */ BY\n  ***")]
    // Review 3.83.0, A2: the second password of a GRANT, dynamic SQL in a block and a commented-out line stayed, also in the history of Prod.
    // R15 review: a forgotten quote – the literal after IDENTIFIED BY holds the next one – threw in the middle of the log and the error dialog.
    [InlineData("ALTER USER a IDENTIFIED BY 'abc;\nALTER USER b IDENTIFIED BY geheim12345;", "ALTER USER a IDENTIFIED BY ***")]
    [InlineData("ALTER USER a IDENTIFIED BY 'abc;\nALTER USER b IDENTIFIED BY geheim'; SELECT 1 FROM dual", "ALTER USER a IDENTIFIED BY ***; SELECT 1 FROM dual")]
    [InlineData("ALTER USER a IDENTIFIED BY 'abc;\nALTER USER b IDENTIFIED BY 'geheim2';", "ALTER USER a IDENTIFIED BY ***")]
    [InlineData("BEGIN EXECUTE IMMEDIATE 'ALTER USER a IDENTIFIED BY '||pw; END;", "BEGIN EXECUTE IMMEDIATE 'ALTER USER a IDENTIFIED BY ***'||pw; END;")]
    [InlineData("GRANT CREATE SESSION TO a, b, c IDENTIFIED BY geheim1, \"Geheim#2\", geheim3", "GRANT CREATE SESSION TO a, b, c IDENTIFIED BY ***, ***, ***")]
    [InlineData("BEGIN EXECUTE IMMEDIATE 'ALTER USER app IDENTIFIED BY geheim'; END;", "BEGIN EXECUTE IMMEDIATE 'ALTER USER app IDENTIFIED BY ***'; END;")]
    [InlineData("BEGIN x := q'[alter user a identified  by \"it's\" account unlock]'; y := 'a'; END;", "BEGIN x := q'[alter user a identified  by ***]'; y := ***; END;")]
    [InlineData("BEGIN EXECUTE IMMEDIATE 'ALTER USER ' || u || ' IDENTIFIED BY \"' || 'geheim' || '\"'; y := 'a'; END;",
        "BEGIN EXECUTE IMMEDIATE *** || u || ' IDENTIFIED BY ***' || *** || ***; y := ***; END;")]
    [InlineData("-- ALTER USER app IDENTIFIED BY geheim\nSELECT 1 FROM dual", "-- ALTER USER app IDENTIFIED BY ***\nSELECT 1 FROM dual")]
    [InlineData("/* ALTER USER app IDENTIFIED BY geheim */ SELECT 1 FROM dual", "/* ALTER USER app IDENTIFIED BY ****/ SELECT 1 FROM dual")]
    public void The_password_after_identified_by_is_masked(string sql, string expected) =>
        Assert.Equal(expected, SqlRedaction.Redact(sql));

    [Theory]
    [InlineData("CREATE USER x IDENTIFIED EXTERNALLY")]
    [InlineData("SELECT 'IDENTIFIED BY x' FROM dual")]
    [InlineData("UPDATE t SET c = :p0 WHERE id = 1")]
    [InlineData("ALTER USER app IDENTIFIED BY")]
    [InlineData("SELECT password FROM users WHERE name = 'a'")] // a query is found and run again from the history
    [InlineData("SELECT * FROM t WHERE name LIKE '%PASSWORD%' OR pwd IN ('a', 'b')")]
    [InlineData("INSERT INTO passwords (name) VALUES ('a')")]
    [InlineData("CREATE TABLE app_passwords (art VARCHAR2(1) DEFAULT 'a')")]
    [InlineData("BEGIN auth.check_user('app'); mail.auth('x'); utl_smtp.helo(c, 'host'); END;")]
    [InlineData("BEGIN x := 'a'; END;")]
    [InlineData("CREATE TRIGGER t_password AFTER UPDATE OF password ON k FOR EACH ROW BEGIN IF UPDATING('PASSWORD') AND :new.password >= 'a' THEN "
        + "INSERT INTO password_log (password, art) VALUES (:old.password, 'U'); END IF; END;")]
    public void Text_without_a_password_stays_as_it_is(string sql) =>
        Assert.Equal(sql, SqlRedaction.Redact(sql));

    /// <summary>Review 3.40.0, SE-6: on Prod the log keeps no values written into the text – literals of every kind.</summary>
    [Theory]
    [InlineData("SELECT * FROM kunden WHERE name = 'Müller' AND ort = N'Łódź'", "SELECT * FROM kunden WHERE name = '***' AND ort = '***'")]
    [InlineData("UPDATE t SET c = q'[it's]' WHERE \"Id\" = :id -- 'kommentar'", "UPDATE t SET c = '***' WHERE \"Id\" = :id /* *** */")]
    [InlineData("SELECT 'a''b' FROM dual", "SELECT '***' FROM dual")]
    [InlineData("SELECT id FROM t WHERE x = 42", "SELECT id FROM t WHERE x = 42")]
    // Review 3.44.0, C10: a typo like this (ORA-01756) is just what lands in the log on Prod – the rest is the literal.
    [InlineData("SELECT * FROM kunden WHERE name = 'Müller AND id = 4711", "SELECT * FROM kunden WHERE name = '***'")]
    // Decision of the user (deep review 3.83.0 read path, A27): the wrong quotes are just what fails, and is logged.
    [InlineData("SELECT t.\"NAME\" FROM \"KUNDEN\" t WHERE (\nNAME = \"Muster\" -- Ticket Muster\n)", "SELECT t.\"NAME\" FROM \"KUNDEN\" t WHERE (\nNAME = \"***\" /* *** */\n)")]
    [InlineData("SELECT * FROM t WHERE (\"Name\" IN (\"a\", \"b\") OR x BETWEEN \"a\" AND \"b\")", "SELECT * FROM t WHERE (\"Name\" IN (\"***\", \"***\") OR x BETWEEN \"***\" AND \"***\")")]
    [InlineData("SELECT * FROM t WHERE x = \"Name\" AND t.\"Name\" > 1", "SELECT * FROM t WHERE x = \"Name\" AND t.\"Name\" > 1")]
    // Review R16: in parentheses it was taken for a name.
    [InlineData("SELECT * FROM t WHERE UPPER(NAME) = UPPER(\"Muster\") OR NAME = (\"Muster\") OR NAME LIKE LOWER(\"Mu%\")",
        "SELECT * FROM t WHERE UPPER(NAME) = UPPER(\"***\") OR NAME = (\"***\") OR NAME LIKE LOWER(\"***\")")]
    [InlineData("SELECT * FROM t WHERE x BETWEEN UPPER(\"a\") AND \"b\" AND ((\"Name\" = 1))", "SELECT * FROM t WHERE x BETWEEN UPPER(\"***\") AND \"***\" AND ((\"Name\" = 1))")]
    [InlineData("SELECT t.\"Name\" FROM t WHERE UPPER(\"Name\") = 1", "SELECT t.\"Name\" FROM t WHERE UPPER(\"Name\") = 1")]
    // Which columns a refused write had is what the log is read for (review R16, N1); the statements of DmlBuilder.
    [InlineData("INSERT INTO \"SHOP\".\"KUNDEN\" (\"ID\", \"NAME\")\nVALUES (:p0, \"Muster\")\nRETURNING ROWID INTO :rid",
        "INSERT INTO \"SHOP\".\"KUNDEN\" (\"ID\", \"NAME\")\nVALUES (:p0, \"***\")\nRETURNING ROWID INTO :rid")]
    [InlineData("INSERT INTO t (\"A\", UPPER(\"Muster\")) VALUES (1)", "INSERT INTO t (\"***\", UPPER(\"***\")) VALUES (1)")] // no list of columns
    [InlineData("UPDATE \"S\".\"T\" SET \"A\" = \"Muster\", \"B\" = NVL(:p1, 'x'), \"C\" = 1 WHERE \"ID\" = :k0",
        "UPDATE \"S\".\"T\" SET \"A\" = \"***\", \"B\" = NVL(:p1, '***'), \"C\" = 1 WHERE \"ID\" = :k0")]
    [InlineData("SELECT * FROM t WHERE x IN (\"a\", \"b\" = 1)", "SELECT * FROM t WHERE x IN (\"***\", \"***\" = 1)")]
    // R26: pasted from a document – no plain quote at all, and still a literal for Oracle and the tokenizer.
    [InlineData("SELECT * FROM KUNDE WHERE NAME = \u2019Muster\u2019", "SELECT * FROM KUNDE WHERE NAME = '***'")]
    [InlineData("SELECT * FROM KUNDE WHERE NAME = \u201DMuster\u201D", "SELECT * FROM KUNDE WHERE NAME = \"***\"")]
    public void Without_literals_masks_every_string_literal_and_keeps_the_rest(string sql, string expected) =>
        Assert.Equal(expected, SqlRedaction.WithoutLiterals(sql));

    /// <summary>
    /// Review of WP-99 M4: for agents a comment is a value as much as a literal (EF Core's TagWith, TagWithCallSite with a path
    /// under the user's profile); numbers too where the connection hides columns. A comment to the end masks the end.
    /// </summary>
    [Theory]
    [InlineData("-- file: C:\\Users\\jdoe\\Shop\\Orders.cs:42\nSELECT 1 FROM dual", false, "/* *** */\nSELECT 1 FROM dual")]
    [InlineData("SELECT /* Order for max@firma.de */ id FROM t WHERE x = 'a' AND y = 42", false, "SELECT /* *** */ id FROM t WHERE x = '***' AND y = 42")]
    [InlineData("SELECT id FROM t WHERE salary = 5400 AND id = :id -- name = 'x'", true, "SELECT id FROM t WHERE salary = *** AND id = :id /* *** */")]
    [InlineData("SELECT /*+ rule */ t1.id FROM t1", false, "SELECT /* *** */ t1.id FROM t1")]
    [InlineData("SELECT id FROM t1 WHERE x = 1", false, "SELECT id FROM t1 WHERE x = 1")]
    public void Without_values_masks_literals_comments_and_on_request_numbers(string sql, bool numbers, string expected) =>
        Assert.Equal(expected, SqlRedaction.WithoutValues(sql, numbers));
}
