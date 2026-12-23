using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

public class FilterRulesTests
{
    /// <summary>
    /// The filter bar's select shows what the row holds: its own operator stays in the list even where the column's type
    /// does not take it – a row repaired from a workspace edited by hand comes as "=" on a CLOB (code review WP-113).
    /// </summary>
    [Fact]
    public void The_offered_operators_keep_the_rows_own()
    {
        Assert.Equal(
            [FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.IsNull, FilterOperator.IsNotNull, FilterOperator.Equals],
            FilterRules.Offered(ColumnCategory.Clob, members: false, FilterOperator.Equals));
        Assert.Equal(FilterRules.OperatorsFor(ColumnCategory.Clob), FilterRules.Offered(ColumnCategory.Clob, members: false, current: null));
        Assert.Equal(
            [FilterOperator.Equals, FilterOperator.NotEquals, FilterOperator.In, FilterOperator.IsNull, FilterOperator.IsNotNull, FilterOperator.Gt],
            FilterRules.Offered(ColumnCategory.Number, members: true, FilterOperator.Gt)); // an enum column: members only, plus the row's
    }

    [Theory]
    [InlineData("1234.5", 1234.5)]
    [InlineData("1234,5", 1234.5)]
    [InlineData("1.234,5", 1234.5)]
    [InlineData("-0.25", -0.25)]
    [InlineData(" 42 ", 42)]
    public void Parses_numbers_in_german_and_invariant_notation(string text, double expected)
    {
        Assert.True(ValueInput.TryParseNumber(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    private static ColumnInfo Number(int? precision, int? scale) => new("ID", "NUMBER", null, false, precision, scale, true, false, null, 1);

    /// <summary>
    /// In a column of whole numbers dots between groups of three are thousands separators, as the grid shows them: an ID
    /// marked as text in a cell and pasted into the filter (feedback 2026-12-10).
    /// </summary>
    [Theory]
    [InlineData("324.322", 324322)]
    [InlineData("1.000", 1000)] // before 1: the grid shows 1000 that way (code review K2)
    [InlineData(" 1.234.567 ", 1234567)]
    [InlineData("-1.000", -1000)]
    [InlineData("1234", 1234)]
    [InlineData("1.234,0", 1234)]
    public void A_column_of_whole_numbers_reads_thousands_separators(string text, long expected)
    {
        Assert.True(ValueInput.TryParseNumberFor(Number(10, 0), text, out var value));
        Assert.Equal(expected, value);
    }

    /// <summary>Not groups of three, or a column that holds fractions: the dot stays a decimal point, as before.</summary>
    [Theory]
    [InlineData(10, 0, "1.5", 1.5)]
    [InlineData(10, 0, "1.2345", 1.2345)]
    [InlineData(10, 0, "1234.567", 1234.567)]
    [InlineData(10, 2, "324.322", 324.322)]
    [InlineData(null, null, "324.322", 324.322)]
    public void Elsewhere_a_dot_stays_a_decimal_point(int? precision, int? scale, string text, double expected)
    {
        Assert.True(ValueInput.TryParseNumberFor(Number(precision, scale), text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    /// <summary>A workspace edited by hand brings more values than the operator takes: refused, not cut to the first (C9).</summary>
    [Fact]
    public void Values_the_operator_does_not_take_are_refused() =>
        Assert.NotNull(FilterRules.Validate(Number(10, 0), FilterCondition.Of("ID", FilterOperator.Equals, "1", "2")));

    [Fact]
    public void Validation_takes_thousands_separators_in_a_column_of_whole_numbers()
    {
        Assert.Null(FilterRules.Validate(Number(10, 0), FilterCondition.Of("ID", FilterOperator.Equals, "1.234.567")));
    }

    [Theory]
    [InlineData("1.10.2026", 2026, 10, 1, 0, 0, true)]
    [InlineData("01.10.2026 14:30", 2026, 10, 1, 14, 30, false)]
    [InlineData("2026-10-01", 2026, 10, 1, 0, 0, true)]
    [InlineData("2026-10-01T08:15:00", 2026, 10, 1, 8, 15, false)]
    [InlineData("01.10.2026 14:30:00,0", 2026, 10, 1, 14, 30, false)]
    public void Parses_dates_and_detects_date_only(string text, int y, int m, int d, int h, int min, bool dateOnly)
    {
        Assert.True(ValueInput.TryParseDate(text, out var value, out var isDateOnly));
        Assert.Equal(new DateTime(y, m, d, h, min, 0), value);
        Assert.Equal(dateOnly, isDateOnly);
    }

    [Fact]
    public void Operators_depend_on_the_column_category()
    {
        Assert.Contains(FilterOperator.Contains, FilterRules.OperatorsFor(ColumnCategory.Text));
        Assert.DoesNotContain(FilterOperator.Contains, FilterRules.OperatorsFor(ColumnCategory.Number));
        Assert.DoesNotContain(FilterOperator.Contains, FilterRules.OperatorsFor(ColumnCategory.Date));
        Assert.Equal([FilterOperator.IsNull, FilterOperator.IsNotNull], FilterRules.OperatorsFor(ColumnCategory.Blob));
        Assert.Equal(FilterOperator.Contains, FilterRules.OperatorsFor(ColumnCategory.Text)[0]);
    }

    [Theory]
    [InlineData("VARCHAR2", ColumnCategory.Text)]
    [InlineData("NUMBER", ColumnCategory.Number)]
    [InlineData("TIMESTAMP(6)", ColumnCategory.Timestamp)]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", ColumnCategory.TimestampWithTimeZone)]
    [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", ColumnCategory.TimestampWithTimeZone)]
    [InlineData("INTERVAL DAY(2) TO SECOND(6)", ColumnCategory.Interval)]
    [InlineData("NCLOB", ColumnCategory.Clob)]
    [InlineData("LONG RAW", ColumnCategory.Long)]
    [InlineData("XMLTYPE", ColumnCategory.Unsupported)]
    [InlineData("SDO_GEOMETRY", ColumnCategory.Unsupported)]
    public void Categorizes_oracle_types(string dataType, ColumnCategory expected)
    {
        Assert.Equal(expected, ColumnCategories.Of(dataType));
    }

    /// <summary>
    /// Review of WP-85: the offset expression backtracks quadratically; a filter value of 32 000 blanks from a link took half
    /// a second per check. Long texts are no date at once.
    /// </summary>
    [Fact]
    public void A_long_value_on_a_time_with_time_zone_is_refused_at_once()
    {
        var column = new ColumnInfo("BEGINN", "TIMESTAMP(6) WITH TIME ZONE", null, false, null, 6, true, false, null, 1);
        Assert.True(ValueInput.TryParseFilterDate(column, "   2026-03-15 23:30 +05:00" + new string(' ', 100), out _)); // blanks around it count not
        var long_ = "a" + new string(' ', 100_000) + "b"; // without the limit about 5 s
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.False(ValueInput.TryParseFilterDate(column, long_, out _));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1_000);
    }
}
