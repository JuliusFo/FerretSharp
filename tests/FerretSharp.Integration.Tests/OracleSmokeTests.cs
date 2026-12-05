using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

public class OracleSmokeTests(OracleContainerFixture oracle)
{
    [Fact]
    public async Task Select_from_dual_returns_one()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(ct);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM DUAL";
        var result = await command.ExecuteScalarAsync(ct);

        Assert.Equal(1m, Convert.ToDecimal(result));
    }

    /// <summary>
    /// The fixture carries on with <c>processes=200</c> if raising it fails (WP-102): the other tests still run, this one
    /// says why – else ORA-12516 would come back in bursts without a hint.
    /// </summary>
    [Fact]
    public void Processes_are_raised_outside_ci()
    {
        oracle.RequireConnectionString();
        Assert.SkipWhen(OracleContainerFixture.InCi, "The CI keeps the image's processes=200.");

        Assert.True(oracle.ProcessesProblem is null, $"Raising processes failed, the tests ran with 200: {oracle.ProcessesProblem}");
    }
}
