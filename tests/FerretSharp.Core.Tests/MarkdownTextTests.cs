namespace FerretSharp.Core.Tests;

public sealed class MarkdownTextTests
{
    /// <summary>An underscore stays inside a word and is escaped where it could start or end emphasis (review WP-107; random breaks of R34).</summary>
    [Theory]
    [InlineData("KUNDE_ID", "KUNDE_ID")]
    [InlineData("_a_", @"\_a\_")]
    [InlineData("a_ b", @"a\_ b")]
    [InlineData("a _b", @"a \_b")]
    [InlineData("a_", @"a\_")]
    [InlineData("[x](y)|*b*", @"\[x\](y)\|\*b\*")]
    [InlineData("a\nb", "a b")]
    public void A_value_in_a_table_cell_formats_nothing(string text, string cell) => Assert.Equal(cell, MarkdownText.Cell(text));
}
