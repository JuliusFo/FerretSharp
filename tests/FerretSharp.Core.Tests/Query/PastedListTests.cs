using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Query;

/// <summary>Text pasted into a list filter (found in the E2E of WP-58): lines and IN lists become its values.</summary>
public class PastedListTests
{
    [Theory]
    [InlineData("'041', '054', '067'", "041; 054; 067")]
    [InlineData("('A', 'B')", "A; B")]
    [InlineData("'O''Brien', N'Ωmega'", "O'Brien; Ωmega")]
    [InlineData("'A',\r\n'B',\r\n'C'", "A; B; C")] // an IN list over several lines
    [InlineData("2, 7.5, -3, 1E3", "2; 7.5; -3; 1E3")]
    [InlineData("'A', NULL, 'B'", "A; B")]
    [InlineData("'041'", "041")] // one quoted value: without the quotes
    [InlineData("TO_DATE('2026-10-01 14:30:00', 'YYYY-MM-DD HH24:MI:SS'), TO_DATE('2026-10-02 00:00:00', 'YYYY-MM-DD HH24:MI:SS')",
        "2026-10-01 14:30:00; 2026-10-02 00:00:00")]
    [InlineData("HEXTORAW('0A0B'), HEXTORAW('FF')", "0A0B; FF")]
    public void An_in_list_becomes_the_filter_s_values(string pasted, string expected) =>
        Assert.Equal(expected, PastedList.Read(pasted).Value);

    [Theory]
    [InlineData("A\r\nB\r\n\r\nC\r\n", "A; B; C")]
    [InlineData("  041 \n 054 ", "041; 054")]
    [InlineData("\"sagt \"\"hallo\"\"\"\r\nschlicht", "sagt \"hallo\"; schlicht")]
    [InlineData("1,5\r\n2,25", "1,5; 2,25")] // German numbers in lines stay as they are
    public void Lines_become_the_filter_s_values(string pasted, string expected) =>
        Assert.Equal(expected, PastedList.Read(pasted).Value);

    [Theory]
    [InlineData("Müller")]
    [InlineData("42")]
    [InlineData("1,5")] // a German decimal number, not two values
    [InlineData("1,5, 2,5")]
    [InlineData("A; B")] // already the filter's notation
    [InlineData("'A', 'B")] // not closed
    [InlineData("'A' 'B'")]
    [InlineData("'A'||name, 'B'")]
    [InlineData("'A'||")]
    [InlineData("'A',")]
    [InlineData("Meier ('Hans')")] // a name, no call
    [InlineData("UPPER(name)")]
    [InlineData("")]
    public void Anything_else_is_pasted_as_it_is(string pasted) =>
        Assert.Equal(new PasteResult(null, null), PastedList.Read(pasted));

    /// <summary>The one-line field drops the line ends: "A;B", "C" became the values A and BC (deep review 3.83.0 read path, A13).</summary>
    [Theory]
    [InlineData("A\tB\r\nC\tD", "Mehrere Spalten")]
    [InlineData("A\tB\r\n", "Mehrere Spalten")] // one row
    [InlineData("UPPER('abc'), 'X'", "Funktionsaufruf")] // not abc
    [InlineData("'X',\r\nUPPER('a'),\r\nUPPER('b')", "Funktionsaufruf")] // became the lines
    [InlineData("TO_DATE('03.04.2026', 'MM.DD.YYYY')", "Datumsformat")] // not the 3rd of April
    [InlineData("HEXTORAW('0A', 'B')", "Funktionsaufruf")]
    [InlineData("A;B\r\nC", "Trennzeichen")]
    [InlineData("'A;B', 'C'", "Trennzeichen")]
    [InlineData("'AB ', 'C'", "Leerzeichen")]
    [InlineData("'A'||CHR(10)||'B', 'C'", "Zeilenumbruch")]
    [InlineData("'A\nB', 'C'", "Zeilenumbruch")]
    public void A_list_the_filter_cannot_hold_is_refused(string pasted, string reason)
    {
        var result = PastedList.Read(pasted);
        Assert.Null(result.Value);
        Assert.Contains(reason, result.Refused, StringComparison.Ordinal);
    }

    /// <summary>Code review R20, M2: a long value is copied in pieces; pasted, the whole list became one value with quotes that finds nothing.</summary>
    [Theory]
    [InlineData("VARCHAR2")]
    [InlineData("NVARCHAR2")]
    [InlineData("RAW")]
    public void A_long_value_copied_in_pieces_comes_back_whole(string type)
    {
        var hex = string.Concat(Enumerable.Repeat("0A1B", 480));
        var list = new ColumnValues(new ExportColumn("WERT", 0, new ColumnInfo("WERT", type, 4000, false, null, null, true, false, null, 0)), ColumnValuesFormat.InList);
        list.AddRange([type == "RAW" ? Convert.FromHexString(hex) : hex, type == "RAW" ? new byte[] { 255 } : "a\u0001'b"]);
        var text = list.Finish().Text;

        Assert.Contains("||", text, StringComparison.Ordinal);
        Assert.Equal($"{hex}; {(type == "RAW" ? "FF" : "a\u0001'b")}", PastedList.Read(text).Value);
    }

    [Fact]
    public void What_copying_a_column_gives_comes_back_as_its_values()
    {
        var column = new ColumnInfo("KUERZEL", "CHAR", 3, false, null, null, true, false, null, 0);
        object?[] values = ["041", "054", null, "067"];
        var inList = new ColumnValues(new ExportColumn("KUERZEL", 0, column), ColumnValuesFormat.InList);
        inList.AddRange(values);
        var lines = new ColumnValues(new ExportColumn("KUERZEL", 0, column), ColumnValuesFormat.Lines);
        lines.AddRange(values);

        Assert.Equal("041; 054; 067", PastedList.Read(inList.Finish().Text).Value);
        Assert.Equal("041; 054; 067", PastedList.Read(lines.Finish().Text).Value);
    }
}
