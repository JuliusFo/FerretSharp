using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>Names against <c>*</c> patterns: the report's exceptions and the columns hidden from agents (review 3.75.0, B4).</summary>
public sealed class NamePatternTests
{
    [Theory]
    [InlineData("AUD_*", "AUD_AUFTRAG", true)]
    [InlineData("AUD_*", "aud_auftrag", true)]
    [InlineData("AUD_*", "AUDIT", false)]
    [InlineData("*_BAK", "KUNDE_BAK", true)]
    [InlineData("*_BAK", "KUNDE_BAK2", false)]
    [InlineData("A*B*C", "AxxBxxC", true)]
    [InlineData("A*B*C", "AxxCxxB", false)]
    [InlineData("*", "ANY", true)]
    [InlineData("KUNDE", "KUNDEN", false)]
    public void Patterns_match_with_a_star_ignoring_case(string pattern, string name, bool fits) =>
        Assert.Equal(fits, NamePattern.Fits(pattern, name));
}
