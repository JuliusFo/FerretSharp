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

    /// <summary>
    /// Deep review 3.84.0 sql-tools, A13 (measured against Oracle 23): the keys of a JSON function and a password without quotes keep the case
    /// they were written in – "upper case" gave empty columns and another password.
    /// </summary>
    [Theory]
    [InlineData("select j.name from t, json_table(t.doc, '$' columns (name varchar2(50), nested path '$.x' columns (size number))) j where name = 'a'",
        "SELECT J.NAME FROM T, JSON_TABLE(t.doc, '$' columns (name varchar2(50), nested path '$.x' columns (size number))) J WHERE NAME = 'a'")]
    [InlineData("select json_object(name, value) x, count(name) from t", "SELECT JSON_OBJECT(name, value) X, COUNT(NAME) FROM T")]
    [InlineData("select id, name from t nested doc columns (name, type)", "SELECT ID, NAME FROM T NESTED DOC COLUMNS (name, type)")]
    [InlineData("create user demo identified by oracle account unlock", "CREATE USER DEMO IDENTIFIED BY oracle ACCOUNT UNLOCK")]
    [InlineData("alter user demo identified by Neu replace Alt", "ALTER USER DEMO IDENTIFIED BY Neu REPLACE Alt")]
    [InlineData("select replace(a, b) /* by */ from t order by oracle", "SELECT REPLACE(A, B) /* by */ FROM T ORDER BY ORACLE")]
    public async Task Words_whose_case_oracle_reads_keep_it(string statement, string expected)
    {
        var upper = new LineFormatter(s => string.Concat(SqlTokenizer.Tokenize(s).Select(t =>
            t.Kind == SqlTokenKind.Word ? t.Value.ToUpperInvariant() : s.Substring(t.Start, t.Length))));

        Assert.Equal(expected, (await FormatAsync(statement, upper)).Text);
    }

    /// <summary>COMMIT and ALTER SESSION have nothing to lay out: they stay too, but are not reported (review WP-111).</summary>
    [Theory]
    [InlineData("call pkg.proc(1)", 1)]
    [InlineData("declare v number; begin null; end;", 1)]
    [InlineData("create or replace procedure p is begin null; end;", 1)]
    [InlineData("commit", 0)]
    [InlineData("alter session set nls_date_format = 'YYYY'", 0)]
    public async Task Plsql_and_other_kinds_are_left_as_they_are(string statement, int reported)
    {
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync(statement, formatter);

        Assert.Equal(statement, text);
        Assert.Empty(formatter.Asked);
        Assert.Equal((reported, reported), (result.OtherKinds, result.LeftAsIs));
    }

    [Fact]
    public async Task A_statement_longer_than_the_limit_is_not_handed_to_the_formatter()
    {
        var statement = "select '" + new string('x', SqlFormat.MaxStatementLength) + "' from dual";
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync(statement + ";\nselect b from u", formatter);

        Assert.Equal(statement + ";\nSELECT\n  b\nFROM\n  u", text);
        Assert.Equal(["select b from u"], formatter.Asked);
        Assert.Equal((1, 1), (result.Formatted, result.TooLarge));
    }

    /// <summary>
    /// Review 3.83.0, A24: what stays open costs the formatter seconds to minutes with the window standing still, and it could not
    /// read it anyway. A name <c>end</c> closes nothing.
    /// </summary>
    [Theory]
    [InlineData("select (((a from t", 0, false)]
    [InlineData("select a) from t", 0, false)]
    [InlineData("select {0}a{1} from t", SqlFormat.MaxDepth + 1, false)]
    [InlineData("select {0}a{1}, end from t", SqlFormat.MaxDepth, true)]
    public async Task Only_a_soundly_nested_statement_is_handed_to_the_formatter(string sql, int depth, bool asked)
    {
        var statement = string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, new string('(', depth), new string(')', depth));
        var formatter = new LineFormatter();

        var (text, result) = await FormatAsync(statement + ";\nselect b from u", formatter);

        Assert.Equal(asked ? 2 : 1, formatter.Asked.Count);
        Assert.EndsWith(";\nSELECT\n  b\nFROM\n  u", text, StringComparison.Ordinal);
        Assert.Equal(asked ? 0 : 1, result.Unreadable);
    }

    /// <summary>
    /// sql-formatter puts a column named BEGIN at the start of a line; the splitter then sees a block there and the statement
    /// runs into the next one – Ctrl+Enter would refuse a script that ran before (review WP-111). Such an edit is taken back,
    /// the others stay. Also for the last statement without <c>;</c>: a <c>;</c> and another statement added later would run
    /// into it (second review).
    /// </summary>
    [Theory]
    [InlineData("select x, begin b from t;\ndelete from u where 1 = 1;\n", "select x, begin b from t;\nDELETE FROM u\nWHERE\n  1 = 1;\n")]
    [InlineData("delete from u where 1 = 1;\nselect x, begin b from t", "DELETE FROM u\nWHERE\n  1 = 1;\nselect x, begin b from t")]
    public async Task An_edit_that_moves_where_the_script_is_cut_is_taken_back(string script, string expected)
    {
        var (text, result) = await FormatAsync(script, BeginFormatter());

        Assert.Equal(expected, text);
        Assert.Equal((1, 1), (result.Formatted, result.Unreadable));
    }

    private static LineFormatter BeginFormatter() =>
        new(s => s.StartsWith("select", StringComparison.Ordinal) ? "SELECT\n  x,\nBEGIN b\nFROM\n  t" : "DELETE FROM u\nWHERE\n  1 = 1");

    /// <summary>
    /// Taking an edit back costs one split of that statement, not of the whole script: per edit, 3000 statements and one
    /// column BEGIN took three minutes with the UI standing still (second review WP-111).
    /// </summary>
    [Fact]
    public async Task Taking_an_edit_back_in_a_long_script_stays_fast()
    {
        await Growth.AssertLinearAsync(
            250,
            n => (Script: "select x, begin b from t;\n" + string.Concat(Enumerable.Repeat("delete from u where 1 = 1;\n", n)), Statements: n),
            async input =>
            {
                var (_, result) = await FormatAsync(input.Script, BeginFormatter());
                Assert.Equal((input.Statements, 1), (result.Formatted, result.Unreadable));
            });
    }

    /// <summary>The formatter indents the lines of a block comment anew; they come back as written (review WP-111).</summary>
    [Fact]
    public async Task Comments_keep_their_text_as_written_also_the_lines_of_a_block_comment()
    {
        var (text, _) = await FormatAsync("select a /* x\r\n  |  y */ -- z\r\nfrom t",
            new LineFormatter(_ => "SELECT\n    a\n    /* x\n    |  y */ -- z\nFROM\n    t"));

        Assert.Equal("SELECT\r\n    a\r\n    /* x\r\n  |  y */ -- z\r\nFROM\r\n    t", text);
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

    private const string LiteralScript = "insert into j (t) values ('first\nselect   a,b   from   x\nlast');\n\n    SELECT a,b from x;";

    /// <summary>
    /// A selection formats the statements it touches, each as a whole: one inside a string literal (Monaco's "Format
    /// Selection" without a selection takes the cursor's line) hands the whole INSERT to the formatter, never the literal's
    /// text as a script of its own; one between statements formats nothing (review WP-111).
    /// </summary>
    [Theory]
    [InlineData("select   a,b   from   x", "insert into j (t) values ('first\nselect   a,b   from   x\nlast')")]
    [InlineData("\n\n", null)]
    public async Task A_selection_inside_a_literal_or_between_statements_formats_no_part_of_a_statement(string selection, string? asked)
    {
        var start = LiteralScript.IndexOf(selection, StringComparison.Ordinal);
        var formatter = new LineFormatter(s => s);

        var (text, _) = await FormatAsync(LiteralScript, formatter, start, start + selection.Length);

        Assert.Equal(asked is null ? [] : [asked], formatter.Asked);
        Assert.Equal(LiteralScript, text);
    }

    /// <summary>A selection from the first word of an indented statement keeps the indent of its line (review WP-111).</summary>
    [Fact]
    public async Task A_selection_from_the_first_word_of_an_indented_statement_keeps_its_indent()
    {
        var start = LiteralScript.IndexOf("SELECT", StringComparison.Ordinal);

        var (text, _) = await FormatAsync(LiteralScript, new LineFormatter(), start, start + "SELECT a".Length);

        Assert.EndsWith(";\n\n    SELECT\n      a,b\n    FROM\n      x;", text, StringComparison.Ordinal);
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
