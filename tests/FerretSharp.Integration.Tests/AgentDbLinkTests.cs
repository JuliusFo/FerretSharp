using System.Globalization;
using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// Free queries of agents and database links (review 3.75.0, A1): a link reaches another database – Prod, say – and the
/// read-only snapshot of the agents' session holds back neither its rows nor a function there that writes. A user of its own,
/// so its private link is no link of the other agent tests (they run in parallel against the same container).
/// </summary>
public sealed class AgentDbLinkTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string LinkUser = "AGENT_LINKS";
    private const string LinkPassword = "Links_2026";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private ConnectionProfile _profile = null!;
    private ReadSession _reads = null!;
    private OracleSession? _explorer;
    private AgentToolbox _box = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, _) = oracle.RequireProfile();
        var service = ((HostPortAddress)profile.Address).ServiceName;
        await Gate.WaitAsync(Ct);
        try
        {
            if (!_created)
            {
                await RunOnAsync(System(),
                    $"CREATE USER {LinkUser} IDENTIFIED BY \"{LinkPassword}\" QUOTA UNLIMITED ON users",
                    $"GRANT CREATE SESSION, CREATE TABLE, CREATE PROCEDURE, CREATE DATABASE LINK TO {LinkUser}");
                // The link leads back into the same database (the listener inside the container): the other side of a link,
                // as a link to Prod would be.
                await RunOnAsync(Login(),
                    "CREATE TABLE LINK_WRITES (N NUMBER)",
                    "INSERT INTO LINK_WRITES VALUES (1)",
                    "COMMIT",
                    """
                    CREATE FUNCTION LINK_WRITE RETURN NUMBER IS
                      PRAGMA AUTONOMOUS_TRANSACTION;
                    BEGIN
                      INSERT INTO LINK_WRITES VALUES (99);
                      COMMIT;
                      RETURN 1;
                    END;
                    """,
                    $"CREATE DATABASE LINK LOOP CONNECT TO {LinkUser} IDENTIFIED BY \"{LinkPassword}\" USING '//localhost:1521/{service}'");
                _created = true;
            }
        }
        finally
        {
            Gate.Release();
        }

        _profile = profile with { Id = Guid.NewGuid(), User = LinkUser, DefaultSchema = null, AgentAccess = AgentAccess.Data };
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(_profile.Id, LinkPassword);
        _reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), new OracleDatabaseConnector(), null, ReadSession.AgentAction, readOnlySnapshots: true);
        _reads.Attach(_profile);
        _explorer = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(_profile, LinkPassword), new SessionContext("FerretSharp", "Agent link tests"), Ct);
        var schema = new SchemaCache(new OracleSchemaReader(_explorer), LinkUser);
        await schema.LoadAsync(Ct);
        var connections = Substitute.For<IAgentConnections>();
        connections.Open.Returns([new AgentConnection(_profile, schema, null, null, null, null, new AgentRows(_reads))]);
        _box = new AgentToolbox(connections);
    }

    public async ValueTask DisposeAsync()
    {
        if (_explorer is not null)
        {
            await _reads.DetachAsync();
            await _explorer.DisposeAsync();
        }
    }

    /// <summary>
    /// Why the link refuses free queries (measured, review 3.75.0, A1): in the agents' read-only snapshot a query reads the
    /// rows on the other side of a link, and a function there with an autonomous transaction commits what it writes. Should a
    /// later Oracle refuse either, the refusal may be looked at again – this test then fails.
    /// </summary>
    [Fact]
    public async Task Through_a_link_a_read_only_snapshot_reads_the_other_side_and_a_function_there_writes()
    {
        var rows = new AgentRows(_reads);

        var read = await rows.ReadSqlAsync(new QuerySpec("SELECT COUNT(*) FROM link_writes@loop WHERE n = 1", []), 1, Ct);
        Assert.Equal(1m, Convert.ToDecimal(read.Rows[0][0], CultureInfo.InvariantCulture));

        await rows.ReadSqlAsync(new QuerySpec("SELECT link_write@loop() FROM dual", []), 1, Ct);
        Assert.Equal(1, await CountWrittenAsync());
    }

    [Fact]
    public async Task A_user_who_sees_a_link_gets_no_free_query_and_no_script()
    {
        var refused = await Assert.ThrowsAsync<AgentException>(() => _box.RunSelectAsync(_profile.Name, "SELECT 1 FROM dual", null, 5, Ct));
        Assert.Contains("database link", refused.Message, StringComparison.Ordinal);
        Assert.False(_box.ListConnections().Single().RunSelect); // known now: list_connections says so

        var count = await _box.CountAsync(_profile.Name, "LINK_WRITES", [], Ct); // the table tools stay
        Assert.True(count.Rows >= 1);
    }

    private async Task<int> CountWrittenAsync()
    {
        await using var connection = new OracleConnection(Login());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM LINK_WRITES WHERE N = 99";
        return Convert.ToInt32(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private string System() => new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = "system" }.ConnectionString;

    private string Login() => new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = LinkUser, Password = LinkPassword }.ConnectionString;

    private static async Task RunOnAsync(string connectionString, params string[] statements)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }
}
