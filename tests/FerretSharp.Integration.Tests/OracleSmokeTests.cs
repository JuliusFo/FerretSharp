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
    /// The fixture carries on if the listener is not kept up to date (WP-102): the other tests still run, this one says
    /// why – else ORA-12516 would come back in bursts without a hint.
    /// </summary>
    [Fact]
    public void The_listener_is_kept_up_to_date()
    {
        oracle.RequireConnectionString();

        Assert.True(oracle.ListenerProblem is null, $"ORA-12516 may come: {oracle.ListenerProblem}");
    }
}
