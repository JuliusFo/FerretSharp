using FerretSharp.Core.Query;

namespace FerretSharp.Core.Tests.Query;

/// <summary>
/// Formatting a script (WP-111): what goes to the formatter, what stays as it is, and that nothing comes back whose tokens
/// differ. The formatter here is a stand-in; <c>tests/js/sqlFormat.test.mjs</c> checks sql-formatter itself.
/// </summary>
public sealed class SqlFormatTests
{
    /// <summary>Puts FROM and WHERE on lines of their own and writes words upper case – like sql-formatter, much simpler.</summary>
    private sealed class LineFormatter(Func<string, string?>? format = null) : ISqlFormatter
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<string?>> FormatAsync(IReadOnlyList<string> statements, SqlFormatOptions options, CancellationToken cancellationToken)
        {
            Asked.AddRange(statements);
            return Task.FromResult<IReadOnlyList<string?>>([.. statements.Select(s => (format ?? Simple)(s))]);
        }

        private static string Simple(string statement) => string.Join(' ', statement.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Replace(" from ", "\nFROM\n  ", StringComparison.OrdinalIgnoreCase)
            .Replace(" where ", "\nWHERE\n  ", StringComparison.OrdinalIgnoreCase)
            .Replace("select ", "SELECT\n  ", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(string Text, SqlFormatResult Result)> FormatAsync(string text, ISqlFormatter formatter, int start = 0, int end = 0)
    {
        var result = await SqlFormat.FormatAsync(text, start, end, formatter, SqlFormatOptions.Default, TestContext.Current.CancellationToken);
        return (result.Apply(text), result);
    }

    [Fact]
    public async Task Only_the_statements_change_header_lines_separators_blank_lines_and_blocks_stay()
    {
        const string script = "-- @param von date\n-- Kunden\nselect a from t where x = :von;\n\n\nselect b from u;\n/\nbegin\n  null;\nend;\n/\n";
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync(script, formatter);

        Assert.Equal(
            "-- @param von date\n-- Kunden\nSELECT\n  a\nFROM\n  t\nWHERE\n  x = :von;\n\n\nSELECT\n  b\nFROM\n  u;\n/\nbegin\n  null;\nend;\n/\n",
            text);
        Assert.Equal(["select a from t where x = :von", "select b from u"], formatter.Asked);
        Assert.Equal(2, result.Formatted);
        Assert.Equal(1, result.LeftAsIs);
    }

    [Theory]
    [InlineData("call pkg.proc(1)")]
    [InlineData("declare v number; begin null; end;")]
    [InlineData("create or replace procedure p is begin null; end;")]
    [InlineData("commit")]
    public async Task Plsql_and_other_kinds_are_left_as_they_are(string statement)
    {
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync(statement, formatter);

        Assert.Equal(statement, text);
        Assert.Empty(formatter.Asked);
        Assert.Equal(1, result.LeftAsIs);
    }

    [Theory]
    [InlineData("select 'a  b' from dual", "SELECT 'a b' FROM dual")] // a literal changed
    [InlineData("select \"Ab\" from dual", "SELECT \"AB\" FROM dual")] // a quoted name changed
    [InlineData("select a -- c\n, b from t", "SELECT a -- c , b FROM t")] // the line comment took the code after it
    [InlineData("select a from t where a <> 1", "SELECT a FROM t WHERE a < > 1")] // a symbol split
    [InlineData("select a from t where a = :x", "SELECT a FROM t WHERE a = : x")] // a bind split
    public async Task A_statement_whose_tokens_the_formatter_changed_stays_as_it_is(string statement, string formatted)
    {
        var (text, result) = await FormatAsync(statement + ";\nselect b from u", new LineFormatter(s => s.StartsWith("select b", StringComparison.Ordinal) ? "SELECT b FROM u" : formatted));

        Assert.Equal(statement + ";\nSELECT b FROM u", text);
        Assert.Equal((1, 1), (result.Formatted, result.LeftAsIs));
    }

    [Fact]
    public async Task A_statement_the_formatter_could_not_read_stays_as_it_is()
    {
        var (text, result) = await FormatAsync("select a from t where x = :\"B\"", new LineFormatter(_ => null));

        Assert.Equal("select a from t where x = :\"B\"", text);
        Assert.Equal((0, 1), (result.Formatted, result.LeftAsIs));
        Assert.Empty(result.Edits);
    }

    [Fact]
    public void Tokens_count_as_the_same_without_blanks_case_of_words_and_indent_of_comment_lines()
    {
        Assert.True(SqlFormat.SameTokens("select a,b from t /* one\n     two */ where x=1", "SELECT\n  a,\n  b\nFROM t\n  /* one\n  two */\nWHERE x = 1"));
        Assert.False(SqlFormat.SameTokens("select 'x' from t", "SELECT 'X' FROM t"));
        Assert.False(SqlFormat.SameTokens("select a from t", "SELECT a FROM t WHERE 1 = 1"));
        Assert.False(SqlFormat.SameTokens("select a /* x y */ from t", "SELECT a /* x  y */ FROM t"));
    }

    [Fact]
    public async Task Only_the_selection_is_formatted_with_offsets_of_the_whole_text()
    {
        const string script = "select a from t;\nselect b from u;\nselect c from v;";
        var start = script.IndexOf("select b", StringComparison.Ordinal);
        var end = script.IndexOf(";\nselect c", StringComparison.Ordinal) + 1;

        var (text, result) = await FormatAsync(script, new LineFormatter(), start, end);

        Assert.Equal("select a from t;\nSELECT\n  b\nFROM\n  u;\nselect c from v;", text);
        Assert.Equal(start, Assert.Single(result.Edits).Start);
    }

    [Fact]
    public async Task An_indented_statement_keeps_its_indent_on_every_line_and_the_scripts_line_ends()
    {
        var (text, _) = await FormatAsync("-- x\r\n    select a from t where b = 1;\r\n", new LineFormatter());

        Assert.Equal("-- x\r\n    SELECT\r\n      a\r\n    FROM\r\n      t\r\n    WHERE\r\n      b = 1;\r\n", text);
    }

    [Fact]
    public async Task A_line_break_inside_a_literal_or_a_comment_gets_no_indent()
    {
        var (text, _) = await FormatAsync("  select 'a\nb' x /* c\nd */ from t", new LineFormatter(_ => "SELECT\n  'a\nb' x /* c\nd */\nFROM\n  t"));

        Assert.Equal("  SELECT\n    'a\nb' x /* c\nd */\n  FROM\n    t", text);
    }

    [Fact]
    public async Task Nothing_to_format_gives_no_edits()
    {
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync("  \n-- only a comment\n", formatter);

        Assert.Equal("  \n-- only a comment\n", text);
        Assert.Empty(formatter.Asked);
        Assert.Equal((0, 0), (result.Formatted, result.LeftAsIs));
    }

    [Fact]
    public async Task An_already_formatted_statement_gives_no_edit()
    {
        var (_, result) = await FormatAsync("SELECT\n  a\nFROM\n  t", new LineFormatter(s => s));

        Assert.Empty(result.Edits);
        Assert.Equal(1, result.Formatted);
    }
}
