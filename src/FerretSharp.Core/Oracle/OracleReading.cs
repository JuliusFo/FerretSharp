using System.Data.Common;
using System.Globalization;
using FerretSharp.Core.Query;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Core.Oracle;

/// <summary>
/// Reading result rows of the data dictionary and the plan views: typed getters for nullable columns (Oracle returns
/// numbers as decimal or <c>OracleDecimal</c>-backed values, hence the conversions) and a query read into a list.
/// </summary>
internal static class OracleReading
{
    /// <summary>The cap for <see cref="FetchManyRows"/>.</summary>
    private const long MaxFetchBytes = 16 * 1024 * 1024;

    public static string? Text(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static long? Long(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    public static int? Int(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    public static DateTime? Date(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDateTime(ordinal);

    /// <summary>
    /// Thousands of rows: fetch them in a few round trips, not in the default 128 KB portions (slow over a VPN). Capped,
    /// because a LONG column counts with its full fetch size (InitialLONGFetchSize) in the row size: about 32 KB a row
    /// for the columns with DATA_DEFAULT, which would make 5000 rows a 160 MB buffer.
    /// </summary>
    public static void FetchManyRows(DbDataReader reader) => FetchRows(reader, 5000);

    /// <summary>
    /// Fetch about <paramref name="rows"/> rows in one round trip, within the same cap as <see cref="FetchManyRows"/>. With a
    /// LONG column in the row, the default 256 KB hold seven rows: the 71 columns of a table took eleven round trips (WP-86).
    /// </summary>
    /// <remarks>
    /// Set after the execute, which brought the first rows already: <c>OracleCommand.RowsToFetchPerRoundTrip</c> would save that
    /// one more round trip, but once set on a command it changed how every later reader of the connection fetched (measured
    /// with ODP.NET managed 23.26) – the estimate of the measure would no longer hold.
    /// </remarks>
    public static void FetchRows(DbDataReader reader, int rows)
    {
        if (OracleOf(reader) is { RowSize: > 0 } oracle)
        {
            oracle.FetchSize = Math.Max(oracle.FetchSize, Math.Min(oracle.RowSize * rows, MaxFetchBytes));
        }
    }

    /// <summary>ODP.NET's reader under the one a session hands on (<see cref="CountingReader"/>), for Oracle's own getters.</summary>
    public static OracleDataReader Oracle(DbDataReader reader) =>
        OracleOf(reader) ?? throw new ArgumentException("Not a reader of an Oracle session.", nameof(reader));

    private static OracleDataReader? OracleOf(DbDataReader reader) => reader switch
    {
        CountingReader counting => counting.Oracle,
        OracleDataReader oracle => oracle,
        _ => null,
    };

    /// <summary>All rows of a query, each mapped by <paramref name="map"/>.</summary>
    /// <param name="many">Thousands of rows expected (a whole schema): see <see cref="FetchManyRows"/>.</param>
    public static Task<List<T>> ReadListAsync<T>(
        this OracleSession session, string sql, IReadOnlyList<QueryParameter> parameters, Func<DbDataReader, T> map,
        CancellationToken cancellationToken, bool many = false) =>
        session.ExecuteReaderAsync(sql, parameters, async (reader, ct) =>
        {
            if (many)
            {
                FetchManyRows(reader);
            }

            var result = new List<T>();
            while (await reader.ReadAsync(ct))
            {
                result.Add(map(reader));
            }

            return result;
        }, cancellationToken);
}
