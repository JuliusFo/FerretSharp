using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Quality;

/// <summary>The statements of the check and what is made of their rows (WP-43); against Oracle: DataQualityTests.</summary>
public sealed class QualityReadsTests
{
    private static readonly ColumnInfo Art = new("KUNDENART", "NUMBER", null, false, 2, 0, false, false, null, 1);
    private static readonly ForeignKeyInfo Lieferung = new(
        "FK_LIEF", new("SHOP", "LIEFERUNG"), ["AUFTRAG_ID", "POS_NR"], new("SHOP", "POSITION"), ["A_ID", "NR"], FkSource.Declared);

    private readonly IDataAccess _data = Substitute.For<IDataAccess>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SqlColumn Number(string name) => new(name, Art with { Name = name, Precision = null, Scale = null });

    private void Answers(Func<QuerySpec, SqlPage> answer) =>
        _data.ReadSqlAsync(Arg.Any<QuerySpec>(), Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call => answer(call.ArgAt<QuerySpec>(0)));

    private static SqlPage Page(IReadOnlyList<SqlColumn> columns, params object?[][] rows) => new(columns, rows, true, TimeSpan.Zero);

    [Fact]
    public void Orphans_are_counted_in_one_scan_with_their_examples()
    {
        var sql = QueryBuilder.BuildOrphans(Lieferung, 5).Sql;

        Assert.Equal(
            """
            SELECT t."AUFTRAG_ID", t."POS_NR", COUNT(*), SUM(COUNT(*)) OVER (), COUNT(*) OVER ()
              FROM "SHOP"."LIEFERUNG" t
             WHERE t."AUFTRAG_ID" IS NOT NULL AND t."POS_NR" IS NOT NULL
               AND NOT EXISTS (SELECT 1 FROM "SHOP"."POSITION" r1 WHERE r1."A_ID" = t."AUFTRAG_ID" AND r1."NR" = t."POS_NR")
             GROUP BY t."AUFTRAG_ID", t."POS_NR"
             ORDER BY COUNT(*) DESC, t."AUFTRAG_ID", t."POS_NR"
             FETCH FIRST 5 ROWS ONLY
            """, sql, ignoreLineEndingDifferences: true);
        Assert.All(
            [sql, QueryBuilder.BuildDistinct(new("SHOP", "A"), "B").Sql, QueryBuilder.BuildMaxima("SHOP", [("A", "ID"), ("B", "ID")]).Sql],
            text => Assert.True(OracleSession.IsReadOnlyStatement(text), text));
    }

    [Fact]
    public async Task The_totals_come_with_every_row_and_no_row_means_none()
    {
        SqlColumn[] columns = [Number("AUFTRAG_ID"), Number("POS_NR"), Number("N"), Number("T"), Number("D")];
        Answers(_ => Page(columns, [1042m, 3m, 40m, 47m, 6m], [1077m, 1m, 2m, 47m, 6m]));
        var orphans = await QualityReads.OrphansAsync(_data, Lieferung, Ct);

        Assert.Equal((47L, 6L), (orphans.Rows, orphans.Values));
        Assert.Equal(["(1042, 3)", "(1077, 1)"], orphans.Examples.Select(e => e.Replace(".", "", StringComparison.Ordinal)));

        Answers(_ => Page(columns));
        Assert.Equal(0, (await QualityReads.OrphansAsync(_data, Lieferung, Ct)).Rows);
        await _data.DidNotReceive().ReadSqlAsync(Arg.Is<QuerySpec>(q => !q.LongScan), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()); // deep review 3.86.0 connection-sessions, A16
    }

    [Fact]
    public async Task Values_no_member_stands_for_are_named_and_can_be_filtered_by()
    {
        var kundenart = ValueTable.For(new("Art", "Kundenart", false, false, "KUNDENART", null, null, null, false,
            [new ValueMapping("Privat", "1", "1"), new ValueMapping("Gewerbe", "2", "2")]), Art)!;
        Answers(_ => Page([new("KUNDENART", Art)], [1m], [2m], [7m], [9m]) with { IsLastPage = false });

        var unknown = await QualityReads.UnknownValuesAsync(_data, new("SHOP", "KUNDEN"), Art, kundenart, Ct);
        await _data.DidNotReceive().ReadSqlAsync(Arg.Is<QuerySpec>(q => !q.LongScan), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());

        Assert.Equal(["7", "9"], unknown.Values);
        Assert.Equal(["7", "9"], unknown.Shown);
        Assert.True(unknown.Incomplete);
    }

    /// <summary>Kundenmerkmale: 3 is Stammkunde + Newsletter and has no member of its own.</summary>
    [Fact]
    public async Task Combinations_of_flags_are_known_a_bit_without_member_is_not()
    {
        var merkmale = ValueTable.For(new PropertyExport("Merkmale", "Kundenmerkmale", false, false, "KUNDENART", null, null, null, false,
            [new ValueMapping("Keine", "0", "0"), new ValueMapping("Stammkunde", "1", "1"), new ValueMapping("Newsletter", "2", "2")]) { IsFlagsEnum = true }, Art)!;
        Answers(_ => Page([new("KUNDENART", Art)], [0m], [3m], [16m], [17m]));

        Assert.Equal(["16", "17"], (await QualityReads.UnknownValuesAsync(_data, new("SHOP", "KUNDEN"), Art, merkmale, Ct)).Values);
    }

    [Fact]
    public async Task One_table_that_cannot_be_read_hides_no_other()
    {
        KeyColumn Key(string table) => new(table, "ID", true, null, false, false, $"SEQ_{table}.NEXTVAL");
        var sequences = KeySequences.Of("SHOP", new(
            [new("SEQ_A", 21, 1, 20, false), new("SEQ_B", 21, 1, 20, false), new("SEQ_FREE", 21, 1, 20, false)], [Key("A"), Key("B")], []));
        SqlColumn[] columns = [Number("PLACE"), Number("HIGHEST")];
        Answers(query => query.Sql.Contains("\"B\"", StringComparison.Ordinal) ? throw new DatabaseException("broken", "ORA-01187") : Page(columns, [0m, 500m]));

        List<string?> failed = [];
        var found = await QualityReads.HighestKeysAsync(_data, "SHOP", sequences, e => failed.Add(e.ErrorCode), Ct);

        Assert.Equal([("SEQ_A", 500m, true), ("SEQ_B", null, false), ("SEQ_FREE", null, false)],
            found.Select(f => (f.Sequence.Sequence.Name, f.Highest, f.IsBehind)));
        Assert.Contains("broken", found[1].Error);
        Assert.Null(found[2].Error);
        Assert.Equal(["ORA-01187"], failed); // for the log: the finding is all the user sees (review WP-43, 8)
    }

    [Fact]
    public async Task A_lost_connection_ends_the_check_instead_of_asking_every_table()
    {
        var sequences = KeySequences.Of("SHOP", new([new("SEQ_A", 21, 1, 20, false)], [new("A", "ID", true, null, false, false, "SEQ_A.NEXTVAL")], []));
        Answers(_ => throw new DatabaseException("gone", "ORA-03113") { IsConnectionLost = true });

        await Assert.ThrowsAsync<DatabaseException>(() => QualityReads.HighestKeysAsync(_data, "SHOP", sequences, null, Ct));
        await _data.Received(1).ReadSqlAsync(Arg.Any<QuerySpec>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A sequence shared by two tables has to be above both.</summary>
    [Fact]
    public async Task A_shared_sequence_is_compared_with_the_highest_of_its_columns()
    {
        var sequences = KeySequences.Of("SHOP", new([new("S", 100, 1, 20, false)],
            [new("A", "ID", true, null, false, false, "S.NEXTVAL"), new("B", "ID", true, null, false, false, "S.NEXTVAL")], []));
        Answers(_ => Page([Number("PLACE"), Number("HIGHEST")], [0m, 5m], [1m, 300m]));

        var found = Assert.Single(await QualityReads.HighestKeysAsync(_data, "SHOP", sequences, null, Ct));

        Assert.Equal(("B", 300m, 301m), (found.HighestIn!.Key.Table, found.Highest, found.StartWith));
    }

    /// <summary>
    /// Review WP-43, 2: a row added between the two reads raises only the highest key. The sequence is read once more before it counts as behind.
    /// </summary>
    [Fact]
    public async Task A_sequence_that_moved_on_while_its_keys_were_read_is_not_behind()
    {
        var last = 100m;
        var reader = FakeDatabase.Reader();
        IReadOnlyList<SequenceInfo> Now() => [new("SEQ_A", last, 1, 0, false), new("SEQ_B", 5, 1, 0, false)];
        reader.GetSequenceNumbersAsync("SHOP", Arg.Any<CancellationToken>()).Returns(_ => Now());
        reader.GetSequencesAsync("SHOP", Arg.Any<CancellationToken>()).Returns(_ => new SequenceFacts(
            Now(),
            [new("A", "ID", true, null, false, false, "SEQ_A.NEXTVAL"), new("B", "ID", true, null, false, false, "SEQ_B.NEXTVAL")], []));
        Answers(query =>
        {
            last = 151; // rows were added meanwhile
            return Page([Number("PLACE"), Number("HIGHEST")], query.Sql.Contains("\"A\"", StringComparison.Ordinal) ? [[0m, 150m], [1m, 500m]] : [[0m, 500m]]);
        });
        var connection = FakeDatabase.Connection(reader);
        connection.Data.Returns(_data);
        var secrets = new InMemorySecretStore();
        var profile = Connections.TestProfiles.HostPort();
        secrets.SetPassword(profile.Id, "pw");
        var reads = new ReadSession(new ConnectionManager(Substitute.For<IConnectionStore>(), secrets), FakeDatabase.Connector(connection));
        reads.Attach(profile);

        var found = await QualityReads.SequencesAsync(reads, "SHOP", null, null, Ct);

        Assert.Equal([("SEQ_A", 151m, false), ("SEQ_B", 5m, true)], found.Select(f => (f.Sequence.Sequence.Name, f.Sequence.Sequence.LastNumber, f.IsBehind)));
        Assert.Equal("SEQ_B", Assert.Single(await QualityReads.SequencesAsync(reads, "SHOP", "SEQ_B", null, Ct)).Sequence.Sequence.Name);
        await reader.Received(2).GetSequencesAsync("SHOP", Arg.Any<CancellationToken>()); // the second look asks only for the numbers
        await reads.DetachAsync();
    }
}
