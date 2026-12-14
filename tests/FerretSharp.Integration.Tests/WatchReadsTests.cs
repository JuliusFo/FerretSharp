using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The session of watched tabs (WP-109) against Oracle: on a read-only profile (Prod) it runs in read-only snapshots, so a round
/// must start a new one – a later page of the snapshot of the first round never sees what others commit.
/// </summary>
public sealed class WatchReadsTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private OracleSession? _explorer;
    private ReadSession _reads = null!;
    private TableDetails _table = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        await RunAsync(
            "BEGIN EXECUTE IMMEDIATE 'DROP TABLE WATCH_ROWS PURGE'; EXCEPTION WHEN OTHERS THEN NULL; END;",
            "CREATE TABLE WATCH_ROWS (ID NUMBER(10) PRIMARY KEY, STATUS VARCHAR2(20))",
            "INSERT INTO WATCH_ROWS SELECT LEVEL, 'Offen' FROM DUAL CONNECT BY LEVEL <= 20");
        _explorer = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Watch tests"), Ct);
        var schema = new SchemaCache(new OracleSchemaReader(_explorer), profile.EffectiveSchema);
        await schema.LoadAsync(Ct);
        _table = await schema.GetDetailsAsync(schema.Find(new TableRef(schema.Owner, "WATCH_ROWS"))!, Ct);
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(profile.Id, password);
        _reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), new OracleDatabaseConnector(), null, ReadSession.WatchAction);
        _reads.Attach(profile with { ReadOnly = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (_explorer is not null)
        {
            await _reads.DetachAsync();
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

    /// <summary>Rows 11–15: a round of a tab scrolled down, which does not start at row 0 (a first page starts a snapshot itself).</summary>
    private async Task<string?> StatusOfRow12Async(bool newSnapshot)
    {
        Task<RowPage> Read(IDataAccess data, CancellationToken ct) => data.ReadPageAsync(_table, RowFilter.None, [], new PageSpec(10, 5), ct);
        var page = newSnapshot ? await _reads.ReadInNewSnapshotAsync(Read, Ct) : await _reads.ReadAsync(Read, Ct);
        return (string?)page.Rows[1].Values[1];
    }

    [Fact]
    public async Task A_round_on_a_read_only_profile_sees_what_others_committed_meanwhile()
    {
        Assert.Equal("Offen", await StatusOfRow12Async(newSnapshot: true));

        await RunAsync("UPDATE WATCH_ROWS SET STATUS = 'Geliefert' WHERE ID = 12");

        Assert.Equal("Offen", await StatusOfRow12Async(newSnapshot: false)); // the snapshot of the first round: why a round starts a new one
        Assert.Equal("Geliefert", await StatusOfRow12Async(newSnapshot: true));
    }
}
