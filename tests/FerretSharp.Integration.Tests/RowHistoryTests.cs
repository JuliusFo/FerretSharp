using System.Diagnostics;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>The history of a row against Oracle (WP-124, ADR 0079): what Flashback Version Query returns, and that it says when it cannot.</summary>
public sealed class RowHistoryTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private OracleSession? _session;
    private OracleDataAccess _data = null!;
    private OracleSchemaReader _schema = null!;
    private string _owner = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        _owner = profile.EffectiveSchema;
        _session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Row history tests"), Ct);
        _data = new OracleDataAccess(_session);
        _schema = new OracleSchemaReader(_session);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }
    }

    [Fact]
    public async Task Every_commit_leaves_a_version_with_its_time_and_the_changed_columns()
    {
        await CreateAsync("RH_ORDERS", "ID NUMBER(10) PRIMARY KEY, STATUS VARCHAR2(20), NOTE CLOB, DOC XMLTYPE, OLD LONG",
            "INSERT INTO RH_ORDERS VALUES (1, 'open', 'first', XMLTYPE('<a/>'), 'x')", "INSERT INTO RH_ORDERS VALUES (2, 'open', NULL, NULL, NULL)");
        var table = await DetailsAsync("RH_ORDERS");
        var from = await ReadableScnAsync("RH_ORDERS");
        await RunAsync("UPDATE RH_ORDERS SET STATUS = 'busy' WHERE ID = 1", "UPDATE RH_ORDERS SET NOTE = 'second' WHERE ID = 1"); // one transaction, one version
        await RunAsync("DELETE FROM RH_ORDERS WHERE ID = 1");
        await RunAsync("INSERT INTO RH_ORDERS (ID, STATUS) VALUES (1, 'again')");
        await RunAsync("DELETE FROM RH_ORDERS WHERE ID = 1", "INSERT INTO RH_ORDERS (ID, STATUS) VALUES (1, 'replaced')");

        var entries = RowHistory.Compare(await _data.ReadRowVersionsAsync(table, new([1m]), from, Ct));

        Assert.Equal(
            [
                (RowVersionKind.Inserted, "replaced"), (RowVersionKind.Deleted, "again"), (RowVersionKind.Inserted, "again"),
                (RowVersionKind.Deleted, "busy"), (RowVersionKind.Changed, "busy"), (RowVersionKind.Existing, "open"),
            ],
            entries.Select(e => (e.Kind, (string)e.Version.Row.Values[1]!)));
        Assert.Equal([1, 2], entries[4].Changed.Order());
        Assert.Equal([1], entries[0].Changed); // against the row it replaced in the same transaction
        Assert.All(entries.SkipLast(1), e => Assert.InRange(e.Version.At!.Value, DateTimeOffset.Now.AddMinutes(-3), DateTimeOffset.Now.AddMinutes(1)));
        Assert.Null(entries[^1].Version.At);

        // The other row: there, and unchanged. And one that never was.
        Assert.Equal(RowVersionKind.Existing, Assert.Single((await _data.ReadRowVersionsAsync(table, new([2m]), from, Ct)).Versions).Kind);
        Assert.Empty((await _data.ReadRowVersionsAsync(table, new([3m]), from, Ct)).Versions);
    }

    /// <summary>A changed primary key: deleted under the old one, under the new one an update without the version before.</summary>
    [Fact]
    public async Task A_changed_key_splits_the_history_and_uncommitted_changes_are_not_in_it()
    {
        await CreateAsync("RH_KEYS", "A NUMBER(10), B VARCHAR2(10), N NUMBER, PRIMARY KEY (A, B)", "INSERT INTO RH_KEYS VALUES (1, 'x', 1)");
        var table = await DetailsAsync("RH_KEYS");
        var from = await ReadableScnAsync("RH_KEYS");
        await RunAsync("UPDATE RH_KEYS SET B = 'y'");

        await using var other = new OracleConnection(oracle.RequireConnectionString());
        await other.OpenAsync(Ct);
        await using var transaction = other.BeginTransaction();
        await using var update = other.CreateCommand();
        update.CommandText = "UPDATE RH_KEYS SET N = 99";
        await update.ExecuteNonQueryAsync(Ct);

        // As on a read-only profile (Prod), whose read session runs in read-only transactions.
        var (profile, password) = oracle.RequireProfile();
        await using var locked = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Row history locked"), Ct);
        await locked.UseReadOnlySnapshotsAsync(Ct);
        var data = new OracleDataAccess(locked);
        var old = RowHistory.Compare(await data.ReadRowVersionsAsync(table, new([1m, "x"]), from, Ct));
        var now = RowHistory.Compare(await data.ReadRowVersionsAsync(table, new([1m, "y"]), from, Ct));

        Assert.Equal([RowVersionKind.Deleted, RowVersionKind.Existing], old.Select(e => e.Kind));
        var entry = Assert.Single(now);
        Assert.Equal((RowVersionKind.Changed, 1m), (entry.Kind, entry.Version.Row.Values[2]));
        Assert.Null(entry.Before);
    }

    /// <summary>
    /// DDL that ends flashback is reported by Oracle, and the history can be read from behind it. With <c>MINVALUE</c> this very case returned
    /// the row without end. Not through <see cref="RowHistory.ReadAsync"/>: an instance just started reads back only to its start (ORA-30052).
    /// </summary>
    [Fact]
    public async Task After_ddl_the_history_begins_behind_it()
    {
        await CreateAsync("RH_DDL", "ID NUMBER(10) PRIMARY KEY, N NUMBER, GONE NUMBER", "INSERT INTO RH_DDL VALUES (1, 1, 1)");
        var before = await ReadableScnAsync("RH_DDL");
        await RunAsync("ALTER TABLE RH_DDL DROP COLUMN GONE");
        var table = await DetailsAsync("RH_DDL");
        var refused = await Assert.ThrowsAsync<DatabaseException>(() => _data.ReadRowVersionsAsync(table, new([1m]), before, Ct));
        Assert.Equal("ORA-01466", refused.ErrorCode);

        await Task.Delay(RowHistory.AfterDdl + TimeSpan.FromSeconds(4), Ct);
        await RunAsync("UPDATE RH_DDL SET N = 2");
        var since = await _data.SinceDdlAsync(table.Table.Ref, Ct);
        Assert.InRange(since!.Value, RowHistory.AfterDdl + TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(2));
        var point = await _data.PointBackAsync(since.Value - RowHistory.AfterDdl, Ct);
        Assert.InRange(point.At!.Value, DateTimeOffset.Now.AddMinutes(-3), DateTimeOffset.Now.AddMinutes(1)); // on the server's clock, here the same as the test's
        var read = RowHistory.Compare(await _data.ReadRowVersionsAsync(table, new([1m]), point.Scn, Ct));

        Assert.Equal([RowVersionKind.Changed, RowVersionKind.Existing], read.Select(e => e.Kind));
    }

    /// <summary>Review 3.86.0, C8: cut at the limit, and said so – without the word the history looks complete.</summary>
    [Fact]
    public async Task More_versions_than_the_limit_are_cut_and_said()
    {
        await CreateAsync("RH_MANY", "ID NUMBER(10) PRIMARY KEY, N NUMBER", "INSERT INTO RH_MANY VALUES (1, 0)");
        var table = await DetailsAsync("RH_MANY");
        var from = await ReadableScnAsync("RH_MANY");
        await using (var connection = new OracleConnection(oracle.RequireConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = $"BEGIN FOR i IN 1..{RowHistory.MaxVersions + 1} LOOP UPDATE RH_MANY SET N = i WHERE ID = 1; COMMIT; END LOOP; END;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        var read = await _data.ReadRowVersionsAsync(table, new([1m]), from, Ct);

        Assert.Equal((RowHistory.MaxVersions, true), (read.Versions.Count, read.More));
    }

    private async Task RunAsync(params string[] statements)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var transaction = connection.BeginTransaction();
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }

        await transaction.CommitAsync(Ct);
    }

    private Task CreateAsync(string table, string columns, params string[] rows) =>
        RunAsync([$"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {table} PURGE'; EXCEPTION WHEN OTHERS THEN NULL; END;", $"CREATE TABLE {table} ({columns})", .. rows]);

    private Task<TableDetails> DetailsAsync(string table) => _schema.GetDetailsAsync(new TableSummary(_owner, table, TableKind.Table), Ct);

    /// <summary>The first SCN the table can be read from: Oracle refuses one within about a second of its CREATE TABLE (ORA-01466).</summary>
    private async Task<long> ReadableScnAsync(string table)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT MAX(ORA_ROWSCN) FROM {table}";
        var committed = Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        for (var watch = Stopwatch.StartNew(); ; await Task.Delay(250, Ct))
        {
            var scn = (await _data.CurrentPointAsync(exact: false, Ct)).Scn;
            command.CommandText = $"SELECT COUNT(*) FROM {table} VERSIONS BETWEEN SCN {scn} AND MAXVALUE";
            try
            {
                if (scn >= committed)
                {
                    await command.ExecuteScalarAsync(Ct);
                    return scn;
                }
            }
            catch (OracleException ex) when (ex.Number == OracleErrorCodes.DefinitionChanged && watch.Elapsed < TimeSpan.FromSeconds(20))
            {
                // too close behind the CREATE TABLE
            }

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "The table is not readable by versions.");
        }
    }
}
