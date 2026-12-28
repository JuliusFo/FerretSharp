using System.Diagnostics;
using System.Globalization;
using System.Text;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// WP-86: what an action costs on the database. The round trips Oracle counts for the session (<c>V$SESSTAT</c>, read
/// through a session of SYSTEM, so reading them is no round trip of the session measured) against the estimate of the
/// measure (<see cref="DbMeasure"/>), and how many the structure of a table takes. Round trips are what a VPN makes slow
/// (each one about 80 ms there); counted here, the tests need no slow path and no clock.
/// </summary>
public sealed class RoundTripTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private const string WideTable = "RT_WIDE";
    private const string ShortView = "RT_SHORT_VIEW";
    private const string LongView = "RT_LONG_VIEW";
    private const string LongViewEnd = "RT_LAST_COLUMN";
    private const int WideColumns = 80;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _created;

    private OracleSession? _session;
    private string _sid = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Owner => oracle.RequireProfile().Profile.EffectiveSchema;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        await CreateObjectsAsync();
        _session = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Round trips"), Ct);
        _sid = await _session.ExecuteReaderAsync("SELECT SYS_CONTEXT('USERENV', 'SID') FROM DUAL", [], async (reader, ct) =>
        {
            await reader.ReadAsync(ct);
            return reader.GetString(0);
        }, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }
    }

    /// <summary>
    /// Rows of 4000 bytes (the execute brings 20; 30 take a fetch more), a few thousand narrow ones, and many rows with a
    /// large fetch size as the export reads them (<see cref="OracleReading.FetchManyRows"/>). The estimate is no count:
    /// within a fifth (seen: 35 counted, 39 estimated for a wide table).
    /// </summary>
    [Theory]
    [InlineData(1, 4000, false)]
    [InlineData(30, 4000, false)]
    [InlineData(200, 4000, false)]
    [InlineData(5000, 400, false)]
    [InlineData(5000, 4000, true)]
    public async Task The_estimated_round_trips_are_near_those_oracle_counts(int rows, int rowBytes, bool manyRows)
    {
        var sql = $"SELECT CAST(RPAD('x', 100, 'x') AS VARCHAR2({rowBytes})) FROM DUAL CONNECT BY LEVEL <= :n";

        var (use, counted) = await MeasureAsync(DbAction.Rows, () => _session!.ExecuteReaderAsync(sql, [new QueryParameter("n", rows)], async (reader, ct) =>
        {
            if (manyRows)
            {
                OracleReading.FetchManyRows(reader);
            }

            while (await reader.ReadAsync(ct))
            {
            }

            return true;
        }, Ct));

        Assert.Equal((1, rows), (use.Statements, use.Rows));
        Assert.InRange(use.RoundTrips, counted - Math.Max(1, counted / 5), counted + Math.Max(1, counted / 5));
    }

    /// <summary>A grid block of a wide table: 35 round trips with the default fetch size (WP-86), now the execute and one fetch.</summary>
    [Fact]
    public async Task A_block_of_500_rows_of_a_wide_table_takes_two_round_trips()
    {
        var table = await new OracleSchemaReader(_session!).GetDetailsAsync(new TableSummary(Owner, WideTable, TableKind.Table), Ct);
        var data = new OracleDataAccess(_session!);

        var (use, counted) = await MeasureAsync(DbAction.Rows,
            () => data.ReadPageAsync(table, RowFilter.None, [], new PageSpec(0, 500), Ct));

        Assert.Equal((500L, 2, 2), (use.Rows, use.RoundTrips, counted));
    }

    /// <summary>The history of a row reads whole rows too: 200 versions of the wide table took 16 round trips with the default fetch size (review 3.86.0, A9).</summary>
    [Fact]
    public async Task The_history_of_a_row_of_a_wide_table_takes_two_round_trips()
    {
        var table = await new OracleSchemaReader(_session!).GetDetailsAsync(new TableSummary(Owner, WideTable, TableKind.Table), Ct);
        var data = new OracleDataAccess(_session!);
        var from = 0L;
        for (var watch = Stopwatch.StartNew(); from == 0;)
        {
            var scn = (await data.CurrentPointAsync(exact: false, Ct)).Scn;
            try
            {
                await data.ReadRowVersionsAsync(table, new([1m]), scn, Ct);
                from = scn;
            }
            catch (DatabaseException) when (watch.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(250, Ct); // right after CREATE TABLE no point is readable yet (ORA-01466)
            }
        }

        await using (var connection = new OracleConnection(oracle.RequireConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = $"BEGIN FOR i IN 1..200 LOOP UPDATE {WideTable} SET C4 = 'v' || i WHERE ID = 1; COMMIT; END LOOP; END;";
            await command.ExecuteNonQueryAsync(Ct);
        }

        var (use, counted) = await MeasureAsync(DbAction.Rows, () => data.ReadRowVersionsAsync(table, new([1m]), from, Ct));

        Assert.InRange(use.Rows, 200, 202); // and the row as it was at the start
        Assert.Equal((2, 2), (use.RoundTrips, counted));
    }

    /// <summary>
    /// The structure of a table opened in a tab: columns, then keys and IOT flag in one statement. Before WP-86 that took four
    /// statements and, with the LONG column DATA_DEFAULT in every row, more than ten round trips for the columns of this table alone
    /// (seven to a fetch); with the fetch raised two – the execute brings no rows when a LONG is in them.
    /// </summary>
    [Fact]
    public async Task The_structure_of_a_wide_table_takes_two_statements_and_three_round_trips()
    {
        var (use, counted) = await MeasureAsync(DbAction.TableStructure, async () =>
        {
            var details = await new OracleSchemaReader(_session!).GetDetailsAsync(new TableSummary(Owner, WideTable, TableKind.Table), Ct);
            Assert.Equal(WideColumns, details.Columns.Count);
            Assert.Equal(["ID"], details.PrimaryKey);
            Assert.Equal([(IReadOnlyList<string>)["C2", "C3"]], details.UniqueKeys);
            return details;
        });

        Assert.Equal((2, 3, 3), (use.Statements, use.RoundTrips, counted));
    }

    /// <summary>
    /// A view's text comes with the keys (<c>TEXT_VC</c>, up to 4000 bytes); only a longer one costs a statement of its own –
    /// and still arrives whole.
    /// </summary>
    [Theory]
    [InlineData(ShortView, 2, 3)]
    [InlineData(LongView, 3, 5)]
    public async Task A_view_s_text_takes_a_statement_of_its_own_only_when_it_is_longer_than_4000_bytes(string view, int statements, int roundTrips)
    {
        var (use, counted) = await MeasureAsync(DbAction.TableStructure, async () =>
        {
            var details = await new OracleSchemaReader(_session!).GetDetailsAsync(new TableSummary(Owner, view, TableKind.View), Ct);
            Assert.StartsWith("SELECT", details.Definition);
            Assert.EndsWith(view == LongView ? LongViewEnd + " FROM DUAL" : "FROM DUAL", details.Definition);
            Assert.False(details.DefinitionTruncated);
            return details;
        });

        Assert.Equal((statements, roundTrips, roundTrips), (use.Statements, use.RoundTrips, counted));
    }

    /// <summary>Runs <paramref name="action"/> in a measure; the round trips Oracle counted for the session meanwhile.</summary>
    private async Task<(DbUse Use, int Counted)> MeasureAsync<T>(DbAction kind, Func<Task<T>> action)
    {
        var before = await RoundTripsAsync();
        DbUse use;
        using (var measure = DbMeasure.Begin(kind))
        {
            await action();
            use = measure.Use;
        }

        return (use, (int)(await RoundTripsAsync() - before));
    }

    private async Task<long> RoundTripsAsync()
    {
        await using var connection = new OracleConnection(System());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.BindByName = true;
        command.CommandText = """
            SELECT s.value FROM v$sesstat s JOIN v$statname n ON n.statistic# = s.statistic#
             WHERE s.sid = :sid AND n.name = 'SQL*Net roundtrips to/from client'
            """;
        command.Parameters.Add("sid", _sid);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private string System() => new OracleConnectionStringBuilder(oracle.RequireConnectionString()) { UserID = "system" }.ConnectionString;

    private async Task CreateObjectsAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            if (_created)
            {
                return;
            }

            var columns = string.Join(", ", Enumerable.Range(2, WideColumns - 1).Select(i => $"C{i} VARCHAR2(30) DEFAULT 'x{i}'"));
            var longView = new StringBuilder("SELECT ");
            for (var i = 1; longView.Length < 5000; i++)
            {
                longView.Append(CultureInfo.InvariantCulture, $"'{i}' AS RT_COLUMN_{i}, ");
            }

            longView.Append($"'end' AS {LongViewEnd} FROM DUAL");
            await using var connection = new OracleConnection(oracle.RequireConnectionString());
            await connection.OpenAsync(Ct);
            foreach (var sql in new[]
                     {
                         $"CREATE TABLE {WideTable} (ID NUMBER CONSTRAINT PK_{WideTable} PRIMARY KEY, {columns}, CONSTRAINT UK_{WideTable} UNIQUE (C2, C3))",
                         $"INSERT INTO {WideTable} (ID, C2) SELECT LEVEL, TO_CHAR(LEVEL) FROM DUAL CONNECT BY LEVEL <= 600",
                         $"CREATE OR REPLACE VIEW {ShortView} AS SELECT 1 AS ONE FROM DUAL",
                         $"CREATE OR REPLACE VIEW {LongView} AS {longView}",
                     })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                try
                {
                    await command.ExecuteNonQueryAsync(Ct);
                }
                catch (OracleException ex) when (ex.Number is 955 or 1)
                {
                    // table and rows are there from an earlier run against the same container
                }
            }

            _created = true;
        }
        finally
        {
            Gate.Release();
        }
    }
}
