using FerretSharp.Core.Agent;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Agent;

/// <summary>The column patterns a connection hides from agents (WP-99 M2).</summary>
public sealed class AgentHiddenColumnsTests
{
    private static readonly TableSummary Kunden = new("APP", "KUNDEN", TableKind.Table, new SynonymInfo("PUBLIC", "CUSTOMERS"));

    [Theory]
    [InlineData("EMAIL", "EMAIL", true)]
    [InlineData("email", "EMAIL", true)] // case ignored
    [InlineData("*.EMAIL", "EMAIL", true)]
    [InlineData("KUNDEN.EMAIL", "EMAIL", true)]
    [InlineData("APP.KUNDEN.EMAIL", "EMAIL", true)]
    [InlineData("PUBLIC.CUSTOMERS.EMAIL", "EMAIL", true)] // reached by its synonym
    [InlineData("OTHER.KUNDEN.EMAIL", "EMAIL", false)]
    [InlineData("AUFTRAG.EMAIL", "EMAIL", false)]
    [InlineData("*PASS*", "PASSWORT_HASH", true)]
    [InlineData("\"KUNDEN\".\"IBAN\"", "IBAN", true)]
    [InlineData("E.MAIL", "EMAIL", false)] // a dot separates, it is no wildcard
    [InlineData("EMAI?", "EMAIL", false)] // only * is special
    public void A_pattern_hides_a_column_by_owner_table_and_name(string pattern, string column, bool hidden) =>
        Assert.Equal(hidden, AgentHiddenColumns.Parse(pattern).Hides(Kunden, [], column));

    /// <summary>
    /// Code review of R29: a pattern on the public synonym stopped hiding, without a word, once somebody created a private one – the table is
    /// shown by that then.
    /// </summary>
    [Theory]
    [InlineData("KUNDEN_ALLE.IBAN")]
    [InlineData("PUBLIC.KUNDEN_ALLE.IBAN")]
    [InlineData("KD.IBAN")]
    public void A_pattern_hides_a_column_by_any_synonym_of_its_table(string pattern)
    {
        var shown = Kunden with { Synonym = new SynonymInfo("APP", "KD") };

        Assert.True(AgentHiddenColumns.Parse(pattern).Hides(shown, [new SynonymInfo(SynonymInfo.PublicOwner, "KUNDEN_ALLE")], "IBAN"));
    }

    [Fact]
    public void Lines_semicolons_and_commas_separate_patterns_and_wrong_ones_are_named()
    {
        const string text = "*.EMAIL\r\n\r\nKUNDEN.IBAN; A.B.C.D, .X";

        Assert.Equal(2, AgentHiddenColumns.Parse(text).Count);
        Assert.Equal(["A.B.C.D", ".X"], AgentHiddenColumns.Invalid(text));
        Assert.Equal(["KUNDEN.IBAN\u200B", "EMAIL\u3164"], AgentHiddenColumns.Invalid("KUNDEN.IBAN\u200B\nEMAIL\u3164\nNAME")); // looks as if it hid the column
        Assert.True(AgentHiddenColumns.Parse("KUNDEN.IBAN\u200B").Hides(Kunden, [], "IBAN")); // saved before that: hides what was meant
        Assert.True(AgentHiddenColumns.Parse("KUNDEN.IBAN\u200B").Hides(Kunden, [], "IBAN\u200B")); // the column is really named so
        Assert.Same(AgentHiddenColumns.None, AgentHiddenColumns.Parse("  \n "));
    }

    [Fact]
    public void Both_lists_together_keep_every_pattern_once()
    {
        Assert.Equal(["*.EMAIL", "KUNDEN.IBAN"], AgentHiddenColumns.Union("*.EMAIL", "*.email\nKUNDEN.IBAN")!.Split(Environment.NewLine));
        Assert.Null(AgentHiddenColumns.Union(null, " "));
    }

}
