using FerretSharp.Core.Connections;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The data quality check (WP-43, ADR 0077) against Oracle: its numbers are those of the filter "Show rows" opens with, the
/// dictionary says which sequence fills which key, and the statements it offers do what they say.
/// </summary>
public sealed class DataQualityTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private static readonly string[] Setup =
    [
        "CREATE TABLE DQ_POSITION (AUFTRAG_ID NUMBER(10), POS_NR NUMBER(4), PRIMARY KEY (AUFTRAG_ID, POS_NR))",
        "CREATE TABLE DQ_LIEFERUNG (ID NUMBER(10) PRIMARY KEY, AUFTRAG_ID NUMBER(10), POS_NR NUMBER(4), DQ_KUERZEL VARCHAR2(5))",
        "CREATE TABLE DQ_LAND (DQ_KUERZEL CHAR(3) PRIMARY KEY)", // no key name another test's table has a column of: that would be an inferred relationship there
        "INSERT INTO DQ_POSITION VALUES (1, 1)",
        "INSERT INTO DQ_LAND VALUES ('DE')",
        "INSERT INTO DQ_LIEFERUNG VALUES (1, 1, 1, 'DE')",
        "INSERT INTO DQ_LIEFERUNG VALUES (2, 7, 1, 'XX')",
        "INSERT INTO DQ_LIEFERUNG VALUES (3, 7, 1, NULL)",
        "INSERT INTO DQ_LIEFERUNG VALUES (4, 8, 2, 'DE')",
        "INSERT INTO DQ_LIEFERUNG VALUES (5, 9, NULL, 'DE')", // a composite key with one NULL references nothing
        "ALTER TABLE DQ_LIEFERUNG ADD CONSTRAINT DQ_FK_POS FOREIGN KEY (AUFTRAG_ID, POS_NR) REFERENCES DQ_POSITION DISABLE",
        "COMMIT",
    ];

    private OracleSession? _session;
    private OracleDataAccess _data = null!;
    private OracleSchemaReader _reader = null!;
    private ReadSession _reads = null!;
    private string _owner = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        _owner = profile.EffectiveSchema;
        await Gate.WaitAsync(Ct);
        try
        {
            if (!_created)
            {
                await RunAsync(Setup);
                _created = true;
            }
        }
        finally
        {
            Gate.Release();
        }

        _session = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Data quality"), Ct);
        _data = new OracleDataAccess(_session);
        _reader = new OracleSchemaReader(_session);
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(profile.Id, password);
        _reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), new OracleDatabaseConnector(), null, ReadSession.CheckAction);
        _reads.Attach(profile);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _reads.DetachAsync();
            await _session.DisposeAsync();
        }
    }

    private async Task RunAsync(params string[] statements)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }
    }

    private Task<TableDetails> TableAsync(string name) => _reader.GetDetailsAsync(new TableSummary(_owner, name, TableKind.Table), Ct);

    /// <summary>"Show rows" filters by "has none" and IS NOT NULL: other rows than counted would send the user looking for a difference.</summary>
    [Theory]
    [InlineData("AUFTRAG_ID,POS_NR", "DQ_POSITION", "AUFTRAG_ID,POS_NR", 3, 2)]
    [InlineData("DQ_KUERZEL", "DQ_LAND", "DQ_KUERZEL", 4, 2)] // VARCHAR2 against CHAR(3): 'DE' finds no 'DE ' – in both
    public async Task The_number_is_that_of_the_filter_that_shows_the_rows(string from, string to, string toColumns, int rows, int values)
    {
        var relation = new ForeignKeyInfo("R", new(_owner, "DQ_LIEFERUNG"), from.Split(','), new(_owner, to), toColumns.Split(','), FkSource.ClrModel);
        var (table, target) = (await TableAsync("DQ_LIEFERUNG"), await TableAsync(to));

        var orphans = await QualityReads.OrphansAsync(_data, relation, Ct);

        var filter = RowFilter.Of(QualityFilters.Orphans(relation)).With(new RelatedTables(t => t == target.Table.Ref ? target : null));
        Assert.Equal((rows, values), (orphans.Rows, orphans.Values));
        Assert.Equal(orphans.Rows, await _data.CountAsync(table, filter, Ct));
        Assert.Equal(values, orphans.Examples.Count);
    }

    [Fact]
    public async Task A_foreign_key_is_enabled_only_once_every_row_has_its_parent()
    {
        await RunAsync(
            "CREATE TABLE DQ_ON_P (ID NUMBER(10) PRIMARY KEY)", "CREATE TABLE DQ_ON_C (ID NUMBER(10) PRIMARY KEY, P_ID NUMBER(10))",
            "INSERT INTO DQ_ON_C VALUES (1, 5)", "ALTER TABLE DQ_ON_C ADD CONSTRAINT DQ_FK_ON FOREIGN KEY (P_ID) REFERENCES DQ_ON_P DISABLE");
        async Task<ForeignKeyInfo> ReadAsync() => (await _reader.GetForeignKeysAsync([_owner], Ct)).Single(f => f.Name == "DQ_FK_ON");
        var enable = QualityDdl.Enable(await ReadAsync()).Sql;

        var refused = await Assert.ThrowsAsync<OracleException>(() => RunAsync(enable));
        Assert.Equal(2298, refused.Number);
        Assert.False((await ReadAsync()).Enforced);

        await RunAsync("INSERT INTO DQ_ON_P VALUES (5)", "COMMIT", enable);
        Assert.True((await ReadAsync()).Enforced);
    }

    [Fact]
    public async Task The_dictionary_says_which_sequence_fills_which_key()
    {
        await RunAsync(
            "CREATE SEQUENCE DQ_S_DEF", "CREATE SEQUENCE DQ_S_TRG", "CREATE SEQUENCE DQ_S_AUD", "CREATE SEQUENCE DQ_S_FREE CACHE 50",
            "CREATE TABLE DQ_T_ID (ID NUMBER GENERATED BY DEFAULT ON NULL AS IDENTITY PRIMARY KEY, X NUMBER)",
            "CREATE TABLE DQ_T_DEF (ID NUMBER DEFAULT DQ_S_DEF.NEXTVAL PRIMARY KEY)",
            "CREATE TABLE DQ_T_TRG (ID NUMBER PRIMARY KEY, X NUMBER)",
            "CREATE TABLE DQ_T_AUD (ID NUMBER PRIMARY KEY, BASE NUMBER)",
            "CREATE TRIGGER DQ_TRG_BI BEFORE INSERT ON DQ_T_TRG FOR EACH ROW BEGIN IF :new.ID IS NULL THEN :new.ID := DQ_S_TRG.NEXTVAL; END IF; END;",
            // Takes a number for its own table and only reads the key: DQ_S_AUD is not what fills DQ_T_TRG.
            "CREATE TRIGGER DQ_TRG_AUD AFTER INSERT ON DQ_T_TRG FOR EACH ROW BEGIN INSERT INTO DQ_T_AUD VALUES (DQ_S_AUD.NEXTVAL, :new.ID); END;");

        var sequences = KeySequences.Of(_owner, await _reader.GetSequencesAsync(_owner, Ct));

        (string Table, SequenceLink Link)[] Of(string name) => [.. sequences.Single(s => s.Sequence.Name == name).Targets.Select(t => (t.Key.Table, t.Link))];
        Assert.Equal([("DQ_T_DEF", SequenceLink.Default)], Of("DQ_S_DEF"));
        Assert.Equal([("DQ_T_TRG", SequenceLink.Trigger)], Of("DQ_S_TRG"));
        Assert.Empty(Of("DQ_S_AUD"));
        Assert.Empty(Of("DQ_S_FREE"));
        Assert.Equal(50, sequences.Single(s => s.Sequence.Name == "DQ_S_FREE").Sequence.CacheSize);
        var identity = sequences.Single(s => s.Targets.Any(t => t.Key.Table == "DQ_T_ID")).Targets[0];
        Assert.Equal((SequenceLink.Identity, false, true), (identity.Link, identity.Key.IdentityAlways, identity.Key.DefaultOnNull));
    }

    /// <summary>The next value taken after the statement is above every key – for a sequence of its own and for Oracle's behind an identity column.</summary>
    [Fact]
    public async Task A_sequence_behind_its_keys_is_found_and_set_above_them()
    {
        await RunAsync(
            "CREATE SEQUENCE DQ_S_BACK", "CREATE TABLE DQ_B_DEF (ID NUMBER DEFAULT DQ_S_BACK.NEXTVAL PRIMARY KEY, X NUMBER)",
            "CREATE TABLE DQ_B_ID (ID NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, X NUMBER)",
            "INSERT INTO DQ_B_DEF (ID) VALUES (500)", "ALTER TABLE DQ_B_ID MODIFY (ID GENERATED BY DEFAULT AS IDENTITY)",
            "INSERT INTO DQ_B_ID (ID) VALUES (700)", "ALTER TABLE DQ_B_ID MODIFY (ID GENERATED ALWAYS AS IDENTITY)",
            // Counts 1, 11, 21 …: goes on with 811, not with 801 (review WP-43, 5 and 7).
            "CREATE TABLE DQ_B_TEN (ID NUMBER GENERATED BY DEFAULT AS IDENTITY (INCREMENT BY 10 MAXVALUE 99999 NOCACHE ORDER) PRIMARY KEY, X NUMBER)",
            "INSERT INTO DQ_B_TEN (ID) VALUES (805)", "COMMIT");

        async Task<List<SequenceFinding>> CheckAsync() =>
            [.. (await QualityReads.SequencesAsync(_reads, _owner, null, null, Ct))
                .Where(f => f.HighestIn?.Key.Table.StartsWith("DQ_B_", StringComparison.Ordinal) == true)];
        var behind = await CheckAsync();
        Assert.Equal([("DQ_B_DEF", 500m, true), ("DQ_B_ID", 700m, true), ("DQ_B_TEN", 805m, true)], behind.Select(f => (f.HighestIn!.Key.Table, f.Highest!.Value, f.IsBehind)));

        foreach (var finding in behind)
        {
            var step = QualityDdl.Restart(_owner, finding)!;
            Assert.Equal(DdlStepKind.RestartSequence, step.Kind);
            await RunAsync(step.Sql);
        }

        await RunAsync("INSERT INTO DQ_B_DEF (X) VALUES (1)", "INSERT INTO DQ_B_ID (X) VALUES (1)", "INSERT INTO DQ_B_TEN (X) VALUES (1)", "COMMIT");
        var after = await CheckAsync();
        Assert.Equal([(501m, false), (701m, false), (811m, false)], after.Select(f => (f.Highest!.Value, f.IsBehind)));
        var ten = after[2].Sequence.Sequence;
        Assert.Equal((10m, 0m, 99999m, true), (ten.IncrementBy, ten.CacheSize, ten.MaxValue, ten.IsOrdered));
        Assert.Equal((1m, SequenceInfo.DefaultMaxValue, false), (after[0].Sequence.Sequence.MinValue, after[0].Sequence.Sequence.MaxValue, after[0].Sequence.Sequence.IsOrdered));
    }

    [Fact]
    public async Task A_scalable_sequence_is_recognized()
    {
        await RunAsync("CREATE SEQUENCE DQ_S_SCALE SCALE", "CREATE SEQUENCE DQ_S_PLAIN");

        var sequences = (await _reader.GetSequencesAsync(_owner, Ct)).Sequences;

        Assert.Equal((true, false), (sequences.Single(s => s.Name == "DQ_S_SCALE").IsScalable, sequences.Single(s => s.Name == "DQ_S_PLAIN").IsScalable));
    }

    /// <summary>Why a drift inside the cache is not reported: the dictionary has the end of the block, whatever the next value is.</summary>
    [Fact]
    public async Task The_last_number_of_a_cached_sequence_is_the_end_of_its_block()
    {
        await RunAsync("CREATE SEQUENCE DQ_S_CACHE CACHE 20");
        await using (var connection = new OracleConnection(oracle.RequireConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT DQ_S_CACHE.NEXTVAL FROM dual";
            Assert.Equal(1m, Convert.ToDecimal(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(21, (await _reader.GetSequencesAsync(_owner, Ct)).Sequences.Single(s => s.Name == "DQ_S_CACHE").LastNumber);
    }
}
