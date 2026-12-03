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
        Assert.Equal(hidden, AgentHiddenColumns.Parse(pattern).Hides(Kunden, column));

    [Fact]
    public void Lines_semicolons_and_commas_separate_patterns_and_wrong_ones_are_named()
    {
        const string text = "*.EMAIL\r\n\r\nKUNDEN.IBAN; A.B.C.D, .X";

        Assert.Equal(2, AgentHiddenColumns.Parse(text).Count);
        Assert.Equal(["A.B.C.D", ".X"], AgentHiddenColumns.Invalid(text));
        Assert.Same(AgentHiddenColumns.None, AgentHiddenColumns.Parse("  \n "));
    }

    [Fact]
    public void Both_lists_together_keep_every_pattern_once()
    {
        Assert.Equal(["*.EMAIL", "KUNDEN.IBAN"], AgentHiddenColumns.Union("*.EMAIL", "*.email\nKUNDEN.IBAN")!.Split(Environment.NewLine));
        Assert.Null(AgentHiddenColumns.Union(null, " "));
    }

    [Theory]
    [InlineData("SELECT id FROM kunden", null)]
    [InlineData("SELECT k.email FROM kunden k", "email")]
    [InlineData("SELECT x FROM t WHERE c = 'mail to EMAIL'", "EMAIL")] // inside a literal: DBMS_XMLGEN and the like
    [InlineData("SELECT \"E-Mail\" FROM t", "E-Mail")]
    [InlineData("SELECT 1 FROM t -- EMAIL", null)] // comments run nothing
    public void A_free_query_is_checked_by_every_name_in_it(string sql, string? expected) =>
        Assert.Equal(expected, AgentHiddenColumns.Parse("*.EMAIL\nE-Mail").FirstNameIn(sql));
}
