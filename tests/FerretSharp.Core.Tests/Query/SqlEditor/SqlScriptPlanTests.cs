using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Query;

/// <summary>What the SQL editor checks before it runs anything (R2: out of the view into the core).</summary>
public sealed class SqlScriptPlanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<SqlStatement> Script(string text) => SqlScript.Split(text);

    [Fact]
    public void A_script_is_numbered_and_bound()
    {
        var plan = SqlScriptPlan.Prepare(Script("SELECT * FROM t WHERE id = :id;\nUPDATE t SET a = 1 WHERE id = :id"),
            [new SqlVariable("id", SqlVariableType.Number, "4711")], writable: true, single: false);

        Assert.Null(plan.Problem);
        Assert.Equal([1, 2], plan.Statements.Select(s => s.Number));
        Assert.All(plan.Statements, s => Assert.Equal(4711m, Assert.Single(s.Query.Parameters).Value));
    }

    [Fact]
    public void A_single_statement_has_number_0_and_its_problem_without_prefix()
    {
        var single = SqlScriptPlan.Prepare(Script("TRUNCATE TABLE t"), [], writable: true, single: true);
        var script = SqlScriptPlan.Prepare(Script("SELECT 1 FROM dual;\nTRUNCATE TABLE t"), [], writable: true, single: false);

        Assert.StartsWith("TRUNCATE führt der SQL-Editor nicht aus", single.Problem!.Message);
        Assert.StartsWith("Statement 2 – nichts ausgeführt: TRUNCATE", script.Problem!.Message);
        Assert.Equal("TRUNCATE TABLE t", script.Problem.Statement.Text);
        Assert.Empty(script.Statements); // nothing runs, also not the SELECT before
    }

    [Fact]
    public void Dml_on_a_read_only_workspace_asks_for_unlocking()
    {
        var plan = SqlScriptPlan.Prepare(Script("SELECT 1 FROM dual;\nDELETE FROM t WHERE id = 1"), [], writable: false, single: false);

        Assert.True(plan.Problem!.NeedsUnlock);
        Assert.Contains("DELETE ändert Daten – der Workspace ist schreibgeschützt.", plan.Problem.Message);
    }

    [Fact]
    public void Ddl_on_a_read_only_workspace_asks_for_unlocking()
    {
        var plan = SqlScriptPlan.Prepare(Script("CREATE TABLE t (x NUMBER)"), [], writable: false, single: true);

        Assert.True(plan.Problem!.NeedsUnlock);
        Assert.Equal("CREATE ändert das Schema – der Workspace ist schreibgeschützt.", plan.Problem.Message);
    }

    [Fact]
    public void Ddl_runs_before_dml_but_not_after_it()
    {
        // DB-first: create the table, then fill it – the INSERT stays in the transaction for the user's commit.
        var seed = SqlScriptPlan.Prepare(Script("CREATE TABLE t (x NUMBER);\nCOMMENT ON TABLE t IS 'x';\nINSERT INTO t VALUES (1);\nSELECT * FROM t"),
            [], writable: true, single: false);
        Assert.Null(seed.Problem);
        Assert.True(seed.HasDdl);
        Assert.Equal(4, seed.Statements.Count);

        // The second CREATE would commit the INSERT before it.
        var mixed = SqlScriptPlan.Prepare(Script("CREATE TABLE t (x NUMBER);\nSELECT 1 FROM dual;\nINSERT INTO t VALUES (1);\nCREATE INDEX t_x ON t (x)"),
            [], writable: true, single: false);
        Assert.Equal("Statement 4 – nichts ausgeführt: CREATE (DDL) würde die Änderungen von Statement 3 implizit committen. DDL vor die DML stellen oder getrennt ausführen.",
            mixed.Problem!.Message);
        Assert.Equal("CREATE INDEX t_x ON t (x)", mixed.Problem.Statement.Text);
        Assert.False(mixed.Problem.NeedsUnlock);
        Assert.Empty(mixed.Statements);
    }

    [Fact]
    public void A_missing_value_stops_the_script()
    {
        var plan = SqlScriptPlan.Prepare(Script("SELECT * FROM t WHERE id = :id"), [new SqlVariable("id", SqlVariableType.Number, "")], writable: true, single: true);

        Assert.Equal(":id: Zahl fehlt (für NULL den Typ NULL wählen).", plan.Problem!.Message);
        Assert.False(plan.Problem.NeedsUnlock);
    }

    [Theory]
    [InlineData("SELECT * FROM t", false, false)]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2", false, false)]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2", true, true)] // DML on Prod: always
    [InlineData("DELETE FROM t", false, true)] // without WHERE: everywhere
    [InlineData("SELECT * FROM t", true, false)]
    [InlineData("CREATE TABLE t (x NUMBER)", false, true)] // DDL: always (WP-22)
    [InlineData("SELECT * FROM t;\nDROP TABLE t", false, true)]
    public void Confirmation(string sql, bool prod, bool expected) =>
        Assert.Equal(expected, SqlScriptPlan.Prepare(Script(sql), [], writable: true, single: true).NeedsConfirmation(prod));

    [Theory]
    [InlineData("SELECT * FROM gibt_es_nicht", "ORA-00942", "Tabelle oder View \"FERRET\".\"GIBT_ES_NICHT\" ist nicht vorhanden", 14, 13)]
    [InlineData("SELECT k.nam FROM kunden k", "ORA-00904", "\"K\".\"NAM\": ungültiger Bezeichner", 9, 3)]
    [InlineData("SELECT * FROM kunden", "ORA-00001", "\"X\"", null, null)] // other errors: nothing to mark
    [InlineData("SELECT * FROM kunden", "ORA-00942", "\"ANDERS\"", null, null)] // name not in the statement
    public void Error_location(string statement, string code, string message, int? start, int? length) =>
        Assert.Equal(start is null ? null : (start.Value, length!.Value), SqlScriptPlan.LocateError(statement, code, message));

    private static readonly TableSummary Kunden = new("APP", "KUNDEN", TableKind.Table);

    private static async Task<(SchemaCache Schema, ISchemaReader Reader)> KundenAsync()
    {
        var kunden = Kunden;
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync("APP", Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[kunden]);
        reader.GetSynonymTargetsAsync("APP", Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Is<IReadOnlyList<string>>(o => o.Contains("APP")), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetDetailsAsync(kunden, Arg.Any<CancellationToken>()).Returns(new TableDetails(kunden,
            [
                new ColumnInfo("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
                new ColumnInfo("ERSTELLT_AM", "DATE", null, false, null, null, false, false, null, 2),
                new ColumnInfo("KUERZEL", "CHAR", 3, false, null, null, true, false, null, 3),
                new ColumnInfo("ORT", "NVARCHAR2", 50, true, null, null, true, false, null, 4),
                new ColumnInfo("LAND", "NCHAR", 2, true, null, null, true, false, null, 5),
            ], ["KUNDE_ID"], [], false));
        var schema = new SchemaCache(reader, "APP");
        await schema.LoadAsync(Ct);
        return (schema, reader);
    }

    [Fact]
    public async Task Bind_type_comes_from_the_column_it_is_compared_with()
    {
        var (schema, reader) = await KundenAsync();
        var kunden = Kunden;
        var info = SqlScript.Analyze("SELECT * FROM kunden k WHERE k.kunde_id = :id AND erstellt_am > :von AND kuerzel = :k AND ort = :ort AND land = :land AND 1 = :x");

        Assert.Equal(new SqlVariable("id", SqlVariableType.Number, ""), await SqlBinds.SuggestAsync(info, "id", schema, Ct));
        Assert.Equal(new SqlVariable("von", SqlVariableType.Date, ""), await SqlBinds.SuggestAsync(info, "von", schema, Ct));
        Assert.Equal(new SqlVariable("k", SqlVariableType.Char, ""), await SqlBinds.SuggestAsync(info, "k", schema, Ct));
        Assert.Equal(new SqlVariable("ort", SqlVariableType.Text, ""), await SqlBinds.SuggestAsync(info, "ort", schema, Ct));
        Assert.Equal(new SqlVariable("land", SqlVariableType.Char, ""), await SqlBinds.SuggestAsync(info, "land", schema, Ct));
        Assert.Null(await SqlBinds.SuggestAsync(info, "x", schema, Ct)); // not compared with a column

        reader.GetDetailsAsync(kunden, Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("weg"));
        var other = new SchemaCache(reader, "APP");
        await other.LoadAsync(Ct);
        Assert.Null(await SqlBinds.SuggestAsync(info, "id", other, Ct)); // only a suggestion: no error
    }

    /// <summary>
    /// Review 3.76.0 structure, A3 (B3): a text bind compared with an NVARCHAR2 or NCHAR column binds nationally – also inside
    /// UPPER as the filter writes it ("Open in SQL editor"), whatever the variable says; one compared with no known column
    /// or with a VARCHAR2 stays as typed. A plan with a problem is not looked at.
    /// </summary>
    [Fact]
    public async Task Text_binds_follow_the_national_column_they_are_compared_with()
    {
        var (schema, _) = await KundenAsync();
        IReadOnlyList<SqlVariable> variables =
        [
            new("ort", SqlVariableType.Text, "Łódź"), new("land", SqlVariableType.Char, "ŁD"), new("muster", SqlVariableType.Text, "%Ł%"),
            new("k", SqlVariableType.Char, "AB"), new("id", SqlVariableType.Number, "1"), new("frei", SqlVariableType.Text, "Ł"),
            new("leer", SqlVariableType.Null, ""),
        ];
        var sql = "SELECT * FROM kunden k WHERE k.ort = :ort AND land = :land AND UPPER(k.ort) LIKE UPPER(:muster) AND kuerzel = :k"
                  + " AND kunde_id = :id AND :frei = 'Ł' AND ort = :leer";

        var plan = await SqlScriptPlan.Prepare(Script(sql), variables, writable: true, single: true).FollowColumnsAsync(schema, Ct);
        var refused = SqlScriptPlan.Prepare(Script("SELECT * FROM kunden WHERE ort = :ort"), [], writable: true, single: true);

        Assert.Equal(
            [
                OracleTypeHint.NVarchar2, OracleTypeHint.NChar, OracleTypeHint.NVarchar2, OracleTypeHint.Char, OracleTypeHint.Number,
                OracleTypeHint.Varchar2, OracleTypeHint.Varchar2,
            ],
            Assert.Single(plan.Statements).Query.Parameters.Select(p => p.Type));
        Assert.Same(refused, await refused.FollowColumnsAsync(schema, Ct));
        Assert.Same(plan, await plan.FollowColumnsAsync(null, Ct)); // no schema yet: as typed
    }

    /// <summary>
    /// R12 review, 2: a script started from a cell of an NVARCHAR2 column compares its bind with no column the analysis sees
    /// (<c>LIKE '%' || :p || '%'</c>) – the column its value came from makes it national, also without the schema or after
    /// the limit. A column it is compared with wins.
    /// </summary>
    [Fact]
    public async Task A_bind_compared_with_no_column_follows_the_column_its_value_came_from()
    {
        var (schema, _) = await KundenAsync();
        var ort = new ColumnInfo("ORT", "NVARCHAR2", 50, true, null, null, true, false, null, 4);
        IReadOnlyList<SqlVariable> variables = [new("p", SqlVariableType.Text, "Ł"), new("k", SqlVariableType.Text, "AB")];
        var plan = SqlScriptPlan.Prepare(
            Script("SELECT * FROM kunden WHERE ort LIKE '%' || :p || '%' AND kuerzel = :k"), variables, writable: true, single: true);
        var from = new Dictionary<string, ColumnInfo>(StringComparer.OrdinalIgnoreCase) { ["P"] = ort, ["K"] = ort };

        var (followed, _) = await plan.FollowColumnsAsync(schema, from, TimeSpan.FromMinutes(1), Ct);
        var (offline, _) = await plan.FollowColumnsAsync(null, from, TimeSpan.FromMinutes(1), Ct);
        var (without, _) = await plan.FollowColumnsAsync(schema, null, TimeSpan.FromMinutes(1), Ct);

        // :k is compared with KUERZEL (CHAR): that column counts, not the one named.
        Assert.Equal([OracleTypeHint.NVarchar2, OracleTypeHint.Varchar2], Assert.Single(followed.Statements).Query.Parameters.Select(p => p.Type));
        Assert.Equal([OracleTypeHint.NVarchar2, OracleTypeHint.NVarchar2], Assert.Single(offline.Statements).Query.Parameters.Select(p => p.Type));
        Assert.Equal([OracleTypeHint.Varchar2, OracleTypeHint.Varchar2], Assert.Single(without.Statements).Query.Parameters.Select(p => p.Type));
    }

    /// <summary>
    /// R12 review, 1: the columns of a table read slowly (VPN). A query runs as typed after the limit and says so; a write
    /// waits – a text bound as VARCHAR2 would store "?" in an NVARCHAR2 column for what the database character set lacks.
    /// </summary>
    [Fact]
    public async Task A_write_waits_for_the_columns_a_query_only_up_to_the_limit()
    {
        var (schema, reader) = await KundenAsync();
        var kunden = Kunden;
        var details = await reader.GetDetailsAsync(kunden, Ct);
        var slow = new SchemaCache(reader, "APP");
        await slow.LoadAsync(Ct);
        var answered = new TaskCompletionSource();
        reader.GetDetailsAsync(kunden, Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await answered.Task;
            return details;
        });
        IReadOnlyList<SqlVariable> variables = [new("ort", SqlVariableType.Text, "Łódź")];
        var query = SqlScriptPlan.Prepare(Script("SELECT * FROM kunden WHERE ort = :ort"), variables, writable: true, single: true);
        var write = SqlScriptPlan.Prepare(Script("UPDATE kunden SET ort = :ort"), variables, writable: true, single: true);
        var limit = TimeSpan.FromMilliseconds(20);

        var (late, lateAsTyped) = await query.FollowColumnsAsync(slow, null, limit, Ct);
        var writing = write.FollowColumnsAsync(slow, null, limit, Ct);
        await Task.Delay(limit * 5, Ct); // well past the limit: the write still waits
        var waited = !writing.IsCompleted;
        answered.SetResult();
        var (written, writeAsTyped) = await writing;
        var (known, knownAsTyped) = await query.FollowColumnsAsync(schema, null, limit, Ct);

        Assert.True(lateAsTyped);
        Assert.Same(query, late);
        Assert.True(waited);
        Assert.False(writeAsTyped);
        Assert.Equal(OracleTypeHint.NVarchar2, Assert.Single(Assert.Single(written.Statements).Query.Parameters).Type);
        Assert.False(knownAsTyped); // read before: in time
        Assert.Equal(OracleTypeHint.NVarchar2, Assert.Single(Assert.Single(known.Statements).Query.Parameters).Type);
    }

    /// <summary>
    /// R12 review, 10: a table whose columns could not be read left the binds as typed without a word – a write then bound
    /// VARCHAR2 to an NVARCHAR2 column. A write throws now, a query runs as typed and says so.
    /// </summary>
    [Fact]
    public async Task A_table_that_cannot_be_read_stops_a_write_and_leaves_a_query_as_typed()
    {
        var (_, reader) = await KundenAsync();
        var broken = new SchemaCache(reader, "APP");
        await broken.LoadAsync(Ct);
        reader.GetDetailsAsync(Kunden, Arg.Any<CancellationToken>()).ThrowsAsync(new DatabaseException("insufficient privileges", "ORA-01031"));
        IReadOnlyList<SqlVariable> variables = [new("ort", SqlVariableType.Text, "Łódź")];
        var query = SqlScriptPlan.Prepare(Script("SELECT * FROM kunden WHERE ort = :ort"), variables, writable: true, single: true);
        var write = SqlScriptPlan.Prepare(Script("UPDATE kunden SET ort = :ort"), variables, writable: true, single: true);
        var limit = TimeSpan.FromMinutes(1);

        var (read, asTyped) = await query.FollowColumnsAsync(broken, null, limit, Ct);
        var error = await Assert.ThrowsAsync<DatabaseException>(() => write.FollowColumnsAsync(broken, null, limit, Ct));

        Assert.True(asTyped);
        Assert.Same(query, read);
        Assert.Equal("ORA-01031", error.ErrorCode);
    }
}
