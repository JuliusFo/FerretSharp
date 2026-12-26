using System.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.ServerLoad;

namespace FerretSharp.Core.Tests.Oracle;

public sealed class OracleServerLoadReaderTests
{
    /// <summary>
    /// Review 3.70.0, A18: the statement info of the server load read with an IN list of every length – up to 100 statements
    /// of their own in the shared pool of the database being watched. The list is filled up to a few fixed sizes.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 10)]
    [InlineData(37, 50)]
    [InlineData(ServerLoadMonitor.InfoBatch, 100)]
    public void Statement_info_is_read_with_an_in_list_of_a_fixed_size(int ids, int size)
    {
        var sqlIds = Enumerable.Range(0, ids).Select(i => $"sql{i}").ToList();

        var (sql, parameters) = OracleServerLoadReader.InfoLookup(sqlIds);

        Assert.Equal(size, parameters.Count);
        Assert.Contains($":id{size - 1})", sql, StringComparison.Ordinal);
        Assert.Equal(sqlIds, parameters.Select(p => (string)p.Value!).Distinct());
    }

    /// <summary>
    /// Review 3.84.0 app statements, AS7: a counter below zero reads as about 1.8E19 and threw an overflow – one such cursor ended
    /// the looks. The statement comes without figures: with 0, or left out, it would count as loaded again (code review of R27, 7).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_statement_with_a_figure_beyond_a_long_comes_without_figures(bool beyond)
    {
        using var table = new DataTable();
        table.Columns.Add("sql_id", typeof(string));
        for (var i = 1; i <= 12; i++)
        {
            table.Columns.Add($"n{i}", typeof(decimal)); // plan hash, container, ten figures
        }

        table.Rows.Add(["abc", 4711m, 3m, .. Enumerable.Range(1, 9).Select(i => (object)(decimal)i), beyond ? 18_446_744_073_709_551_615m : DBNull.Value]);
        using var reader = table.CreateDataReader();
        reader.Read();

        Assert.Equal(new StatementCounters("abc", 4711, 3, beyond ? null : new StatementFigures(1, 2, 3, 4, 5, 6, 7, 8, 9, 0)), OracleServerLoadReader.ReadCounters(reader));
    }
}
