using FerretSharp.Core.Data;

namespace FerretSharp.Core.Tests.Data;

/// <summary>Deep review 3.84.0 write path, A3: what a text box of the page makes of line breaks.</summary>
public class LineBreaksTests
{
    [Theory]
    [InlineData("a\r\nb", "a\nb", "a\r\nb")]
    [InlineData("a\r\nb\nc\rd", "a\nb\nc\nd", "a\r\nb\nc\rd")] // of all kinds, nothing changed
    [InlineData("a\r\nb", "a\nx\nb", "a\r\nx\r\nb")]
    [InlineData("a\r\nb\nc", "a\nb\nx", "a\nb\nx")] // of both kinds and edited: which was where nobody can say
    [InlineData("a\nb", "a\nb\nc", "a\nb\nc")]
    [InlineData("ab", "a\nb", "a\nb")]
    [InlineData(null, "a\nb", "a\nb")]
    [InlineData("a\r\nb", "", "")]
    public void A_text_keeps_the_line_breaks_of_the_value_it_was_typed_over(string? before, string typed, string expected) =>
        Assert.Equal(expected, LineBreaks.Keep(before, typed));
}
