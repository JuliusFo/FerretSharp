using System.Text.Json;
using Bunit;
using FerretSharp.Core.Query;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Common;

/// <summary>The switch "Formatted" of a SQL block (WP-111): what it shows, what copying takes, what it says when nothing could be formatted.</summary>
public sealed class SqlCodeTests : ComponentTest
{
    private const string Sql = "select a from t";

    private IRenderedComponent<SqlCode> RenderBlock(string? formatted, string sql = Sql)
    {
        JSInterop.SetupModule(SqlFormatting.Path).Setup<string?[]>("formatStatements", _ => true).SetResult([formatted]);
        return Render<SqlCode>(p => p.Add(c => c.Sql, sql).Add(c => c.Formattable, true));
    }

    [Fact]
    public async Task Formatted_shows_the_sql_laid_out_with_the_settings_while_copying_takes_it_as_written()
    {
        await App.Settings.UpdateAsync(s => s with { SqlFormatKeywordCase = SqlKeywordCase.Lower, SqlFormatIndent = 2 }, Ct);
        var block = RenderBlock("select\n  a\nfrom\n  t");
        Assert.Equal(Sql, block.Find("pre").TextContent);

        await block.Find("button.sql-format").ClickAsync();

        Assert.Equal("select\n  a\nfrom\n  t", block.Find("pre").TextContent);
        Assert.Equal("true", block.Find("button.sql-format").GetAttribute("aria-pressed"));
        Assert.Equal(Sql, block.FindComponent<CopyButton>().Instance.Text);
        var options = JSInterop.Invocations.Single(i => i.Identifier == "formatStatements").Arguments[1];
        Assert.Equal("""{"keywordCase":"Lower","indent":2}""", JsonSerializer.Serialize(options));

        // New settings format the shown SQL anew (review WP-111).
        await App.Settings.UpdateAsync(s => s with { SqlFormatKeywordCase = SqlKeywordCase.Upper }, Ct);
        await block.WaitForAssertionAsync(() => Assert.Equal("""{"keywordCase":"Upper","indent":2}""",
            JsonSerializer.Serialize(JSInterop.Invocations.Last(i => i.Identifier == "formatStatements").Arguments[1])));

        await block.Find("button.sql-format").ClickAsync();

        Assert.Equal(Sql, block.Find("pre").TextContent);
    }

    /// <summary>Review 3.83.0, A30: an apostrophe in a comment or in <c>q'[…]'</c> coloured what follows as text.</summary>
    [Fact]
    public void Comments_and_quoted_literals_end_where_oracle_ends_them()
    {
        var block = RenderBlock(null, "SELECT /* user's */ NAME, q'[it's]', :id FROM \"Kunden\" -- it's");

        Assert.Equal(["kw:SELECT", "comment:/* user's */", "str:q'[it's]'", "bind::id", "kw:FROM", "ident:\"Kunden\"", "comment:-- it's"],
            block.FindAll("pre span").Select(s => $"{s.ClassName}:{s.TextContent}"));
    }

    /// <summary>The switch says why: the formatter could not read it, or PL/SQL that is never formatted (review WP-111).</summary>
    [Theory]
    [InlineData(Sql, false)]
    [InlineData("begin pkg.p(:1); end;", true)]
    public async Task Sql_left_as_written_says_why_on_the_switch(string sql, bool plsql)
    {
        var block = RenderBlock(null, sql);

        await block.Find("button.sql-format").ClickAsync();

        Assert.Equal(sql, block.Find("pre").TextContent);
        Assert.Equal(plsql ? SqlEditorText.SqlCode_KindNotFormatted : SqlEditorText.SqlCode_NotFormatted, block.Find("button.sql-format").GetAttribute("title"));
    }

    /// <summary>
    /// A text formatted before comes back (↑/↓ in the server load's dialog) while another one is still being formatted: the
    /// late result of the other one does not take its place (second review WP-111).
    /// </summary>
    [Fact]
    public async Task A_late_result_for_a_text_no_longer_shown_does_not_replace_the_one_shown()
    {
        var module = JSInterop.SetupModule(SqlFormatting.Path);
        module.Setup<string?[]>("formatStatements", i => First(i) == Sql).SetResult(["SELECT a FROM t"]);
        var other = module.Setup<string?[]>("formatStatements", i => First(i) == "select b from u");
        var block = Render<SqlCode>(p => p.Add(c => c.Sql, Sql).Add(c => c.Formattable, true));
        await block.Find("button.sql-format").ClickAsync();

        block.Render(p => p.Add(c => c.Sql, "select b from u"));
        block.Render(p => p.Add(c => c.Sql, Sql));
        other.SetResult(["SELECT b FROM u"]);

        await block.WaitForAssertionAsync(() => Assert.Equal("SELECT a FROM t", block.Find("pre").TextContent));
    }

    private static string? First(Bunit.JSRuntimeInvocation invocation) => (invocation.Arguments[0] as IEnumerable<string>)?.FirstOrDefault();

    [Fact]
    public void Without_formattable_there_is_no_switch_and_no_formatter()
    {
        var block = Render<SqlCode>(p => p.Add(c => c.Sql, Sql));

        Assert.Empty(block.FindAll("button.sql-format"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "import" && Equals(i.Arguments[0], SqlFormatting.Path));
    }
}
