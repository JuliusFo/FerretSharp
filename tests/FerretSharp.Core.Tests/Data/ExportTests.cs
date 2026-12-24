using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

public class ExportTests
{
    private static ColumnInfo Col(string name, string type, bool identity = false) =>
        new(name, type, null, false, null, null, true, identity, null, 0);

    private static readonly TableDetails Table = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [
            Col("ID", "NUMBER", identity: true), Col("NAME", "VARCHAR2"), Col("BETRAG", "NUMBER"), Col("DATUM", "DATE"),
            Col("TS", "TIMESTAMP(6)"), Col("GUID", "RAW"), Col("NOTIZ", "CLOB"), Col("BILD", "BLOB"), Col("TITEL", "NVARCHAR2"),
        ],
        ["ID"], [], false);

    private static RowData Row(params object?[] values) => new(RowKey.None.Instance, values);

    private static readonly RowData Full = Row(
        1234m, "O'Brien; \"Ltd\"", 1234.5m, new DateTime(2026, 10, 1, 13, 45, 7), new DateTime(2026, 10, 1, 13, 45, 7).AddTicks(1234560),
        new byte[] { 0xCA, 0xFE }, new LobValue("kurz", 4), new LobValue(null, 2048), "Grüße");

    private static readonly RowData Nulls = Row(2m, null, null, null, null, null, null, null, null);

    [Fact]
    public void Csv_uses_german_notation_quotes_where_needed_and_empty_null()
    {
        var export = DelimitedExport.Build(Table, [Full, Nulls], DelimitedExport.CsvSeparator);

        var lines = export.Text.Split("\r\n");
        Assert.Equal("ID;NAME;BETRAG;DATUM;TS;GUID;NOTIZ;BILD;TITEL", lines[0]);
        Assert.Equal("1234;\"O'Brien; \"\"Ltd\"\"\";1234,5;01.10.2026 13:45:07;01.10.2026 13:45:07.123456;CAFE;kurz;;Grüße", lines[1]);
        Assert.Equal("2;;;;;;;;", lines[2]);
        Assert.Equal(2, export.Rows);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A35: a time the driver gives no parts of stood as its type name in the file, without a word.</summary>
    [Fact]
    public void Times_dotnet_cannot_hold_are_written_to_the_second_or_left_out_and_said()
    {
        var table = Table with { Columns = [Col("TS", "TIMESTAMP(6)"), Col("D", "DATE"), Col("A", "VARCHAR2")] };

        var export = DelimitedExport.Build(table, [Row(new OutOfRangeTime("‹TIMESTAMP(6)›"), null, "a\rb"), Row(new OutOfRangeTime("01.01.0001 00:00:00"), new OutOfRangeTime("01.01.0044 00:00:00"), null)],
            DelimitedExport.CsvSeparator);

        Assert.Equal(["TS;D;A", ";;\"a\rb\"", "01.01.0001 00:00:00;01.01.0044 00:00:00;", ""], export.Text.Split("\r\n"));
        Assert.Equal(2, export.Warnings.Count);
        Assert.All(export.Warnings, w => Assert.StartsWith("TS (TIMESTAMP(6))", w));
    }

    [Fact]
    public void Clipboard_text_is_tab_separated()
    {
        var export = DelimitedExport.Build(Table, [Nulls], DelimitedExport.ClipboardSeparator);

        Assert.StartsWith("ID\tNAME\tBETRAG", export.Text);
    }

    [Fact]
    public void Incomplete_lobs_are_left_out_with_a_warning()
    {
        var longClob = Row(3m, null, null, null, null, null, new LobValue(new string('x', 200), 5000), new LobValue(null, 10), null);

        var csv = DelimitedExport.Build(Table, [Full, longClob], DelimitedExport.CsvSeparator);
        var insert = InsertExport.Build(Table, [Full, longClob]);

        Assert.Equal(
            ["BILD (BLOB): 2 Werte nicht exportiert – nur die Länge geladen.", "NOTIZ (CLOB): 1 Wert nicht exportiert – nur die Vorschau geladen."],
            csv.Warnings);
        Assert.Equal(csv.Warnings, insert.Warnings);
        Assert.Contains("NULL /* CLOB (5.000 Zeichen) nicht exportiert */", insert.Text);
    }

    [Fact]
    public void Insert_script_has_exact_literals()
    {
        var export = InsertExport.Build(Table, [Full]);

        var insert = export.Text.Split("\r\n").Single(l => l.StartsWith("INSERT", StringComparison.Ordinal));
        Assert.Equal(
            "INSERT INTO \"APP\".\"KUNDEN\" (\"ID\", \"NAME\", \"BETRAG\", \"DATUM\", \"TS\", \"GUID\", \"NOTIZ\", \"BILD\", \"TITEL\") VALUES (" +
            "1234, 'O''Brien; \"Ltd\"', 1234.5, TO_DATE('2026-10-01 13:45:07', 'YYYY-MM-DD HH24:MI:SS'), " +
            "TO_TIMESTAMP('2026-10-01 13:45:07.1234560', 'YYYY-MM-DD HH24:MI:SS.FF7'), HEXTORAW('CAFE'), 'kurz', " +
            "NULL /* BLOB (2.048 Bytes) nicht exportiert */, N'Grüße');",
            insert);
    }

    [Fact]
    public void Insert_script_header_names_the_source_and_warns_about_identity_and_ampersand()
    {
        var export = InsertExport.Build(Table, [Row(1m, "A & B", null, null, null, null, null, null, null)]);

        var lines = export.Text.Split("\r\n");
        Assert.Equal("-- 1 Zeile aus \"APP\".\"KUNDEN\" (FerretSharp-Export)", lines[0]);
        Assert.Contains(lines, l => l.Contains("SET DEFINE OFF", StringComparison.Ordinal));
        Assert.Contains("-- ID ist eine Identity-Spalte (BY DEFAULT): Das Skript übernimmt die Werte, ihre Sequenz zählt dabei nicht weiter.", lines);
    }

    /// <summary>Oracle rejects any value for an identity GENERATED ALWAYS (ORA-32795) or a virtual column (ORA-54013).</summary>
    [Fact]
    public void Insert_script_leaves_out_columns_oracle_fills_itself()
    {
        var table = new TableDetails(
            new TableSummary("APP", "LAGER", TableKind.Table),
            [
                Col("ID", "NUMBER", identity: true) with { IdentityAlways = true }, Col("NAME", "VARCHAR2"),
                Col("NAME_GROSS", "VARCHAR2") with { IsVirtual = true, Default = "UPPER(\"NAME\")" }, Col("MENGE", "NUMBER"),
            ],
            ["ID"], [], false);

        var export = InsertExport.Build(table, [Row(7m, "Regal", "REGAL", 3m), Row(8m, null, null, null)]);

        Assert.Equal(
            [
                "-- 2 Zeilen aus \"APP\".\"LAGER\" (FerretSharp-Export)",
                "-- ID weggelassen: Identity-Spalte GENERATED ALWAYS, Oracle vergibt neue Werte.",
                "-- Neue Schlüssel: Verweise auf die alten Werte von ID ziehen nicht mit.",
                "-- NAME_GROSS weggelassen: virtuelle Spalte, Oracle berechnet sie.",
                "INSERT INTO \"APP\".\"LAGER\" (\"NAME\", \"MENGE\") VALUES ('Regal', 3);",
                "INSERT INTO \"APP\".\"LAGER\" (\"NAME\", \"MENGE\") VALUES (NULL, NULL);",
                "",
            ],
            export.Text.Split("\r\n"));
        Assert.Empty(export.Warnings);
    }

    [Fact]
    public void A_table_of_only_an_always_identity_gets_default()
    {
        var table = new TableDetails(
            new TableSummary("APP", "NUMMERN", TableKind.Table), [Col("ID", "NUMBER", identity: true) with { IdentityAlways = true }], ["ID"], [], false);

        var export = InsertExport.Build(table, [Row(1m), Row(2m)]);

        Assert.Equal(
            [
                "-- 2 Zeilen aus \"APP\".\"NUMMERN\" (FerretSharp-Export)",
                "-- ID bekommt DEFAULT: Identity-Spalte GENERATED ALWAYS, Oracle vergibt neue Werte.",
                "-- Neue Schlüssel: Verweise auf die alten Werte von ID ziehen nicht mit.",
                "INSERT INTO \"APP\".\"NUMMERN\" (\"ID\") VALUES (DEFAULT);",
                "INSERT INTO \"APP\".\"NUMMERN\" (\"ID\") VALUES (DEFAULT);",
                "",
            ],
            export.Text.Split("\r\n"));
    }

    /// <summary>Second review of the fix: a SQL editor result of only virtual columns gave <c>INSERT INTO t () VALUES ()</c>.</summary>
    [Fact]
    public void Only_virtual_columns_give_no_statement()
    {
        var table = new TableDetails(
            new TableSummary("APP", "LAGER", TableKind.Table), [Col("NAME_GROSS", "VARCHAR2") with { IsVirtual = true }], [], [], false);

        var export = InsertExport.Build(table, [Row("A"), Row("B")]);

        Assert.Equal(
            [
                "-- 0 Zeilen aus \"APP\".\"LAGER\" (FerretSharp-Export)",
                "-- NAME_GROSS weggelassen: virtuelle Spalte, Oracle berechnet sie.",
                "-- Keine Spalte nimmt einen Wert an: Das Skript enthält keine Statements.",
                "",
            ],
            export.Text.Split("\r\n"));
        Assert.Equal(0, export.Rows);
    }

    /// <summary>Review of the fix: a SQL editor result knew no identity, so "Copy as INSERT" there still wrote it.</summary>
    [Fact]
    public void A_query_result_takes_identity_virtual_and_key_from_the_table_it_writes_into()
    {
        var table = new TableDetails(
            new TableSummary("APP", "LAGER", TableKind.Table),
            [
                Col("ID", "NUMBER", identity: true) with { IdentityAlways = true }, Col("NAME", "VARCHAR2"),
                Col("NAME_GROSS", "VARCHAR2") with { IsVirtual = true },
            ],
            ["ID"], [], false);
        var result = new TableDetails(
            new TableSummary("", "", TableKind.Table), [Col("ID", "NUMBER"), Col("NAME_GROSS", "VARCHAR2"), Col("KURZ", "VARCHAR2")], [], [], false);

        var target = InsertExport.ForTable(result, table);

        Assert.Equal(table.Table, target.Table.Table);
        Assert.Equal(["ID"], target.Table.PrimaryKey);
        Assert.True(target.Table.Columns[0] is { IsIdentity: true, IdentityAlways: true });
        Assert.True(target.Table.Columns[1].IsVirtual);
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A7: <c>SELECT ROWID, NAME, NETTO AS PREIS, COUNT("ID"), NAME FROM LAGER</c> gave a script
    /// that did not run (ORA-01733, ORA-00904, ORA-00957), or threw on the quotes; NETTO went into PREIS without a word.
    /// </summary>
    [Fact]
    public void A_query_result_writes_only_what_the_table_has_once_and_names_the_rest()
    {
        var table = new TableDetails(
            new TableSummary("APP", "LAGER", TableKind.Table), [Col("NAME", "VARCHAR2"), Col("PREIS", "NUMBER"), Col("NETTO", "NUMBER")], [], [], false);
        var result = new TableDetails(new TableSummary("APP", "X", TableKind.View),
            [Col("ROWID", "ROWID"), Col("NAME", "VARCHAR2"), Col("PREIS", "NUMBER"), Col("COUNT(\"ID\")", "NUMBER"), Col("NAME", "VARCHAR2")], [], [], false);
        SqlColumnOrigin?[] origins = [null, new(null, "LAGER", "NAME"), new(null, "LAGER", "NETTO"), null, new(null, "LAGER", "NAME")];

        var export = InsertExport.Build(InsertExport.ForTable(result, table, origins), [Row("AAA", "Regal", 5m, 1m, "Regal")]);

        Assert.Equal(
            [
                "-- 1 Zeile aus \"APP\".\"LAGER\" (FerretSharp-Export)",
                "-- ROWID weggelassen: LAGER hat keine Spalte dieses Namens.",
                "-- COUNT(\"ID\") weggelassen: LAGER hat keine Spalte dieses Namens.",
                "-- NAME weggelassen: Eine Spalte dieses Namens steht schon davor.",
                "-- PREIS bekommt die Werte von NETTO, so wie die Abfrage sie benennt.",
                "INSERT INTO \"APP\".\"LAGER\" (\"NAME\", \"PREIS\") VALUES ('Regal', 5);",
                "",
            ],
            export.Text.Split("\r\n"));
        Assert.Equal(3, export.Warnings.Count); // the notice says it too
        Assert.Contains("COUNT", InsertExport.Build(InsertExport.ForTable(result, result), []).Text, StringComparison.Ordinal); // without the table's structure
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A1, A5, A6: SQL*Plus ended the statement at the <c>;</c> before the line break and ran
    /// the next line of the value (measured: it emptied another table), left out lines over 4,999 characters and refused text
    /// over 4,000 bytes.
    /// </summary>
    [Fact]
    public void No_value_reaches_into_the_lines_of_the_script()
    {
        var table = new TableDetails(new TableSummary("APP", "TEXTE", TableKind.Table), [Col("A", "VARCHAR2"), Col("B", "NVARCHAR2"), Col("J", "JSON"), Col("X", "XMLTYPE"),
            Col("L", "LONG"), Col("R", "RAW"), Col("LR", "LONG RAW")], [], [], false);
        var emoji = string.Concat(Enumerable.Repeat("x\U0001F600", 700)); // a piece of 1,000 characters would end inside one

        var export = InsertExport.Build(table, [Row("erledigt;\nDELETE FROM KUNDEN;\r\n\n/\n", "a\0b", new string('j', 9000), new string('<', 5000), new string('l', 4001),
            new byte[2000], new byte[2001]), Row(emoji, null, null, null, null, null, null)]);

        var lines = export.Text.Split("\r\n");
        Assert.All(lines, line => Assert.InRange(line.Length, 0, 3500));
        Assert.All(lines, line => Assert.DoesNotContain(line, c => c is '\n' or '\r' or '\0'));
        Assert.DoesNotContain(lines.SkipLast(1), string.IsNullOrWhiteSpace);
        Assert.Contains("'erledigt;'||CHR(10)||'DELETE FROM KUNDEN;'||CHR(13)||CHR(10)||CHR(10)||'/'||CHR(10), N'a'||NCHR(0)||N'b'", export.Text, StringComparison.Ordinal);
        Assert.Contains("TO_CLOB('jjj", export.Text, StringComparison.Ordinal);
        Assert.Contains("XMLTYPE(TO_CLOB('<<<", export.Text, StringComparison.Ordinal);
        Assert.Contains("NULL /* LONG (4.001 Zeichen) nicht exportiert */", export.Text, StringComparison.Ordinal);
        Assert.Contains("NULL /* LONG RAW (2.001 Bytes) nicht exportiert */", export.Text, StringComparison.Ordinal);
        Assert.Equal(2, export.Warnings.Count);
        Assert.Equal(2, lines.Count(l => l.StartsWith("INSERT", StringComparison.Ordinal)));
        Assert.DoesNotContain("\uD83D'", export.Text, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A8, A11, A37: what the header has to say so the rows arrive as they were.</summary>
    [Fact]
    public void The_header_names_what_the_script_needs()
    {
        var table = new TableDetails(new TableSummary("APP", "R&D", TableKind.Table), [Col("NAME", "VARCHAR2"), Col("AT", "TIMESTAMP(6) WITH LOCAL TIME ZONE"),
            Col("O", "X*/);DELETE FROM KUNDEN;--")], [], [], false);
        var rows = new[] { Row("Müller", new DateTime(2026, 1, 1), new NotNullMarker("X*/);DELETE FROM KUNDEN;--")) };

        var file = InsertExport.Build(table, rows, file: true).Text;

        Assert.Contains("SET DEFINE OFF", file, StringComparison.Ordinal); // an & in the name asks for a variable as well
        Assert.Contains("NLS_LANG=.AL32UTF8", file, StringComparison.Ordinal);
        Assert.Contains("ALTER SESSION SET TIME_ZONE", file, StringComparison.Ordinal);
        Assert.Contains("NULL /* X* /);DELETE FROM KUNDEN;-- (", file, StringComparison.Ordinal); // the name does not end the comment
        Assert.DoesNotContain("NLS_LANG", InsertExport.Build(table, rows).Text, StringComparison.Ordinal); // the clipboard holds characters
    }

    /// <summary>Review of R8: a quoted name with a line break left the rest of the header as an executable line.</summary>
    [Fact]
    public void A_name_with_a_line_break_stays_a_comment_in_the_header()
    {
        var table = new TableDetails(new TableSummary("APP", "K\nDROP TABLE X", TableKind.Table), [Col("I\r\nD", "NUMBER", identity: true)], [], [], false);

        var export = InsertExport.Build(table, [Row(1m)]);

        var header = export.Text.Split("\r\n").TakeWhile(l => !l.StartsWith("INSERT", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, header.Count);
        Assert.All(header, line => Assert.StartsWith("-- ", line));
    }

    [Fact]
    public void Cell_text_is_the_full_value_not_the_display_text()
    {
        var text = Col("T", "VARCHAR2");
        var longText = new string('x', 1500) + "\r\nZeile 2";
        var raw = Col("R", "RAW");
        var bytes = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();

        Assert.EndsWith(" …", CellFormatter.Format(text, longText));
        Assert.Equal(longText, DelimitedExport.CellText(text, longText).Text);
        Assert.Equal("1234,5", DelimitedExport.CellText(Col("N", "NUMBER"), 1234.5m).Text);
        Assert.Equal("1.234,5", CellFormatter.Format(Col("N", "NUMBER"), 1234.5m));
        Assert.Equal(Convert.ToHexString(bytes), DelimitedExport.CellText(raw, bytes).Text);
        Assert.Equal("", DelimitedExport.CellText(text, null).Text);
        Assert.Empty(DelimitedExport.CellText(text, "a").Warnings);
    }

    [Fact]
    public void Cell_text_of_a_previewed_lob_is_left_out_with_a_warning()
    {
        var copy = DelimitedExport.CellText(Col("NOTIZ", "CLOB"), new LobValue(new string('x', 200), 5000));

        Assert.Equal("", copy.Text);
        Assert.Equal(["NOTIZ (CLOB): 1 Wert nicht exportiert – nur die Vorschau geladen."], copy.Warnings);
    }

    [Fact]
    public void Special_values_become_oracle_literals()
    {
        var warnings = new ExportWarnings();

        Assert.Equal("BINARY_DOUBLE_NAN", InsertExport.Literal(Col("D", "BINARY_DOUBLE"), double.NaN, warnings));
        Assert.Equal("BINARY_DOUBLE_INFINITY", InsertExport.Literal(Col("D", "BINARY_DOUBLE"), double.PositiveInfinity, warnings));
        Assert.Equal("-BINARY_FLOAT_INFINITY", InsertExport.Literal(Col("F", "BINARY_FLOAT"), float.NegativeInfinity, warnings));
        Assert.Equal("1.5d", InsertExport.Literal(Col("D", "BINARY_DOUBLE"), 1.5d, warnings));
        Assert.Equal("12345678901234567890123456789012345678", InsertExport.Literal(Col("N", "NUMBER"), new BigNumber("12345678901234567890123456789012345678"), warnings));
        Assert.Equal("TRUE", InsertExport.Literal(Col("B", "BOOLEAN"), true, warnings));
        Assert.Equal("EMPTY_CLOB()", InsertExport.Literal(Col("C", "CLOB"), new LobValue("", 0), warnings));
        Assert.Equal("TO_DSINTERVAL('+01 02:03:04.000000')", InsertExport.Literal(Col("I", "INTERVAL DAY(2) TO SECOND(6)"), "+01 02:03:04.000000", warnings));
        Assert.Empty(warnings.ToList());
    }

    /// <summary>
    /// Review 3.44.0, A12: TIMESTAMP(8) and (9) are read as DateTime (100 ns); only the IN list said so, the INSERT script
    /// ("reproduces them exactly"), CSV and Excel cut silently. Once per column; a TIMESTAMP(6) says nothing.
    /// </summary>
    [Fact]
    public void Exports_of_a_finer_timestamp_say_its_fractions_are_cut()
    {
        var fine = new ColumnInfo("ZEIT", "TIMESTAMP(9)", null, false, null, 9, true, false, null, 0);
        var plain = new ColumnInfo("ZEIT6", "TIMESTAMP(6)", null, false, null, 6, true, false, null, 0);
        var value = new DateTime(2026, 10, 1, 13, 45, 7).AddTicks(1234567);
        var expected = "ZEIT (TIMESTAMP(9)): Die Werte werden auf 7 Nachkommastellen gelesen – feinere Bruchteile fehlen im Export.";

        var insert = new ExportWarnings();
        InsertExport.Literal(fine, value, insert);
        InsertExport.Literal(fine, value, insert);
        InsertExport.Literal(plain, value, insert);
        Assert.Equal([expected], insert.ToList());

        var csv = new ExportWarnings();
        ExportNotation.Text(fine, new DateTimeOffset(value, TimeSpan.FromHours(2)), csv);
        Assert.Equal([expected], csv.ToList());
        Assert.Empty(csv.ToList(fractions: false)); // the IN list words it itself
    }
}
