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
}
