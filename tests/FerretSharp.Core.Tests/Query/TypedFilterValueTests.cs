using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

/// <summary>
/// A typed filter value means exactly what stands there, or is refused with a reason (deep review 3.83.0 read path, A10, A11, A17,
/// A20, A21): never rounded, cut off or read as something else.
/// </summary>
public class TypedFilterValueTests
{
    private static ColumnInfo Col(string type, int? precision = null, int? scale = null) => new("C", type, 30, true, precision, scale, true, false, null, 1);

    private static TableDetails Table(ColumnInfo column) => new(new TableSummary("APP", "T", TableKind.Table), [column], [], [], false);

    private static object? BoundOf(ColumnInfo column, string text) =>
        QueryBuilder.BuildCount(Table(column), [FilterCondition.Of("C", FilterOperator.Equals, text)]).Parameters.Single().Value;

    /// <summary>The digits of every script match <c>\d</c>, <c>int.Parse</c> takes only ours: it threw, and the tab stayed broken.</summary>
    [Fact]
    public void Foreign_digits_in_an_offset_are_refused() =>
        Assert.Contains("kein Datum", FilterRules.Validate(Col("TIMESTAMP(6) WITH TIME ZONE", scale: 6),
            FilterCondition.Of("C", FilterOperator.Equals, "2026-10-08T12:00+\u0660\u0662:00")), StringComparison.Ordinal);

    [Theory]
    [InlineData("0,3333333333333333333333333333333333333333", "0.3333333333333333333333333333333333333333")] // 1/3 as the grid shows it
    [InlineData("0,00000000000000000000000000001", "0.00000000000000000000000000001")] // was 0
    [InlineData("-12345678901234567890123456789012345678", "-12345678901234567890123456789012345678")]
    [InlineData("-33,33333333333333333333333333333333333333", "-33.33333333333333333333333333333333333333")] // 40 digits, negative
    public void A_number_decimal_would_round_is_bound_with_every_digit(string text, string invariant)
    {
        var bound = BoundOf(Col("NUMBER"), text);
        Assert.Equal(new BigNumber(invariant), bound);
        Assert.Equal(invariant, OracleParameters.ToOracle((BigNumber)bound!).ToString().Replace(',', '.'));
    }

    [Theory]
    [InlineData("1,50000000000000000000000000000000000000000000", 1.5)] // zeros at the end say nothing
    [InlineData("1234,5-", -1234.5)]
    [InlineData(",5", 0.5)]
    [InlineData("+7", 7)]
    [InlineData("0", 0)]
    public void Other_notations_are_decimals(string text, double expected) => Assert.Equal((decimal)expected, BoundOf(Col("NUMBER"), text));

    [Theory]
    [InlineData("12.34,5")] // was 1234.5
    [InlineData("1.50,0")]
    [InlineData("1,2,3")]
    [InlineData("1.2.3")]
    [InlineData("--1")]
    [InlineData("1E5")]
    [InlineData(",")]
    [InlineData("\u0661")]
    public void Anything_else_is_no_number(string text) =>
        Assert.Contains("keine Zahl", FilterRules.Validate(Col("NUMBER"), FilterCondition.Of("C", FilterOperator.Equals, text)), StringComparison.Ordinal);

    [Fact]
    public void More_digits_than_a_NUMBER_has_are_refused()
    {
        foreach (var text in new[] { new string('7', 41), "7," + new string('7', 40), "1" + new string('0', 130) })
        {
            Assert.Contains("mehr als 40 Stellen", FilterRules.Validate(Col("NUMBER"), FilterCondition.Of("C", FilterOperator.Equals, text)), StringComparison.Ordinal);
        }
    }

    /// <summary>In a cell a long number is refused: the grid writes <c>decimal</c> – it wrote the rounded one.</summary>
    [Fact]
    public void A_cell_refuses_a_number_it_would_round()
    {
        var typed = OracleTypeMapper.Parse(Col("NUMBER"), "0,3333333333333333333333333333333333333333");
        Assert.Contains("28 Stellen", typed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_negative_scale_reads_what_the_grid_shows()
    {
        var thousands = Col("NUMBER", 10, -3);
        var shown = CellFormatter.Format(thousands, 324000m)!;
        Assert.Equal("324.000", shown);
        Assert.Equal(324000m, BoundOf(thousands, shown)); // was 324
        Assert.Equal(324000m, OracleTypeMapper.Parse(thousands, shown).Value);
        Assert.False(OracleTypeMapper.Parse(thousands, "324.500").IsValid); // Oracle would round it to 325,000
    }

    [Fact]
    public void Fractions_of_a_second_are_refused_on_a_DATE_only()
    {
        const string text = "01.02.2026 10:00:00,5";
        Assert.Contains("Sekundenbruchteile", FilterRules.Validate(Col("DATE"), FilterCondition.Of("C", FilterOperator.Equals, text)), StringComparison.Ordinal);
        Assert.Null(FilterRules.Validate(Col("DATE"), FilterCondition.Of("C", FilterOperator.Equals, "01.02.2026 10:00:00,000")));
        Assert.Null(FilterRules.Validate(Col("TIMESTAMP(6)", scale: 6), FilterCondition.Of("C", FilterOperator.Equals, text)));
    }

    /// <summary>All rows together: each value is a bind of the one statement.</summary>
    [Fact]
    public void Too_many_values_are_refused_at_the_row_that_goes_beyond()
    {
        var column = Col("NUMBER", 10, 0);
        FilterCondition List(int count) => FilterCondition.Of("C", FilterOperator.In, [.. Enumerable.Repeat("1", count)]);

        Assert.Empty(QueryBuilder.Validate(Table(column), [List(6000), List(4000)]));
        Assert.Equal([1], QueryBuilder.Validate(Table(column), [List(6000), List(4001)]).Keys);
        Assert.Empty(QueryBuilder.Validate(Table(column), [List(6000), List(4001) with { Enabled = false }]));
    }
}
