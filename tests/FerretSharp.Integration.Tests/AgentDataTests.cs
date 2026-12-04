using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The data tools of WP-99 M2 against Oracle: rows on the agents' own session in a read-only snapshot, hidden columns not in
/// the statement at all, the plan through the explorer session.
/// </summary>
public sealed class AgentDataTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private OracleSession? _explorer;
    private ReadSession _reads = null!;
    private AgentToolbox _box = null!;
    private AgentToolbox _open = null!;
    private AgentToolbox _plain = null!;
    private ReadSession _plainReads = null!;

    /// <summary>A user without rights on the V$ views (review of WP-99 M4: run_select only for such a one).</summary>
    private const string PlainUser = "FS_AGENT_PLAIN";
    private const string PlainPassword = "Plain2026x";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        await RunAsync(
            "BEGIN EXECUTE IMMEDIATE 'DROP TABLE AGENT_KUNDEN PURGE'; EXCEPTION WHEN OTHERS THEN NULL; END;",
            "CREATE TABLE AGENT_KUNDEN (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(100), EMAIL VARCHAR2(200), ANGELEGT DATE)",
            "INSERT INTO AGENT_KUNDEN VALUES (1, 'Meier', 'meier@example.com', DATE '2026-01-31')",
            "INSERT INTO AGENT_KUNDEN VALUES (2, 'Huber', 'huber@example.com', DATE '2026-02-01')",
            "INSERT INTO AGENT_KUNDEN VALUES (3, 'Schulz', NULL, NULL)");
        _explorer = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Agent tests"), Ct);
        var schema = new SchemaCache(new OracleSchemaReader(_explorer), profile.EffectiveSchema);
        await schema.LoadAsync(Ct);
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(profile.Id, password);
        _reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), new OracleDatabaseConnector(), null, ReadSession.AgentAction, readOnlySnapshots: true);
        _reads.Attach(profile);
        AgentToolbox Box(string? hidden)
        {
            var released = profile with { AgentAccess = AgentAccess.Data, AgentHiddenColumns = hidden };
            var connections = Substitute.For<IAgentConnections>();
            connections.Open.Returns([new AgentConnection(released, schema, null, null, null, null, new AgentRows(_reads))]);
            return new AgentToolbox(connections);
        }

        _box = Box("*.EMAIL");
        _open = Box(null); // run_select only where no column is hidden (review WP-99 M2)

        // The test user may read V$SESSION (SELECT_CATALOG_ROLE, also granted by ServerLoadTests); a plain one may not.
        var system = new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = "system" }.ConnectionString;
        await RunOnAsync(system,
            $"GRANT SELECT_CATALOG_ROLE TO {OracleIdentifier.Quote(profile.EffectiveSchema)}",
            $"BEGIN EXECUTE IMMEDIATE 'CREATE USER {PlainUser} IDENTIFIED BY {PlainPassword}'; EXCEPTION WHEN OTHERS THEN IF SQLCODE <> -1920 THEN RAISE; END IF; END;",
            $"GRANT CREATE SESSION TO {PlainUser}");
        await RunAsync($"GRANT SELECT ON AGENT_KUNDEN TO {PlainUser}");
        var plain = profile with { Id = Guid.NewGuid(), User = PlainUser, AgentAccess = AgentAccess.Data };
        secrets.SetPassword(plain.Id, PlainPassword);
        _plainReads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), new OracleDatabaseConnector(), null, ReadSession.AgentAction, readOnlySnapshots: true);
        _plainReads.Attach(plain);
        var plainConnections = Substitute.For<IAgentConnections>();
        plainConnections.Open.Returns([new AgentConnection(plain, schema, null, null, null, null, new AgentRows(_plainReads))]);
        _plain = new AgentToolbox(plainConnections);
    }

    public async ValueTask DisposeAsync()
    {
        if (_explorer is not null)
        {
            await _reads.DetachAsync();
            await _plainReads.DetachAsync();
            await _explorer.DisposeAsync();
        }
    }

    private Task RunAsync(params string[] statements) => RunOnAsync(oracle.RequireConnectionString(), statements);

    private static async Task RunOnAsync(string connectionString, params string[] statements)
    {
        await using var connection = new OracleConnection(connectionString);
        await connection.OpenAsync(Ct);
        foreach (var sql in statements.Append("COMMIT"))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public async Task Query_table_count_and_plan_read_through_the_filter_model_without_the_hidden_column()
    {
        var set = await _box.QueryTableAsync("Container", "AGENT_KUNDEN",
            [new AgentFilter("ANGELEGT", "gte", ["2026-01-01"])], [new AgentSort("NAME", false)], null, 1, 0, Ct);
        var count = await _box.CountAsync("Container", "agent_kunden", [new AgentFilter("NAME", "in", ["Meier", "Schulz"])], Ct);
        var plan = await _box.ExplainPlanAsync("Container", "SELECT * FROM AGENT_KUNDEN WHERE ID = :id", Ct);

        Assert.Equal(["ID", "NAME", "ANGELEGT"], set.Columns.Select(c => c.Name));
        Assert.Equal([2m, "Huber", "2026-02-01T00:00:00"], Assert.Single(set.Rows));
        Assert.True(set.More);
        Assert.Equal(2L, count.Rows);
        Assert.Equal("SELECT STATEMENT", plan.Steps[0].Operation);
        Assert.Contains(plan.Steps, s => s.Operation.StartsWith("INDEX UNIQUE SCAN", StringComparison.Ordinal)); // by the primary key
    }

    /// <summary>
    /// Review of WP-99 M4: and only where the user may not read the V$ views – the test user may (SELECT_CATALOG_ROLE), the
    /// plain one may not.
    /// </summary>
    [Fact]
    public async Task Run_select_reads_in_a_read_only_transaction_and_only_where_no_column_is_hidden()
    {
        var owner = oracle.RequireProfile().Profile.EffectiveSchema;
        var set = await _plain.RunSelectAsync("Container", $"SELECT k.*, DBMS_TRANSACTION.LOCAL_TRANSACTION_ID AS TX FROM {owner}.AGENT_KUNDEN k WHERE ID = :id",
            new Dictionary<string, object?> { ["id"] = 1m }, 10, Ct);
        var catalog = await Assert.ThrowsAsync<AgentException>(() => _open.RunSelectAsync("Container", "SELECT osuser, machine FROM v$session", null, 10, Ct));

        var row = Assert.Single(set.Rows);
        Assert.Equal(["ID", "NAME", "EMAIL", "ANGELEGT", "TX"], set.Columns.Select(c => c.Name));
        Assert.NotNull(row[4]); // a transaction is open: the snapshot (SET TRANSACTION READ ONLY), on a profile that is not read-only
        await Assert.ThrowsAsync<AgentException>(() => _box.RunSelectAsync("Container", "SELECT DBMS_XMLGEN.GETXML('SELECT * FROM AGENT_KUNDEN') FROM DUAL", null, 10, Ct));
        Assert.Equal(AgentToolbox.SessionViewsRefusal, catalog.Message);
    }

    /// <summary>Review WP-99 M2: a count read in the snapshot of the agents' session's first call and never saw a new row.</summary>
    [Fact]
    public async Task A_count_sees_a_row_committed_after_the_agents_last_call()
    {
        var before = await _box.CountAsync("Container", "AGENT_KUNDEN", [], Ct);
        await RunAsync("INSERT INTO AGENT_KUNDEN VALUES (4, 'Neu', NULL, NULL)");

        var after = await _box.CountAsync("Container", "AGENT_KUNDEN", [], Ct);

        Assert.Equal(before.Rows + 1, after.Rows);
    }
}
