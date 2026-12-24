using System.Text;
using System.Text.RegularExpressions;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

/// <summary>WP-107: copied cells as an HTML table beside the text and as Markdown.</summary>
public sealed partial class CopiedTableTests
{
    private static ColumnInfo Col(string name, string type, int? precision = null, int? scale = null) =>
        new(name, type, null, false, precision, scale, true, false, null, 0);

    private static readonly ColumnInfo Name = Col("NAME", "VARCHAR2");
    private static readonly ColumnInfo Amount = Col("BETRAG", "NUMBER", 10, 2);

    private static CopiedTable Table(params TableCell[][] rows) =>
        new(["Name", "Betrag"], [.. rows.Select(r => (IReadOnlyList<TableCell>)r)], []);

    private static TableCell Text(string text) => new(text, CellKind.Text);

    private static TableCell Number(string text) => new(text, CellKind.Number);

    [Fact]
    public void Html_is_a_table_with_the_headers_in_its_head_and_numbers_to_the_right()
    {
        var html = Table([Text("Ferret"), Number("1234,5")]).Html();

        Assert.StartsWith("<table style=\"border-collapse:collapse\"><thead><tr><th style=\"", html);
        Assert.Contains(">Name</th>", html);
        Assert.Contains(">Betrag</th></tr></thead><tbody><tr>", html);
        Assert.Matches("<td style=\"[^\"]*text-align:right\">1234,5</td>", html);
        Assert.EndsWith("</tr></tbody></table>", html);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A9, A36: HTML drops blanks; a header like "1/2" became a date in Excel.</summary>
    [Theory]
    [InlineData("AB  12", "AB<span style=\"mso-spacerun:yes;white-space:pre\">&#160;&#160;</span>12")]
    [InlineData(" <a> ", "<span style=\"mso-spacerun:yes;white-space:pre\">&#160;</span>&lt;a&gt;<span style=\"mso-spacerun:yes;white-space:pre\">&#160;</span>")]
    [InlineData("a\tb", "a<span style=\"mso-spacerun:yes;white-space:pre\">\t</span>b")]
    [InlineData("a b c", "a b c")]
    public void Blanks_of_a_value_stay_and_headers_stay_text(string text, string html)
    {
        Assert.Contains($">{html}</td>", Table([Text(text), Number("1")]).Html(), StringComparison.Ordinal);
        Assert.Matches("<th style=\"[^\"]*mso-number-format:'\\\\@'[^\"]*\">Name</th>", Table([Text(text), Number("1")]).Html());
    }

    /// <summary>Review WP-107: Excel shows text over 255 characters formatted as text as #####.</summary>
    [Theory]
    [InlineData("", 255, 'x', true)]
    [InlineData("", 256, 'x', false)]
    [InlineData("", 300, '1', true)]
    [InlineData("=", 300, 'x', true)]
    [InlineData("-1", 300, 'x', true)]
    [InlineData("- ", 300, 'x', false)]
    // Review 3.83.0, A23: any name after the sign, and what Excel drops before the first character.
    [InlineData("-HYPERLINK(", 300, 'x', true)]
    [InlineData("+HYPERLINK(", 300, 'x', true)]
    [InlineData(" =HYPERLINK(", 300, 'x', true)]
    [InlineData(" - ", 300, 'x', false)]
    [InlineData("@", 300, 'x', true)]
    public void Long_text_goes_without_excel_s_text_format_unless_excel_could_read_a_number_or_formula(string start, int length, char c, bool textFormat)
    {
        var value = start + new string(c, length);

        var html = Table([Text(value), Number("1")]).Html();

        var cell = Regex.Match(html, "<tbody><tr><td style=\"([^\"]*)\">(.*?)</td>");
        Assert.Equal(textFormat, cell.Groups[1].Value.EndsWith("mso-number-format:'\\@'", StringComparison.Ordinal));
        Assert.Equal(value, Regex.Replace(cell.Groups[2].Value, "<[^>]*>", "").Replace("&#160;", " ", StringComparison.Ordinal));
    }

    /// <summary>Review 3.83.0, A23: the control character is left out of the HTML, and "=" stood first in the cell.</summary>
    [Fact]
    public void A_control_character_does_not_hide_a_formula() =>
        Assert.Contains("mso-number-format:'\\@'\">=HYPERLINK(", Table([Text("\u0001=HYPERLINK(" + new string('x', 300)), Number("1")]).Html(), StringComparison.Ordinal);

    /// <summary>E2E WP-107: a date marked as text stayed text in Excel, where the tab-separated text made a date.</summary>
    [Fact]
    public void Text_cells_stay_text_in_excel_numbers_and_dates_do_not()
    {
        var html = new CopiedTable(["A", "B", "C"], [[Text("00123"), Number("7"), new("07.02.2015 01:00:00", CellKind.Other)]], []).Html();

        Assert.Matches("<td style=\"[^\"]*mso-number-format:'\\\\@'\">00123</td>", html);
        Assert.DoesNotMatch("<td style=\"[^\"]*mso-number-format[^\"]*\">7</td>", html);
        Assert.DoesNotMatch("<td style=\"[^\"]*(mso-number-format|text-align)[^\"]*\">07.02.2015 01:00:00</td>", html);
    }

    [Fact]
    public void Every_value_is_encoded_nothing_becomes_markup_or_a_link()
    {
        var html = Table([Text("<script>alert('x')</script> & \"<a href=x>\""), Number("1")]).Html();

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<a ", html);
        Assert.Contains("&lt;script&gt;alert(&#39;x&#39;)&lt;/script&gt; &amp; &quot;&lt;a href=x&gt;&quot;", html);
    }

    [Fact]
    public void Headers_are_encoded_too()
    {
        var html = new CopiedTable(["<b>Name</b>"], [], []).Html();

        Assert.Contains(">&lt;b&gt;Name&lt;/b&gt;</th>", html);
    }

    [Fact]
    public void A_line_break_stays_in_its_cell_and_control_characters_are_left_out()
    {
        var html = Table([Text("zwei\r\nZeilen\u0001"), Number("1")]).Html();

        Assert.Contains(">zwei<br style=\"mso-data-placement:same-cell\">Zeilen</td>", html);
    }

    [Fact]
    public void Clipboard_html_gives_the_offsets_of_document_and_fragment_in_utf8_bytes()
    {
        var fragment = Table([Text("Grüße 🦦"), Number("1")]).Html();

        var clip = CopiedTable.ClipboardHtml(fragment);
        var bytes = Encoding.UTF8.GetBytes(clip);
        int Offset(string name) => int.Parse(OffsetPattern().Matches(clip).Single(m => m.Groups[1].Value == name).Groups[2].Value);

        Assert.StartsWith("Version:0.9\r\n", clip);
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.StartsWith("<html>", Encoding.UTF8.GetString(bytes, Offset("StartHTML"), 6));
        Assert.Equal(bytes.Length, Offset("EndHTML"));
        Assert.EndsWith("</html>", clip);
    }

    [Fact]
    public void Markdown_has_a_header_line_and_numbers_to_the_right()
    {
        var markdown = Table([Text("Ferret"), Number("1234,5")], [Text("Otter"), Text("")]).Markdown();

        Assert.Equal("| Name | Betrag |\n| --- | ---: |\n| Ferret | 1234,5 |\n| Otter |  |\n", markdown);
    }

    [Fact]
    public void Markdown_escapes_pipes_and_formatting_and_puts_line_breaks_on_one_line()
    {
        var markdown = Table([Text("a|b *c* `d` <e> f\\g"), Text("zwei\r\nZeilen")]).Markdown();

        Assert.Contains("| a\\|b \\*c\\* \\`d\\` \\<e> f\\\\g | zwei Zeilen |", markdown);
        Assert.Contains("| --- | --- |", markdown); // no number in the second column
    }

    /// <summary>Review WP-107: a value made a link, a picture loaded on viewing, an entity or emphasis in the ticket.</summary>
    [Theory]
    [InlineData("[Rechnung](https://x.example/a)", "\\[Rechnung\\](https://x.example/a)")]
    [InlineData("![](https://x.example/p.png)", "!\\[\\](https://x.example/p.png)")]
    [InlineData("&amp; ~~alt~~", "\\&amp; \\~\\~alt\\~\\~")]
    [InlineData("__init__ KUNDE_ID _x", "\\_\\_init\\_\\_ KUNDE_ID \\_x")]
    public void Markdown_makes_no_link_picture_entity_or_emphasis_out_of_a_value(string value, string escaped)
    {
        Assert.Contains($"| {escaped} | x |", Table([Text(value), Text("x")]).Markdown());
    }

    [Fact]
    public void Html_goes_beside_the_text_up_to_ten_thousand_cells()
    {
        TableCell[] row = [Text("A"), Number("1")];

        Assert.True(Table([.. Enumerable.Repeat(row, CopiedTable.MaxHtmlCells / 2)]).FitsHtml);
        Assert.False(Table([.. Enumerable.Repeat(row, CopiedTable.MaxHtmlCells / 2 + 1)]).FitsHtml);
    }

    [Fact]
    public void Rows_of_a_table_take_its_database_names_and_the_notation_of_ctrl_c()
    {
        var details = new TableDetails(new TableSummary("APP", "KUNDEN", TableKind.Table), [Name, Amount], [], [], false);

        var table = CopiedTable.Of(details, [new RowData(RowKey.None.Instance, ["Ferret", 1234.5m]), new RowData(RowKey.None.Instance, [null, null])]);

        Assert.Equal(["NAME", "BETRAG"], table.Headers);
        Assert.Equal([Text("Ferret"), Number("1234,5")], table.Rows[0]);
        Assert.Equal([Text(""), Text("")], table.Rows[1]);
        Assert.Equal(CellKind.Other, CopiedTable.KindOf(new DateTime(2015, 2, 7)));
        Assert.Equal(CellKind.Other, CopiedTable.KindOf(true));
    }

    [Fact]
    public void Marked_cells_give_the_same_cells_as_a_table_with_their_headers_as_presented()
    {
        IReadOnlyList<ExportColumn> columns = [new("Art", 1, Amount) { Present = v => v is 2m ? "Gewerbe (2)" : v }, new("Name", 0, Name)];
        var copy = new CellValues(columns, header: false);
        copy.AddRows([["A", 2m], ["B", 7m]]);

        var table = copy.Finish().Table;

        Assert.Equal(["Art", "Name"], table.Headers);
        Assert.Equal([Text("Gewerbe (2)"), Text("A")], table.Rows[0]); // a member by name is text
        Assert.Equal([Number("7"), Text("B")], table.Rows[1]);
    }

    [GeneratedRegex(@"^(StartHTML|EndHTML|StartFragment|EndFragment):(\d{10})\r$", RegexOptions.Multiline)]
    private static partial Regex OffsetPattern();
}
