using System.Globalization;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>What only Oracle answers about the rows of a table tab (deep review 3.83.0 read path).</summary>
public sealed class ReadPathTests(OracleContainerFixture oracle) : IAsyncLifetime
{
    private OracleSession _session = null!;
    private OracleDataAccess _data = null!;
    private string _owner = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var (profile, password) = oracle.RequireProfile();
        _owner = profile.EffectiveSchema;
        _session = await OracleSession.OpenAsync(OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Read path tests"), Ct);
        _data = new OracleDataAccess(_session);
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }
    }

    private async Task<TableDetails> CreateAsync(string name, TableKind kind, params string[] statements)
    {
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(Ct);
        }

        return await new OracleSchemaReader(_session).GetDetailsAsync(new TableSummary(_owner, name, kind), Ct);
    }

    /// <summary>
    /// A16: rows alike but for a CLOB were ordered anew for every page – 20,000 rows read, 3,500 different ones, the others never.
    /// </summary>
    [Fact]
    public async Task Every_row_of_a_view_without_key_comes_once_also_if_only_a_lob_tells_them_apart()
    {
        var view = await CreateAsync("RP_V_NOTES", TableKind.View,
            "CREATE TABLE RP_NOTES (LEVEL_NO NUMBER, PAD VARCHAR2(300), NOTE CLOB)",
            "INSERT INTO RP_NOTES SELECT MOD(N, 3), PAD, TO_CLOB('M' || N) FROM (SELECT LEVEL N, RPAD('x', 300, 'x') PAD FROM dual CONNECT BY LEVEL <= 20000) ORDER BY DBMS_RANDOM.VALUE",
            "CREATE VIEW RP_V_NOTES AS SELECT * FROM RP_NOTES");
        var seen = new HashSet<string>();
        var rows = 0;
        for (var offset = 0; offset < 5000; offset += 500)
        {
            var page = await _data.ReadPageAsync(view, RowFilter.None, [new SortSpec("LEVEL_NO", true)], new PageSpec(offset, 500), Ct);
            rows += page.Rows.Count;
            seen.UnionWith(page.Rows.Select(r => ((LobValue)r.Values[2]!).Preview!));
        }

        Assert.Equal((5000, 5000), (rows, seen.Count));
    }

    /// <summary>A11: the value copied from the grid finds its row; ODP.NET's own parser fails with 40 digits.</summary>
    [Theory]
    [InlineData("1/3")]
    [InlineData("-100/3")]
    [InlineData("2/3000000")]
    [InlineData("12345678901234567890123456789012345678")]
    public async Task A_number_of_all_its_digits_is_found_by_what_the_grid_copies(string expression)
    {
        var name = "RP_N" + Math.Abs(expression.Sum(c => c * 7)).ToString(CultureInfo.InvariantCulture);
        var table = await CreateAsync(name, TableKind.Table, $"CREATE TABLE {name} (N NUMBER)", $"INSERT INTO {name} VALUES ({expression})", $"INSERT INTO {name} VALUES (0)");
        var value = (await _data.ReadPageAsync(table, RowFilter.None, [], new PageSpec(0, 10), Ct)).Rows[0].Values[0];
        Assert.IsType<BigNumber>(value);

        var shown = OracleTypeMapper.EditText(table.Columns[0], value); // as Ctrl+C gives it

        Assert.Equal(1, await _data.CountAsync(table, [FilterCondition.Of("N", FilterOperator.Equals, shown)], Ct));
        Assert.Equal(1, await _data.CountAsync(table, [FilterCondition.Of("N", FilterOperator.NotEquals, shown)], Ct));
    }

    /// <summary>A22: the fix for such times did not reach a TIMESTAMP(9) key, whose digits are read a second time.</summary>
    [Fact]
    public async Task A_date_before_Christ_in_a_key_with_nanoseconds_leaves_the_table_readable()
    {
        var table = await CreateAsync("RP_IDES", TableKind.Table,
            "CREATE TABLE RP_IDES (T TIMESTAMP(9) PRIMARY KEY)", "INSERT INTO RP_IDES VALUES (TO_TIMESTAMP('-0044-03-15', 'SYYYY-MM-DD'))",
            "INSERT INTO RP_IDES VALUES (TO_TIMESTAMP('2026-01-02 03:04:05.123456789', 'YYYY-MM-DD HH24:MI:SS.FF9'))");

        var rows = (await _data.ReadPageAsync(table, RowFilter.None, [], new PageSpec(0, 10), Ct)).Rows;

        Assert.IsType<OutOfRangeTime>(rows[0].Values[0]);
        Assert.Equal(new PreciseTimestamp(new DateTime(2026, 1, 2, 3, 4, 5), 123456789), Assert.IsType<RowKey.PrimaryKey>(rows[1].Key).Values[0]);
    }

    /// <summary>
    /// A view over an outer join and ENABLE NOVALIDATE: Oracle reports their columns as nullable, so "≠" keeps the NULLs (the review
    /// suspected otherwise, RD11).
    /// </summary>
    [Fact]
    public async Task Not_equal_keeps_NULL_where_a_NOT_NULL_does_not_hold()
    {
        var view = await CreateAsync("RP_V_OUTER", TableKind.View,
            "CREATE TABLE RP_A (ID NUMBER PRIMARY KEY)", "CREATE TABLE RP_B (ID NUMBER PRIMARY KEY, NAME VARCHAR2(10) NOT NULL)",
            "INSERT INTO RP_A SELECT LEVEL FROM dual CONNECT BY LEVEL <= 2", "INSERT INTO RP_B VALUES (1, 'X')",
            "CREATE VIEW RP_V_OUTER AS SELECT a.ID, b.NAME FROM RP_A a LEFT JOIN RP_B b ON b.ID = a.ID");
        var table = await CreateAsync("RP_NOVAL", TableKind.Table,
            "CREATE TABLE RP_NOVAL (ID NUMBER PRIMARY KEY, NAME VARCHAR2(10))", "INSERT INTO RP_NOVAL VALUES (1, NULL)",
            "ALTER TABLE RP_NOVAL MODIFY (NAME CONSTRAINT RP_NN NOT NULL ENABLE NOVALIDATE)");

        Assert.Equal(2, await _data.CountAsync(view, [FilterCondition.Of("NAME", FilterOperator.NotEquals, "A")], Ct));
        Assert.Equal(1, await _data.CountAsync(table, [FilterCondition.Of("NAME", FilterOperator.NotEquals, "A")], Ct));
    }
}
