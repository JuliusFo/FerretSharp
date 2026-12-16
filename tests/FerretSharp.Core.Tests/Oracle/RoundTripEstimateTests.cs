using FerretSharp.Core.Oracle;

namespace FerretSharp.Core.Tests.Oracle;

public sealed class RoundTripEstimateTests
{
    private const long DefaultFetch = 262_144;

    /// <summary>
    /// WP-86: cases measured against <c>V$MYSTAT</c> (Oracle 23 Free, ODP.NET managed 23.26, each on a fresh connection), all
    /// where the estimate is exact. Rows of 4000 bytes: 20 come with the execute, 30 take a fetch more; a grid block of 500
    /// rows of a table with 73 columns (18 817 bytes) raised to one fetch two (35 with the default fetch size). With a LONG
    /// column (DATA_DEFAULT of the columns) the execute brings none: the columns of a view with none or six take two, the 73
    /// of a table with the fetch raised two (eleven with the default size, estimated twelve).
    /// </summary>
    [Theory]
    [InlineData(1, 4000, DefaultFetch, DefaultFetch, false, 1)]
    [InlineData(20, 4000, DefaultFetch, DefaultFetch, false, 1)]
    [InlineData(30, 4000, DefaultFetch, DefaultFetch, false, 2)]
    [InlineData(66, 4000, DefaultFetch, DefaultFetch, false, 2)]
    [InlineData(100, 4000, DefaultFetch, DefaultFetch, false, 3)]
    [InlineData(131, 4000, DefaultFetch, DefaultFetch, false, 3)]
    [InlineData(200, 4000, DefaultFetch, DefaultFetch, false, 4)]
    [InlineData(1000, 4000, DefaultFetch, 20_000_000, false, 2)]
    [InlineData(1000, 4000, DefaultFetch, 1_200_000, false, 5)]
    [InlineData(50, 400, DefaultFetch, DefaultFetch, false, 2)]
    [InlineData(656, 400, DefaultFetch, DefaultFetch, false, 2)]
    [InlineData(700, 400, DefaultFetch, DefaultFetch, false, 3)]
    [InlineData(5000, 400, DefaultFetch, DefaultFetch, false, 9)]
    [InlineData(0, 37_279, DefaultFetch, DefaultFetch, true, 2)]
    [InlineData(1, 37_279, DefaultFetch, 37_279_000, true, 2)]
    [InlineData(6, 37_279, DefaultFetch, DefaultFetch, true, 2)]
    [InlineData(73, 32_895, DefaultFetch, 16_777_216, true, 2)]
    [InlineData(500, 18_817, DefaultFetch, 9_427_317, false, 2)]
    public void The_estimate_gives_the_round_trips_measured_on_oracle(long rows, long rowSize, long firstFetchSize, long fetchSize, bool longColumn, int roundTrips) =>
        Assert.Equal(roundTrips, RoundTripEstimate.Of(rows, rowSize, firstFetchSize, fetchSize, longColumn));
}
