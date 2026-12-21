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

    private IRenderedComponent<SqlCode> RenderBlock(params string?[] formatted)
    {
        JSInterop.SetupModule(SqlFormatting.Path).Setup<string?[]>("formatStatements", _ => true).SetResult(formatted);
        return Render<SqlCode>(p => p.Add(c => c.Sql, Sql).Add(c => c.Formattable, true));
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

        await block.Find("button.sql-format").ClickAsync();

        Assert.Equal(Sql, block.Find("pre").TextContent);
    }

    [Fact]
    public async Task Sql_the_formatter_cannot_read_stays_as_written_and_the_switch_says_so()
    {
        var block = RenderBlock((string?)null);

        await block.Find("button.sql-format").ClickAsync();

        Assert.Equal(Sql, block.Find("pre").TextContent);
        Assert.Equal(SqlEditorText.SqlCode_NotFormatted, block.Find("button.sql-format").GetAttribute("title"));
    }

    [Fact]
    public void Without_formattable_there_is_no_switch_and_no_formatter()
    {
        var block = Render<SqlCode>(p => p.Add(c => c.Sql, Sql));

        Assert.Empty(block.FindAll("button.sql-format"));
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "import" && Equals(i.Arguments[0], SqlFormatting.Path));
    }
}
