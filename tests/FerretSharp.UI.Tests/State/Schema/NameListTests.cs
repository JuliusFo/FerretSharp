using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class NameListTests
{
    /// <summary>Deep review 3.84.0 relations, A28: the tooltip of a central table's hundreds of references covered the screen.</summary>
    [Theory]
    [InlineData(20, "")]
    [InlineData(21, ", … und 1 weitere")]
    public void A_long_list_names_the_first_ones_and_counts_the_rest(int count, string end) =>
        Assert.Equal(string.Join(", ", Enumerable.Range(1, 20)) + end, NameList.Of(Enumerable.Range(1, count).Select(i => $"{i}")));
}
