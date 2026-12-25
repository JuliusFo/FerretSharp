using FerretSharp.Core.Query;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// A filter row means what the grid reads (deep review 3.83.0 read path, A12): a jump, link, preset or agent brings values the typed
/// text cannot say.
/// </summary>
public sealed class FilterRowTests
{
    [Theory]
    [InlineData(FilterOperator.Equals, "AB ")]
    [InlineData(FilterOperator.In, "AB ", "C")]
    [InlineData(FilterOperator.In, "A;B")]
    [InlineData(FilterOperator.Between, " A", "B ")]
    public void The_values_it_was_made_of_hold_until_the_user_changes_it(FilterOperator op, params string[] values)
    {
        var row = FilterRow.From(FilterCondition.Of("CODE", op, values));
        Assert.Equal(values, row.ToCondition().Values);

        row.Value += "x";
        Assert.All(row.ToCondition().Values, v => Assert.Equal(v.Trim(), v));
        Assert.DoesNotContain(row.ToCondition().Values, v => v.Contains(';', StringComparison.Ordinal) && op == FilterOperator.In);
    }

    [Fact]
    public void Another_operator_reads_the_text_again()
    {
        var row = FilterRow.From(FilterCondition.Of("CODE", FilterOperator.Equals, "A;B"));
        row.Op = FilterOperator.In;
        Assert.Equal(["A", "B"], row.ToCondition().Values);
    }

    /// <summary>
    /// A member stored as a blank picked in the list (deep review 3.84.0 clr-model, MD7): trimmed like typed text it was no value.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, " ")]
    [InlineData(FilterOperator.In, " ", "X")]
    public void A_picked_blank_is_a_value(FilterOperator op, params string[] values)
    {
        var row = new FilterRow { Column = "GESPERRT", Op = op };
        row.Pick(values);
        Assert.Equal(values, row.ToCondition().Values);

        row.Pick([]);
        Assert.All(row.ToCondition().Values, Assert.Empty);
    }

    /// <summary>
    /// Code review of R21, 5: "= false", stored as a blank, was no value any more once the operator was "≠" or "in". Several
    /// values stay text for an operator that takes one.
    /// </summary>
    [Theory]
    [InlineData(FilterOperator.Equals, FilterOperator.NotEquals, " ", " ")]
    [InlineData(FilterOperator.Equals, FilterOperator.In, " ", " ")]
    [InlineData(FilterOperator.In, FilterOperator.Equals, " ", " ")]
    [InlineData(FilterOperator.In, FilterOperator.Equals, " |X", "; X")]
    [InlineData(FilterOperator.Equals, FilterOperator.Contains, "AB ", "AB")]
    public void A_picked_value_stays_the_same_for_an_operator_that_takes_it(FilterOperator from, FilterOperator to, string picked, string expected)
    {
        var row = new FilterRow { Column = "GESPERRT", Op = from };
        row.Pick(picked.Split('|'));

        row.Op = to;

        Assert.Equal([expected], row.ToCondition().Values);
    }

    /// <summary>A missing upper bound stays missing – the row says so – and is not the lower one again (C9).</summary>
    [Fact]
    public void Between_without_an_upper_bound_is_refused()
    {
        var row = new FilterRow { Column = "ID", Op = FilterOperator.Between, Value = "1" };
        Assert.Equal(["1", ""], row.ToCondition().Values);
    }
}
