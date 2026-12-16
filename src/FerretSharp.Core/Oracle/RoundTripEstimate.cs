namespace FerretSharp.Core.Oracle;

/// <summary>
/// Round trips of a query, estimated from what ODP.NET tells about its reader (WP-86, ADR 0069): it counts none itself, and
/// asking the server (<c>V$MYSTAT</c>) costs a round trip and a grant. Measured against <c>V$MYSTAT</c> with Oracle 23 and
/// ODP.NET managed 23.26 (<c>RoundTripTests</c> in the integration tests): the execute brings the first rows –
/// half of what one fetch holds, at most 20 – and every further fetch as many rows as fit into <c>FetchSize</c> at
/// <c>RowSize</c> bytes each. A LONG column counts with its whole fetch size (32 767 characters) in <c>RowSize</c>: the
/// columns of a table then came seven to a round trip – and with it the execute brings no rows at all. An estimate: Oracle fills a fetch by the bytes the rows really take,
/// not by <c>RowSize</c> – 500 rows of a table with 73 columns took 35 round trips, estimated 39; a block that fits into one
/// fetch (<see cref="OracleReading.FetchRows"/>) comes out exact.
/// </summary>
internal static class RoundTripEstimate
{
    /// <summary>Most rows the execute brings along (measured: 20 of 30 rows of 4 000 bytes came with it).</summary>
    private const int FirstRowsLimit = 20;

    /// <param name="rows">Rows read.</param>
    /// <param name="rowSize">The reader's <c>RowSize</c>: the most bytes a row can take.</param>
    /// <param name="firstFetchSize">The reader's <c>FetchSize</c> at the execute.</param>
    /// <param name="fetchSize">Its <c>FetchSize</c> for the further fetches (larger after <see cref="OracleReading.FetchManyRows"/>).</param>
    /// <param name="longColumn">
    /// A LONG column in the row: the execute brings no rows then, even none of an empty result costs a fetch (measured: the
    /// columns of a view with one column took two round trips, the keys of the same view one).
    /// </param>
    public static int Of(long rows, long rowSize, long firstFetchSize, long fetchSize, bool longColumn = false)
    {
        var first = longColumn ? 0 : Math.Min(FirstRowsLimit, Math.Max(1, RowsPerFetch(firstFetchSize, rowSize) / 2));
        var perFetch = RowsPerFetch(fetchSize, rowSize);
        // Without rows from the execute, a fetch follows also when there are none (it brings the end).
        var fetches = longColumn ? (rows / perFetch) + 1 : (Math.Max(0, rows - first) + perFetch - 1) / perFetch;
        return (int)Math.Min(int.MaxValue, 1 + fetches);
    }

    private static long RowsPerFetch(long fetchSize, long rowSize) => Math.Max(1, fetchSize / Math.Max(1, rowSize));
}
