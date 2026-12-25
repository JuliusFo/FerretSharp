using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The read guard is only as good as its reading of the text: where a literal ends has to be where it ends for Oracle (deep
/// review 3.84.0 outside input, OA1 – a function hidden behind an unusual delimiter wrote from an agent's query).
/// </summary>
public sealed class ReadGuardTests(OracleContainerFixture oracle)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("\U0001F600")]
    [InlineData("\u00A0")]
    [InlineData("\u3000")]
    [InlineData("\u2028")]
    [InlineData("\r")]
    [InlineData("\v")]
    [InlineData("§")]
    public async Task A_quote_delimiter_ends_where_it_ends_for_oracle_and_the_guard_takes_none_outside_ascii(string delimiter)
    {
        var sql = $"SELECT q'{delimiter}a'b{delimiter}' AS x FROM dual";

        Assert.Equal("a'b", await ScalarAsync(sql));
        Assert.Equal(["SELECT", $"q'{delimiter}a'b{delimiter}'", "AS"], SqlTokenizer.Significant(sql).Take(3).Select(t => t.Value));
        Assert.False(OracleSession.IsReadOnlyStatement(sql));
    }

    /// <summary>The quote itself as the delimiter: legal, plain ASCII, and allowed.</summary>
    [Fact]
    public async Task The_quote_is_a_delimiter_too()
    {
        const string sql = "SELECT q''a'b'' AS x FROM dual";

        Assert.Equal("a'b", await ScalarAsync(sql));
        Assert.Equal(["SELECT", "q''a'b''", "AS"], SqlTokenizer.Significant(sql).Take(3).Select(t => t.Value));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("\n")]
    public async Task These_are_no_delimiters(string blank) =>
        await Assert.ThrowsAsync<OracleException>(() => ScalarAsync($"SELECT q'{blank}a{blank}' FROM dual"));

    /// <summary>
    /// Texts whose literal or name ended elsewhere for the tokenizer: Oracle runs the function behind it, so the guard has to see it.
    /// A case that Oracle refuses one day is no danger; a new one belongs here and into the tokenizer.
    /// </summary>
    [Theory]
    [InlineData("JSON_OBJECT(dummy:q'[a'b]')")]
    [InlineData("JSON_OBJECT(dummy:uq'[a'b]')")]
    [InlineData("uq'[a'b]'")]
    [InlineData("\u2019a'")]
    [InlineData("\u201DDUMMY\"")]
    [InlineData("\uFF51'[a'b]'")]
    [InlineData("\uFF55q'[a'b]'")]
    [InlineData("1 \uFF0F* ' */")]
    [InlineData("1 \uFF0D- '\n")]
    [InlineData("JSON_OBJECT(dummy:\u201DDUMMY\")")]
    public async Task A_function_behind_a_text_oracle_ends_is_seen_by_the_guard(string column)
    {
        var sql = $"SELECT /*+ WITH_PLSQL */ x.n, {column} FROM dual, (WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 7; END; SELECT f AS n FROM dual) x";

        Assert.Equal("7", await ScalarAsync(sql));
        Assert.False(OracleSession.IsReadOnlyStatement(sql));
        Assert.True(OracleSession.IsReadOnlyStatement($"SELECT {column} FROM dual"));
    }

    [Theory]
    [InlineData("1=1dFOR UPDATE")]
    [InlineData("1=1.5fFOR UPDATE")]
    [InlineData("1=1 FOR\0UPDATE")]
    [InlineData("1=1 FOR\u3000UPDATE")]
    public async Task A_lock_glued_to_what_stands_before_is_seen_by_the_guard(string condition)
    {
        // The view cannot be locked: the same refusal as for a lock written plainly says that Oracle read FOR UPDATE.
        async Task<int> NumberAsync(string where) => (await Assert.ThrowsAsync<OracleException>(() => ScalarAsync($"SELECT * FROM ALL_USERS WHERE {where}"))).Number;

        Assert.Equal(await NumberAsync("1=1 FOR UPDATE"), await NumberAsync(condition));
        Assert.False(OracleSession.IsReadOnlyStatement($"SELECT * FROM ALL_USERS WHERE {condition}"));
    }

    /// <summary><c>1FOR UPDATE</c> is no lock: Oracle reads <c>1F OR</c> as the tokenizer does, and misses an expression (ORA-00936).</summary>
    [Fact]
    public async Task A_float_suffix_takes_the_f_of_for()
    {
        var error = await Assert.ThrowsAsync<OracleException>(() => ScalarAsync("SELECT 1 FROM dual WHERE 1=1FOR UPDATE"));

        Assert.Equal(936, error.Number);
    }

    /// <summary>
    /// OA2: Oracle 23 runs a query from a literal, with a function of its own only by way of <c>NEWCONTEXT</c>. The words in the literal
    /// can be put together, so agents may not name what runs it.
    /// </summary>
    [Fact]
    public async Task Dbms_xmlgen_runs_a_function_from_a_literal_so_agents_cannot_name_it()
    {
        const string query = "'WI' || 'TH FUNC' || 'TION f RETURN NUMBER IS BEGIN RETURN 4711; END; SELECT f AS n FROM dual'";
        var direct = await Assert.ThrowsAsync<OracleException>(() => ScalarAsync($"SELECT DBMS_XMLGEN.GETXML({query}) FROM dual"));
        const string throughContext = $"SELECT DBMS_XMLGEN.GETXML(DBMS_XMLGEN.NEWCONTEXT({query})) FROM dual";

        Assert.Contains("ORA-32034", direct.Message, StringComparison.Ordinal);
        Assert.Contains("4711", await ScalarAsync(throughContext), StringComparison.Ordinal);
        Assert.Equal(AgentSqlRefusal.Package, AgentSql.Check(throughContext).Refusal);
    }

    private async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
