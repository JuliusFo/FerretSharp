using System.Globalization;
using System.Net;
using System.Text;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>What a cell of a copied table holds: how it is aligned, and whether Excel must keep it as text.</summary>
public enum CellKind
{
    /// <summary>Text (an enum member shown by name too): kept as text in Excel – <c>00123</c> stays <c>00123</c>.</summary>
    Text,

    /// <summary>A number: right-aligned.</summary>
    Number,

    /// <summary>A date, a timestamp or true/false: Excel reads it as it reads the tab-separated text (a date stays a date).</summary>
    Other,
}

/// <summary>One cell of a copied table: its text in the notation of Ctrl+C (NULL is empty) and what it holds.</summary>
public readonly record struct TableCell(string Text, CellKind Kind)
{
    public bool Number => Kind == CellKind.Number;
}

/// <summary>
/// Cells copied as a table for people (WP-107): "Copy as table" puts HTML beside the text, so Teams, Outlook, Word and
/// Confluence paste a real table; "Copy as Markdown" gives a table for tickets. The text of the cells is the notation of
/// Ctrl+C (<see cref="ExportNotation"/>), the headers as the caller gives them.
/// </summary>
/// <remarks>
/// Every value is foreign text: the HTML encodes it, nothing of a value becomes markup or a link. The HTML is neutral – a
/// bold header line, thin borders, numbers to the right, no colour of the environment (decision of the user, 2026-12-17).
/// </remarks>
public sealed class CopiedTable(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<TableCell>> rows, IReadOnlyList<string> warnings)
{
    /// <summary>
    /// Cells up to which HTML goes beside the text (decision of the user, 2026-12-17): large HTML tables make Outlook and
    /// Word slow to paste, and Teams refuses messages that are too long. Beyond, only the text, with a notice.
    /// </summary>
    public const int MaxHtmlCells = 10_000;

    private const string CellStyle = "border:1px solid #a0a0a0;padding:2px 6px;vertical-align:top";

    /// <summary>
    /// A text cell stays text in Excel (<c>00123</c>, a leading <c>=</c>): Excel takes the HTML from the clipboard when it is
    /// there, not the text. Not for dates – a date would then stay text, where the text made one (E2E WP-107).
    /// </summary>
    private const string TextStyle = CellStyle + ";mso-number-format:'\\@'";

    /// <summary>Excel shows a cell formatted as text with more characters than this as <c>#####</c>.</summary>
    internal const int ExcelTextFormatLength = 255;

    /// <summary>A line break inside a value stays in its cell when pasted into Excel.</summary>
    private const string LineBreak = "<br style=\"mso-data-placement:same-cell\">";

    public IReadOnlyList<string> Headers => headers;

    public IReadOnlyList<IReadOnlyList<TableCell>> Rows => rows;

    /// <summary>Values not copied (a LOB with only its preview loaded and the like).</summary>
    public IReadOnlyList<string> Warnings => warnings;

    /// <summary>Whether the table is small enough for HTML beside the text (<see cref="MaxHtmlCells"/>).</summary>
    public bool FitsHtml => Fits(rows.Count, headers.Count);

    /// <summary>Whether a table of this size gets HTML – asked before its cells are built (Review WP-107).</summary>
    public static bool Fits(long rows, int columns) => rows * columns <= MaxHtmlCells;

    /// <summary>The rows with the table's columns (database names), raw values in the notation of Ctrl+C – the row export's "Copy as table".</summary>
    /// <param name="shown">The columns to copy (indexes, <see cref="TableDetails.ShownColumns"/>); null copies all.</param>
    public static CopiedTable Of(TableDetails table, IReadOnlyList<RowData> rows, IReadOnlyList<int>? shown = null)
    {
        var columns = ExportColumn.Raw(table, shown);
        var notes = new ExportWarnings();
        var cells = rows
            .Select(row => (IReadOnlyList<TableCell>)[.. columns.Select(c => Cell(c.Column, row.Values[c.Source], notes))])
            .ToList();
        return new CopiedTable([.. columns.Select(c => c.Header)], cells, notes.ToList());
    }

    /// <summary>One cell of a value (as presented, if it is): its notation, null for a value not exported (counted in <paramref name="warnings"/>).</summary>
    internal static TableCell Cell(ColumnInfo column, object? value, ExportWarnings warnings) =>
        new(ExportNotation.Text(column, value, warnings) ?? "", KindOf(value));

    /// <summary>
    /// By the value as read from the database (or as presented: an enum member by name is text); NULL counts as text.
    /// </summary>
    public static CellKind KindOf(object? value) => value switch
    {
        decimal or BigNumber or int or long or short or double or float => CellKind.Number,
        DateTime or DateTimeOffset or bool => CellKind.Other,
        _ => CellKind.Text,
    };

    /// <summary>The table as an HTML fragment: a <c>&lt;table&gt;</c> with the headers in <c>&lt;thead&gt;</c>.</summary>
    public string Html()
    {
        var html = new StringBuilder("<table style=\"border-collapse:collapse\"><thead><tr>");
        foreach (var header in headers)
        {
            // As a text cell: "1/2", the name of an expression without alias, became a date in Excel, "-BETRAG" a formula (deep
            // review 3.83.0 copy-export-restore, A36).
            html.Append("<th style=\"").Append(KeepsTextFormat(header) ? TextStyle : CellStyle).Append(";font-weight:bold;text-align:left\">");
            AppendHtml(html, header);
            html.Append("</th>");
        }

        html.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            html.Append("<tr>");
            foreach (var cell in row)
            {
                html.Append("<td style=\"").Append(cell.Kind switch
                {
                    CellKind.Number => CellStyle + ";text-align:right",
                    CellKind.Text when KeepsTextFormat(cell.Text) => TextStyle,
                    _ => CellStyle,
                }).Append("\">");
                AppendHtml(html, cell.Text);
                html.Append("</td>");
            }

            html.Append("</tr>");
        }

        return html.Append("</tbody></table>").ToString();
    }

    /// <summary>
    /// The table as Markdown (GitHub, Azure DevOps): a header line, number columns aligned right. A pipe, a backslash and
    /// what would start formatting or HTML in a cell are escaped, line breaks become spaces (as the export of the schema
    /// comparison does).
    /// </summary>
    public string Markdown()
    {
        var text = new StringBuilder();
        Line(text, headers);
        text.Append('|');
        for (var column = 0; column < headers.Count; column++)
        {
            text.Append(IsNumberColumn(column) ? " ---: |" : " --- |");
        }

        text.Append('\n');
        foreach (var row in rows)
        {
            Line(text, row.Select(c => c.Text));
        }

        return text.ToString();
    }

    /// <summary>
    /// The clipboard's "HTML Format" (CF_HTML) around a fragment: a header with the offsets of the document and of the
    /// fragment, counted in bytes of UTF-8 – the encoding the clipboard holds it in. Programs paste only the fragment.
    /// </summary>
    public static string ClipboardHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string before = "<html><head><meta charset=\"utf-8\"></head><body>\r\n<!--StartFragment-->";
        const string after = "<!--EndFragment-->\r\n</body></html>";
        var headerLength = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0));
        var startFragment = headerLength + Encoding.UTF8.GetByteCount(before);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(after);
        return string.Format(CultureInfo.InvariantCulture, header, headerLength, endHtml, startFragment, endFragment) + before + fragment + after;
    }

    /// <summary>A column of numbers: at least one, and nothing but numbers and empty cells (NULL).</summary>
    private bool IsNumberColumn(int column) =>
        rows.Any(r => r[column].Number) && rows.All(r => r[column].Number || r[column].Text.Length == 0);

    private static void Line(StringBuilder text, IEnumerable<string> cells)
    {
        text.Append('|');
        foreach (var cell in cells)
        {
            text.Append(' ').Append(MarkdownText.Cell(cell)).Append(" |");
        }

        text.Append('\n');
    }

    /// <summary>
    /// Longer text goes without Excel's text format, which would show it as <c>#####</c> (Review WP-107): Excel reads it as
    /// text anyway, unless it could be a number or a formula.
    /// </summary>
    /// <remarks>
    /// Judged as Excel gets it (review 3.83.0, A23): without control characters, which the HTML leaves out, and without the blanks
    /// before it. After <c>+</c> and <c>-</c> any name starts a formula (<c>-HYPERLINK(…)</c>); only a list ("- item") does not.
    /// </remarks>
    private static bool KeepsTextFormat(string text)
    {
        if (text.Length <= ExcelTextFormatLength)
        {
            return true;
        }

        var start = 0;
        while (start < text.Length && (char.IsWhiteSpace(text[start]) || char.IsControl(text[start])))
        {
            start++;
        }

        var read = text.AsSpan(start);
        return read.Length == 0
            || read[0] is '=' or '@'
            || (read[0] is '+' or '-' && read.Length > 1 && !char.IsWhiteSpace(read[1]))
            || text.All(c => char.IsAsciiDigit(c) || c is '.' or ',' or 'e' or 'E' or ' ' or '+' or '-');
    }

    /// <summary>Encoded: no markup or link out of a value. Line breaks as line breaks, other control characters left out (not valid in HTML).</summary>
    private static void AppendHtml(StringBuilder html, string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                html.Append(LineBreak);
            }

            var line = lines[i];
            if (line.Any(c => char.IsControl(c) && c != '\t'))
            {
                line = new string([.. line.Where(c => !char.IsControl(c) || c == '\t')]);
            }

            AppendSpaced(html, line);
        }
    }

    /// <summary>
    /// A line with its blanks kept: HTML runs several together and drops those at the ends, <c>AB  12</c> arrived as another article
    /// number (deep review 3.83.0 copy-export-restore, A9). Written the way Office does, which reads them back as plain blanks.
    /// </summary>
    private static void AppendSpaced(StringBuilder html, string line)
    {
        for (var i = 0; i < line.Length;)
        {
            var end = i;
            while (end < line.Length && line[end] is ' ' or '\t')
            {
                end++;
            }

            if (end - i > 1 || (end > i && (i == 0 || end == line.Length || line[i] == '\t')))
            {
                html.Append("<span style=\"mso-spacerun:yes;white-space:pre\">").Append(line[i..end].Replace(" ", "&#160;", StringComparison.Ordinal)).Append("</span>");
                i = end;
                continue;
            }

            end = Math.Max(end, i + 1);
            while (end < line.Length && line[end] is not (' ' or '\t'))
            {
                end++;
            }

            html.Append(WebUtility.HtmlEncode(line[i..end]));
            i = end;
        }
    }
}
