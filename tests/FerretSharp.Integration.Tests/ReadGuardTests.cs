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

    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("\n")]
    public async Task These_are_no_delimiters(string blank) =>
        await Assert.ThrowsAsync<OracleException>(() => ScalarAsync($"SELECT q'{blank}a{blank}' FROM dual"));

    /// <summary>
    /// OA2: a function handed over in a literal is refused by Oracle 23 (ORA-32034). If this fails with another version, an agent's
    /// free query can bring its own writing function, and <c>run_select</c> has to be looked at again.
    /// </summary>
    [Fact]
    public async Task Dbms_xmlgen_takes_no_function_in_its_query()
    {
        var error = await Assert.ThrowsAsync<OracleException>(() => ScalarAsync(
            "SELECT DBMS_XMLGEN.GETXML('WITH FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END; SELECT f AS n FROM dual') FROM dual"));

        Assert.Contains("ORA-32034", error.Message, StringComparison.Ordinal);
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
