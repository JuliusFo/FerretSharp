using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Data;

public class EditingTests
{
    private static ColumnInfo Col(string name, string type, int? length = null, bool charSemantics = true, int? precision = null, int? scale = null,
        bool nullable = true, bool identity = false, bool isVirtual = false) =>
        new(name, type, length, charSemantics, precision, scale, nullable, identity, null, 0, IsVirtual: isVirtual);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [
            Col("ID", "NUMBER", precision: 10, scale: 0, nullable: false),
            Col("NAME", "VARCHAR2", 10, nullable: false),
            Col("KZ", "CHAR", 3, charSemantics: false),
            Col("BETRAG", "NUMBER", precision: 6, scale: 2),
            Col("DATUM", "DATE"),
            Col("TS", "TIMESTAMP(6)", scale: 6),
            Col("DATEN", "RAW", 4),
            Col("NOTIZ", "CLOB"),
            Col("LFD", "NUMBER", identity: true),
            Col("GROSS", "VARCHAR2", 10, isVirtual: true),
        ],
        ["ID"], [], false);

    private static ColumnInfo C(string name) => Kunden.Columns.Single(c => c.Name == name);

    private static int I(string name) => Kunden.Columns.ToList().FindIndex(c => c.Name == name);

    private static RowData Row(decimal id, string name, decimal? betrag = null) =>
        new(new RowKey.PrimaryKey([id]), [id, name, null, betrag, null, null, null, null, 1m, name.ToUpperInvariant()]);

    // ---------- OracleTypeMapper ----------

    [Theory]
    [InlineData("BETRAG", "1234,5", 1234.5)]
    [InlineData("BETRAG", "1.234,50", 1234.5)]
    [InlineData("BETRAG", "1234.5", 1234.5)]
    [InlineData("ID", "4711", 4711)]
    [InlineData("ID", "324.322", 324322)] // a whole-number column: thousands separators as the grid shows them (feedback 2026-12-10)
    [InlineData("ID", "1.000", 1000)] // before 1: the grid shows 1000 that way (code review K2)
    public void Numbers_are_parsed_german_or_invariant(string column, string text, double expected) =>
        Assert.Equal((decimal)expected, OracleTypeMapper.Parse(C(column), text).Value);

    /// <summary>R11 A10: FLOAT(p) and NUMBER(p,-s) rounded silently, NUMBER(3,5) refused every value.</summary>
    [Theory]
    [InlineData("FLOAT", 10, null, "123456", "Höchstens 4 gültige Stellen (FLOAT(10))")]
    [InlineData("FLOAT", 10, null, "123500", null)]
    [InlineData("FLOAT", 10, null, "0,001234", null)]
    [InlineData("NUMBER", 5, -2, "12345", "Nur Vielfache von 100 (NUMBER(5,-2))")]
    [InlineData("NUMBER", 5, -2, "1234500", null)]
    [InlineData("NUMBER", 5, -2, "123450000", "Zu groß: höchstens 7 Stellen vor dem Komma")]
    [InlineData("NUMBER", 3, 5, "0,00123", null)]
    [InlineData("NUMBER", 3, 5, "0,0123", "Nur Werte kleiner als {0} (NUMBER(3,5))")]
    [InlineData("NUMBER", 3, 5, "0,000123", "Höchstens 5 Nachkommastellen")]
    [InlineData("NUMBER", 5, 40, "1", "Zahlen mit mehr als 28 Stellen")] // beyond what a decimal holds: said, not an OverflowException (3.84.0 write path, A28)
    [InlineData("NUMBER", 5, -40, "1", "Zahlen mit mehr als 28 Stellen")]
    [InlineData("NUMBER", 5, 40, "0", null)]
    public void Numbers_that_oracle_would_round_or_refuse_are_explained(string type, int precision, int? scale, string text, string? message)
    {
        var parsed = OracleTypeMapper.Parse(Col("N", type, precision: precision, scale: scale), text);

        if (message is null)
        {
            Assert.True(parsed.IsValid, parsed.Error);
        }
        else
        {
            // The limit is a number in the machine's culture, as the code formats it: "0,01" here, "0.01" under Linux.
            Assert.StartsWith(string.Format(System.Globalization.CultureInfo.CurrentCulture, message, 0.01m), parsed.Error);
        }
    }

    [Theory]
    [InlineData("BETRAG", "1,234", "Höchstens 2 Nachkommastellen")]
    [InlineData("BETRAG", "12345", "höchstens 4 Stellen vor dem Komma")]
    [InlineData("ID", "1,5", "nur ganze Zahlen")]
    [InlineData("ID", "1.5", "nur ganze Zahlen")] // no group of three: a decimal point, as before
    [InlineData("BETRAG", "1.234", "Höchstens 2 Nachkommastellen")] // a column with decimals: the dot stays a decimal point
    [InlineData("BETRAG", "zwölf", "keine Zahl")]
    [InlineData("NAME", "", "darf nicht leer sein")]
    [InlineData("NAME", "elf Zeichen", "Zu lang: 11 Zeichen, erlaubt sind 10")]
    [InlineData("KZ", "ÄÖ", "Zu lang: 4 Bytes, erlaubt sind 3")]
    [InlineData("DATUM", "31.02.2026", "kein Datum")]
    [InlineData("DATEN", "XYZ", "kein Hex-Wert")]
    [InlineData("DATEN", "0102030405", "Zu lang: 5 Bytes, erlaubt sind 4")]
    public void Invalid_input_is_explained(string column, string text, string message)
    {
        var parsed = OracleTypeMapper.Parse(C(column), text);

        Assert.False(parsed.IsValid);
        Assert.Contains(message, parsed.Error);
    }

    /// <summary>Deep review 3.84.0 write path, A27, measured: a character beyond the BMP is one in VARCHAR2 and CHAR, two in NVARCHAR2 and NCHAR.</summary>
    [Theory]
    [InlineData("VARCHAR2", 3, true)]
    [InlineData("VARCHAR2", 2, false)]
    [InlineData("NVARCHAR2", 6, true)]
    [InlineData("NVARCHAR2", 5, false)]
    public void Characters_are_counted_as_oracle_does(string type, int length, bool fits)
    {
        const string text = "\U0001F600\U0001F600\U0001F600";
        Assert.Equal(fits, OracleTypeMapper.Parse(Col("T", type, length), text).IsValid);

        // Padded to as many characters: the next write compares with the row as read.
        Assert.Equal(text + new string(' ', 7), WrittenKey.AsStored(Col("T", "CHAR", 10), text));
        Assert.Equal(text + new string(' ', 4), WrittenKey.AsStored(Col("T", "NCHAR", 10), text));
    }

    [Fact]
    public void Empty_is_null_and_dates_timestamps_and_raw_parse()
    {
        Assert.Equal(ParsedValue.Ok(null), OracleTypeMapper.Parse(C("BETRAG"), "  "));
        Assert.Equal(new DateTime(2026, 10, 5, 14, 30, 0), OracleTypeMapper.Parse(C("DATUM"), "05.10.2026 14:30").Value);
        Assert.Equal(new DateTime(2026, 10, 5, 14, 30, 1).AddTicks(1234560), OracleTypeMapper.Parse(C("TS"), "05.10.2026 14:30:01.123456").Value);
        Assert.Equal([0xCA, 0xFE], (byte[])OracleTypeMapper.Parse(C("DATEN"), "0xCAFE").Value!);
        Assert.Equal("  ", OracleTypeMapper.Parse(C("NAME"), "  ").Value); // text keeps its blanks
    }

    [Fact]
    public void Edit_text_is_the_full_value_and_parses_back()
    {
        var long_ = new string('x', 2000) + "\nzweite Zeile";
        var text = Col("T", "VARCHAR2", 4000);
        Assert.Equal(long_, OracleTypeMapper.EditText(text, long_));

        foreach (var (column, value) in new (string, object)[] { ("BETRAG", 1234.5m), ("DATUM", new DateTime(2026, 1, 2, 3, 4, 5)), ("DATEN", new byte[] { 1, 0xAB }) })
        {
            var edit = OracleTypeMapper.EditText(C(column), value);
            Assert.True(OracleTypeMapper.ValuesEqual(value, OracleTypeMapper.Parse(C(column), edit).Value), $"{column}: {edit}");
        }

        Assert.Equal("1234,5", OracleTypeMapper.EditText(C("BETRAG"), 1234.5m));
    }

    private static readonly ColumnInfo Tz = Col("TZ", "TIMESTAMP(6) WITH TIME ZONE", scale: 6);
    private static readonly ColumnInfo Ltz = Col("LTZ", "TIMESTAMP(6) WITH LOCAL TIME ZONE", scale: 6);

    [Theory]
    [InlineData("08.10.2026 12:00:00 +02:00", 2)]
    [InlineData("08.10.2026 12:00:00,5 +02:00", 2)]
    [InlineData("08.10.2026 12:00:00-05:30", -5.5)]
    [InlineData("08.10.2026 12:00 +0530", 5.5)]
    [InlineData("08.10.2026 12:00:00 +2", 2)]
    [InlineData("2026-10-08T12:00:00+02:00", 2)]
    [InlineData("2026-10-08 12:00:00 Z", 0)]
    public void Timestamps_with_time_zone_take_an_offset(string text, double hours)
    {
        var parsed = (DateTimeOffset)OracleTypeMapper.Parse(Tz, text).Value!;

        Assert.Equal(new DateTime(2026, 10, 8, 12, 0, 0), parsed.DateTime.AddTicks(-(parsed.DateTime.Ticks % TimeSpan.TicksPerSecond)));
        Assert.Equal(TimeSpan.FromHours(hours), parsed.Offset);
    }

    [Fact]
    public void Without_an_offset_the_time_zone_of_this_computer_applies()
    {
        var parsed = (DateTimeOffset)OracleTypeMapper.Parse(Tz, "08.10.2026 12:00").Value!;
        Assert.Equal(new DateTime(2026, 10, 8, 12, 0, 0), parsed.DateTime);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 8, 12, 0, 0)), parsed.Offset);

        // A date alone: its "-08" is no offset.
        Assert.Equal(new DateTime(2026, 10, 8), ((DateTimeOffset)OracleTypeMapper.Parse(Tz, "2026-10-08").Value!).DateTime);
    }

    [Theory]
    [InlineData("08.10.2026 12:00 +15:00", "kein Zeitzonen-Offset")]
    [InlineData("08.10.2026 12:00 +02:75", "kein Zeitzonen-Offset")]
    [InlineData("08.10.2026 12:00 Europe/Berlin", "kein Zeitstempel mit Zeitzone")]
    [InlineData("morgen", "kein Zeitstempel mit Zeitzone")]
    public void Invalid_timestamps_with_time_zone_are_explained(string text, string message) =>
        Assert.Contains(message, OracleTypeMapper.Parse(Tz, text).Error);

    [Fact]
    public void Timestamps_with_time_zone_are_editable_bind_and_compare_with_their_offset()
    {
        var table = new TableDetails(new TableSummary("APP", "ZEITEN", TableKind.Table), [Col("ID", "NUMBER", nullable: false), Tz, Ltz], ["ID"], [], false);
        Assert.Null(OracleTypeMapper.NotEditableReason(table, Tz));
        Assert.Null(OracleTypeMapper.NotEditableReason(table, Ltz));
        Assert.Equal(OracleTypeHint.TimeStampTZ, OracleTypes.BindTypeOf(Tz.DataType));
        Assert.Equal(OracleTypeHint.TimeStampLTZ, OracleTypes.BindTypeOf(Ltz.DataType));

        // LOCAL TIME ZONE is a time in the session's time zone, without offset.
        Assert.Equal(new DateTime(2026, 10, 8, 12, 0, 0, 500), OracleTypeMapper.Parse(Ltz, "08.10.2026 12:00:00,5").Value);

        var berlin = new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.FromHours(2));
        Assert.True(OracleTypeMapper.ValuesEqual(berlin, new DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.FromHours(2))));
        Assert.False(OracleTypeMapper.ValuesEqual(berlin, berlin.ToOffset(TimeSpan.Zero))); // same instant, another value

        // The edit text and the display parse back to the same value.
        var value = new DateTimeOffset(new DateTime(2026, 10, 8, 12, 0, 0).AddTicks(1234560), TimeSpan.FromHours(-5));
        Assert.Equal(value, OracleTypeMapper.Parse(Tz, OracleTypeMapper.EditText(Tz, value)).Value);
        Assert.Equal(value, OracleTypeMapper.Parse(Tz, CellFormatter.Format(Tz, value)!).Value);
        Assert.Equal("08.10.2026 12:00:00,123456 -05:00", CellFormatter.Format(Tz, value));
    }

    [Fact]
    public void A_timestamp_typed_as_the_grid_shows_it_parses()
    {
        var value = new DateTime(2026, 10, 7, 9, 52, 50).AddTicks(756630);
        var shown = CellFormatter.Format(C("TS"), value)!;

        Assert.Equal("07.10.2026 09:52:50,075663", shown);
        Assert.Equal(value, OracleTypeMapper.Parse(C("TS"), shown).Value);
        Assert.Equal(new DateTime(2026, 10, 8, 12, 0, 0, 500), OracleTypeMapper.Parse(C("TS"), "08.10.2026 12:00:00,5").Value);
    }

    [Theory]
    [InlineData("NAME", null)]
    [InlineData("ID", null)] // the primary key too (ADR 0007 addendum)
    [InlineData("NOTIZ", null)] // whole value in the LOB editor
    [InlineData("LFD", "Identity")]
    [InlineData("GROSS", "Virtuelle Spalte")]
    public void Editable_columns(string column, string? reason)
    {
        var actual = OracleTypeMapper.NotEditableReason(Kunden, C(column));
        if (reason is null)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.Contains(reason, actual);
        }
    }

    [Fact]
    public void Special_types_are_not_editable() =>
        Assert.Contains("lässt sich hier nicht bearbeiten", OracleTypeMapper.NotEditableReason(Kunden, Col("X", "XMLTYPE")));

    [Fact]
    public void Views_and_tables_without_key_are_read_only()
    {
        var view = Kunden with { Table = new TableSummary("APP", "V", TableKind.View), PrimaryKey = [] };
        Assert.Contains("nur lesbar", OracleTypeMapper.NotEditableReason(view, C("NAME")));
    }

    [Fact]
    public void Bind_types_follow_the_column()
    {
        Assert.Equal(OracleTypeHint.Char, OracleTypes.BindTypeOf(C("KZ").DataType));
        Assert.Equal(OracleTypeHint.TimeStamp, OracleTypes.BindTypeOf(C("TS").DataType));
        Assert.Equal(OracleTypeHint.NVarchar2, OracleTypes.BindTypeOf(Col("N", "NVARCHAR2", 5).DataType));
    }

    // ---------- ChangeTracker ----------

    [Fact]
    public void Editing_a_cell_makes_a_pending_update_and_editing_back_removes_it()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller", 10m);

        var result = tracker.SetValue(row, I("BETRAG"), "12,5");

        Assert.True(result.IsValid);
        var change = tracker.Find(row.Key)!;
        Assert.Equal(12.5m, change.ValueOf(I("BETRAG")));
        Assert.Equal(ChangeStage.Pending, change.StageOf(I("BETRAG")));
        Assert.Null(change.StageOf(I("NAME")));
        Assert.Equal(1, tracker.PendingCount);

        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal(OperationKind.Update, update.Kind);
        Assert.Equal(12.5m, update.Values[I("BETRAG")]);
        Assert.Equal(10m, update.Expected[I("BETRAG")]);

        tracker.SetValue(row, I("BETRAG"), "10,00");
        Assert.Null(tracker.Find(row.Key));
        Assert.Empty(tracker.PendingOperations());
    }

    [Fact]
    public void Pending_changes_of_columns_count_their_values_deletes_and_new_rows_but_not_what_is_written()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Müller", 10m), I("BETRAG"), "20");
        tracker.SetValue(Row(2, "Meier"), I("NAME"), "Maier");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>()); // written: the database has them
        tracker.SetValue(Row(3, "Schulz"), I("BETRAG"), "5");
        tracker.Delete(Row(4, "Weber"));

        Assert.Equal(2, tracker.PendingIn([I("BETRAG")])); // row 3 and the deleted row 4
        Assert.Equal(1, tracker.PendingIn([I("NAME")]));

        tracker.AddRow();
        Assert.Equal(3, tracker.PendingIn([I("BETRAG"), I("NAME")]));
    }

    /// <summary>
    /// Review WP-94, 1: a PL/SQL block ended the transaction – committed or rolled back, nobody knows. Written changes are no
    /// longer tracked (never pending again: rows twice); pending edits stay where the row was only updated, and compare
    /// with the values as loaded; with an inserted or deleted row they go and are counted.
    /// </summary>
    [Fact]
    public void After_a_transaction_ended_outside_written_changes_are_forgotten_and_pending_edits_of_updated_rows_stay()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Müller", 10m), I("BETRAG"), "20");
        tracker.SetValue(Row(2, "Meier", 10m), I("BETRAG"), "30");
        tracker.Delete(Row(4, "Weber"));
        var inserted = tracker.AddRow();
        tracker.SetValue(inserted, I("ID"), "7");
        tracker.SetValue(inserted, I("NAME"), "Neu");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [inserted.Id] = new RowKey.PrimaryKey([7m]) });
        tracker.SetValue(Row(2, "Meier", 30m), I("NAME"), "Maier"); // pending on top of a written update
        tracker.SetValue(new RowData(new RowKey.PrimaryKey([7m]), [7m, "Neu", null, null, null, null, null, null, 1m, "NEU"]), I("BETRAG"), "1");
        tracker.SetValue(Row(5, "Schulz"), I("NAME"), "Schultz");
        var fresh = tracker.AddRow();

        var dropped = tracker.ForgetFlushed();

        Assert.Equal(1, dropped); // the edit of the inserted row 7
        Assert.Equal(0, tracker.FlushedCount);
        Assert.Equal(3, tracker.PendingCount); // rows 2 and 5, the new row not inserted
        var meier = tracker.Changes.Single(c => Equals(c.Key, new RowKey.PrimaryKey([2m])));
        Assert.Equal([I("NAME")], meier.PendingColumns);
        Assert.Equal(10m, meier.ExpectedOf(I("BETRAG"))); // as loaded: the write finds a conflict if the block committed 30
        Assert.Same(fresh, Assert.Single(tracker.NewRows));
    }

    [Fact]
    public void Invalid_or_not_editable_input_changes_nothing()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");

        Assert.False(tracker.SetValue(row, I("LFD"), "2").IsValid);
        Assert.False(tracker.SetValue(row, I("BETRAG"), "abc").IsValid);
        Assert.False(tracker.HasChanges);
    }

    [Fact]
    public void After_flush_the_flushed_value_is_what_the_next_update_expects()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller", 10m);
        tracker.SetValue(row, I("BETRAG"), "20");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        var change = tracker.Find(row.Key)!;
        Assert.Equal(ChangeStage.Flushed, change.StageOf(I("BETRAG")));
        Assert.Equal(0, tracker.PendingCount);
        Assert.Equal(1, tracker.FlushedCount);

        tracker.SetValue(row, I("BETRAG"), "30");
        Assert.Equal(20m, Assert.Single(tracker.PendingOperations()).Expected[I("BETRAG")]);

        tracker.SetValue(row, I("BETRAG"), "20"); // back to the flushed value: nothing pending
        Assert.Empty(tracker.PendingOperations());
        Assert.Equal(ChangeStage.Flushed, change.StageOf(I("BETRAG")));
    }

    [Fact]
    public void Delete_replaces_pending_edits_and_revert_undoes_it()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller");
        tracker.SetValue(row, I("NAME"), "Meier");

        tracker.Delete(row);

        var delete = Assert.Single(tracker.PendingOperations());
        Assert.Equal(OperationKind.Delete, delete.Kind);
        Assert.False(tracker.SetValue(row, I("NAME"), "X").IsValid);

        tracker.Revert(row.Key);
        Assert.False(tracker.HasChanges);
    }

    [Fact]
    public void A_delete_and_an_update_by_rowid_expect_the_whole_row_an_update_by_key_its_columns()
    {
        // R11 A2: a ROWID can belong to another row by now; the grid's own types are compared, not the LOB preview.
        var comparable = new[] { "ID", "NAME", "KZ", "BETRAG", "DATUM", "TS", "DATEN", "LFD", "GROSS" }.Select(I);
        var byKey = new ChangeTracker(Kunden);
        var row = Row(1, "Müller", 10m);
        byKey.Delete(row);
        Assert.Equal(comparable, Assert.Single(byKey.PendingOperations()).Expected.Keys.Order());

        byKey.Revert(row.Key);
        byKey.SetValue(row, I("BETRAG"), "20");
        Assert.Equal([I("BETRAG")], Assert.Single(byKey.PendingOperations()).Expected.Keys);

        var byRowId = new ChangeTracker(Kunden);
        var unkeyed = new RowData(new RowKey.RowId("AAAX"), row.Values);
        byRowId.SetValue(unkeyed, I("BETRAG"), "20");
        var update = Assert.Single(byRowId.PendingOperations());
        Assert.Equal(comparable, update.Expected.Keys.Order());
        Assert.Equal("Müller", update.Expected[I("NAME")]);
    }

    /// <summary>Code review of the write path leftovers: by ROWID the LOB the user changed was the one column never compared.</summary>
    [Fact]
    public void An_update_by_rowid_expects_the_lob_it_changes_too()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = new RowData(new RowKey.RowId("AAAX"), Row(1, "Müller", 10m).Values);
        tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "neu");

        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal("alt", update.Expected[I("NOTIZ")]);
        Assert.Equal("Müller", update.Expected[I("NAME")]); // and still the row around it

        var batch = tracker.MarkFlushed([update], new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(batch);
        Assert.Equal("alt", Assert.Single(tracker.PendingOperations(batch)).Expected[I("NOTIZ")]); // a redo asks as well
    }

    [Fact]
    public void A_row_written_in_this_transaction_is_not_compared_whole_again()
    {
        // It is locked since the write: nobody else changed it, and a trigger's value not read back would look like a change.
        var tracker = new ChangeTracker(Kunden);
        var row = new RowData(new RowKey.RowId("AAAX"), Row(1, "Müller", 10m).Values);
        tracker.SetValue(row, I("BETRAG"), "20");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        tracker.SetValue(row, I("NAME"), "Meier");
        Assert.Equal([I("NAME")], Assert.Single(tracker.PendingOperations()).Expected.Keys);

        tracker.Revert(row.Key);
        tracker.Delete(row);
        Assert.Empty(Assert.Single(tracker.PendingOperations()).Expected);
    }

    [Fact]
    public void New_rows_insert_only_filled_columns_and_vanish_when_deleted_before_flush()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = tracker.AddRow();
        Assert.True(tracker.SetValue(row, I("ID"), "7").IsValid); // key editable in a new row
        Assert.True(tracker.SetValue(row, I("NAME"), "").IsValid); // empty allowed while filling in
        tracker.SetValue(row, I("BETRAG"), "1,5");

        var insert = Assert.Single(tracker.PendingOperations());
        Assert.Equal(OperationKind.Insert, insert.Kind);
        Assert.Equal([I("ID"), I("BETRAG")], insert.Values.Keys.Order());

        tracker.Delete(row);
        Assert.Empty(tracker.PendingOperations());
        Assert.False(tracker.HasChanges);
    }

    [Fact]
    public void Inserted_row_is_tracked_by_its_new_key_and_updated_without_concurrency_check()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = tracker.AddRow();
        tracker.SetValue(row, I("ID"), "7");
        tracker.SetValue(row, I("NAME"), "Neu");
        var key = new RowKey.PrimaryKey([7m]);

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [row.Id] = key });

        Assert.Empty(tracker.NewRows);
        Assert.Same(row, tracker.Find(key));
        Assert.Equal(ChangeStage.Flushed, row.StageOf(I("NAME")));

        var loaded = new RowData(key, [7m, "Neu", null, null, null, null, null, null, 2m, "NEU"]);
        tracker.SetValue(loaded, I("NAME"), "Neuer");
        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal(OperationKind.Update, update.Kind);
        Assert.Empty(update.Expected);
    }

    [Fact]
    public void A_value_typed_while_a_write_runs_stays_pending()
    {
        // Review 3.31.0, A3: the insert marked every value pending at its end as written – also one typed meanwhile.
        var tracker = new ChangeTracker(Kunden);
        var row = tracker.AddRow();
        tracker.SetValue(row, I("ID"), "7");
        tracker.SetValue(row, I("NAME"), ""); // NULL: left out of the INSERT (defaults apply), but covered by it
        var existing = Row(1, "Müller");
        tracker.SetValue(existing, I("NAME"), "Meier");
        var operations = tracker.PendingOperations();

        tracker.SetValue(row, I("BETRAG"), "5");
        tracker.SetValue(existing, I("BETRAG"), "6");
        var key = new RowKey.PrimaryKey([7m]);
        tracker.MarkFlushed(operations, new Dictionary<Guid, RowKey> { [row.Id] = key });

        Assert.Equal([ChangeStage.Flushed, ChangeStage.Flushed, ChangeStage.Pending], new[] { "ID", "NAME", "BETRAG" }.Select(c => row.StageOf(I(c))));
        Assert.Equal(ChangeStage.Pending, tracker.Find(existing.Key)!.StageOf(I("BETRAG")));
        var next = tracker.PendingOperations();
        Assert.All(next, o => Assert.Equal(OperationKind.Update, o.Kind));
        Assert.Equal(5m, next.Single(o => o.Key.Equals(key)).Values[I("BETRAG")]);
        Assert.Equal(6m, next.Single(o => o.Key.Equals(existing.Key)).Values[I("BETRAG")]);
    }

    [Fact]
    public void Operations_come_as_deletes_then_updates_then_inserts()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.AddRow();
        tracker.SetValue(Row(1, "A"), I("NAME"), "B");
        tracker.Delete(Row(2, "C"));

        Assert.Equal([OperationKind.Delete, OperationKind.Update, OperationKind.Insert], tracker.PendingOperations().Select(o => o.Kind));
    }

    [Fact]
    public void Undoing_a_flush_makes_its_changes_pending_again()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller", 10m);
        var deleted = Row(2, "Weg");
        tracker.SetValue(row, I("BETRAG"), "20");
        tracker.Delete(deleted);
        var added = tracker.AddRow();
        tracker.SetValue(added, I("ID"), "9");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [added.Id] = new RowKey.RowId("AAA") });
        tracker.SetValue(row, I("NAME"), "Meier"); // edited after the flush: stays pending

        tracker.UndoFlush(batch);

        Assert.Equal(0, tracker.FlushedCount);
        Assert.Equal(
            [OperationKind.Delete, OperationKind.Update, OperationKind.Insert],
            tracker.PendingOperations().Select(o => o.Kind));
        var update = tracker.PendingOperations().Single(o => o.Kind == OperationKind.Update);
        Assert.Equal(20m, update.Values[I("BETRAG")]);
        Assert.Equal("Meier", update.Values[I("NAME")]);
        Assert.Equal(10m, update.Expected[I("BETRAG")]);
        Assert.Same(added, Assert.Single(tracker.NewRows));
        Assert.Equal(RowKey.None.Instance, added.Key);
    }

    [Fact]
    public void Discard_drops_pending_but_keeps_flushed()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Müller", 10m);
        tracker.SetValue(row, I("BETRAG"), "20");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(row, I("NAME"), "Meier");
        tracker.AddRow();

        tracker.DiscardPending();

        Assert.Empty(tracker.PendingOperations());
        Assert.Equal(1, tracker.FlushedCount);
        Assert.Equal(20m, tracker.Find(row.Key)!.ValueOf(I("BETRAG")));
    }

    [Fact]
    public void An_inserted_row_shows_what_the_database_filled_in_and_an_edit_to_null_is_one()
    {
        // Review 3.75.0 write path, A1: the row showed NULL where an identity or default filled it, and setting such a column
        // to NULL was taken for "unchanged" – the default was committed unseen.
        var tracker = new ChangeTracker(Kunden);
        var row = tracker.AddRow();
        tracker.SetValue(row, I("ID"), "7");
        tracker.SetValue(row, I("NAME"), "Neu");
        var key = new RowKey.PrimaryKey([7m]);
        var read = new RowData(key, [7m, "Neu", "NEU", 5m, null, null, null, null, 2m, "NEU"]);

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [row.Id] = key }, new Dictionary<Guid, RowData> { [row.Id] = read });

        Assert.Equal(2m, row.ValueOf(I("LFD")));
        Assert.Equal("NEU", row.ValueOf(I("KZ")));
        tracker.SetValue(read, I("BETRAG"), "");
        var update = Assert.Single(tracker.PendingOperations());
        Assert.Null(update.Values[I("BETRAG")]);
    }

    [Fact]
    public void A_written_row_takes_what_the_next_read_finds_and_gives_it_back_when_the_write_is_taken_back()
    {
        // A1: a trigger rewrote the value and set another column; the grid showed the value typed and the old column.
        var tracker = new ChangeTracker(Kunden);
        var loaded = Row(1, "Alt", 10m);
        tracker.SetValue(loaded, I("NAME"), "neu");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        var change = tracker.Find(loaded.Key)!;

        tracker.Adopt([loaded with { Values = [1m, "NEU", null, 11m, null, null, null, null, 1m, "NEU"] }]);

        Assert.Equal("NEU", change.ValueOf(I("NAME")));
        Assert.Equal(11m, change.ValueOf(I("BETRAG")));
        tracker.SetValue(loaded, I("BETRAG"), "12");
        Assert.Equal(11m, Assert.Single(tracker.PendingOperations()).Expected[I("BETRAG")]);

        tracker.DiscardPending();
        tracker.UndoFlush(batch);
        Assert.Equal(10m, change.ValueOf(I("BETRAG")));
        Assert.Equal("neu", change.ValueOf(I("NAME"))); // pending again, as typed
    }

    [Fact]
    public void A_char_value_is_compared_as_stored_padded_with_blanks()
    {
        // Review 3.75.0 write path, A4: after writing "AB" into a CHAR(3) the next write expected "AB" and the lock read
        // "AB␣" – a conflict "changed by someone else" with oneself; and typing the value shown made a pending change.
        var tracker = new ChangeTracker(Kunden);
        var loaded = new RowData(new RowKey.PrimaryKey([1m]), [1m, "A", "XY ", null, null, null, null, null, 1m, "A"]);

        tracker.SetValue(loaded, I("KZ"), "XY");
        Assert.Empty(tracker.PendingOperations());

        tracker.SetValue(loaded, I("KZ"), "AB");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(loaded, I("KZ"), "CD");
        Assert.Equal("AB ", Assert.Single(tracker.PendingOperations()).Expected[I("KZ")]);
    }

    /// <summary>
    /// Review 3.83.0, A4: columns the grid cannot write back exactly were left out of what a written row goes on with – a TIMESTAMP
    /// WITH TIME ZONE filled by a default showed NULL until the commit, and setting it to NULL was "unchanged"; one set by a
    /// trigger made the next edit a conflict with oneself.
    /// </summary>
    [Fact]
    public void A_written_row_goes_on_with_every_column_the_database_filled()
    {
        var table = Kunden with { Columns = [C("ID"), C("NAME"), Tz, C("NOTIZ"), Col("DAUER", "INTERVAL DAY(2) TO SECOND(6)"), Col("GROSS", "NUMBER")] };
        var at = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(2));
        IReadOnlyList<object?> stored = [7m, "Neu", at, new LobValue("Vorgabe", 7), "+01 00:00:00", new BigNumber("12345678901234567890123456789012")];
        var tracker = new ChangeTracker(table);
        var row = tracker.AddRow();
        tracker.SetValue(row, 0, "7");
        tracker.SetValue(row, 1, "Neu");
        var key = new RowKey.PrimaryKey([7m]);
        var read = new RowData(key, stored);

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [row.Id] = key }, new Dictionary<Guid, RowData> { [row.Id] = read });

        Assert.Equal(stored, Enumerable.Range(0, stored.Count).Select(row.ValueOf));
        tracker.SetValue(read, 2, "");
        Assert.Null(Assert.Single(tracker.PendingOperations()).Values[2]);

        var later = read with { Values = [7m, "Neu", at.AddHours(1), stored[3], stored[4], stored[5]] };
        tracker.DiscardPending();
        tracker.Adopt([later]); // a trigger set it since
        tracker.SetValue(later, 2, "02.10.2026 08:00 +02:00");
        Assert.Equal(at.AddHours(1), Assert.Single(tracker.PendingOperations()).Expected.GetValueOrDefault(2) ?? row.ExpectedOf(2));
    }

    /// <summary>A4: a time with zone is compared as stored too – TIMESTAMP(3) rounds what was typed.</summary>
    [Fact]
    public void A_time_with_zone_is_compared_as_stored()
    {
        var table = Kunden with { Columns = [C("ID"), Col("TZ", "TIMESTAMP(3) WITH TIME ZONE", scale: 3)] };
        var tracker = new ChangeTracker(table);
        var loaded = new RowData(new RowKey.PrimaryKey([1m]), [1m, null]);

        tracker.SetValue(loaded, 1, "01.10.2026 14:30:05,1239 +02:00");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(loaded, 1, "");

        Assert.Equal(new DateTimeOffset(2026, 10, 1, 14, 30, 5, 124, TimeSpan.FromHours(2)), Assert.Single(tracker.PendingOperations()).Expected[1]);
    }

    /// <summary>
    /// A4: a written LOB comes back as preview and length. The whole value stays the reference while they fit – against the
    /// preview alone a change behind it counted as none.
    /// </summary>
    [Fact]
    public void A_written_lob_stays_known_as_a_whole()
    {
        var tracker = new ChangeTracker(Kunden);
        var (first, second) = (new string('a', 300) + "1", new string('a', 300) + "2");
        var row = Row(1, "Anna");
        tracker.SetContent(row, I("NOTIZ"), loaded: null, value: first);
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        var values = row.Values.ToArray();
        values[I("NOTIZ")] = LobValue.FromContent(first);
        var read = row with { Values = values };
        tracker.SetContent(read, I("NOTIZ"), loaded: first, value: second);
        tracker.Adopt([read]); // the grid reads again, e.g. after another write

        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal((second, first), (update.Values[I("NOTIZ")], update.Expected[I("NOTIZ")]));
    }

    /// <summary>R15 review: the value read between two writes stayed the reference after both were taken back – a conflict with itself.</summary>
    [Fact]
    public void A_lob_written_twice_and_taken_back_twice_expects_what_the_database_holds()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Anna");
        tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "eins");
        var first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetContent(row, I("NOTIZ"), loaded: "eins", value: "zwei");
        var second = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        tracker.UndoFlush(second);
        Assert.Equal("eins", Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);
        tracker.UndoFlush(first);

        Assert.Equal("alt", Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);
    }

    /// <summary>
    /// Code review of fix-lob-conflict-without-key: a trigger filled the LOB while another column was written. Read then, its value goes
    /// with that write – as the reference it outlived the undo, and the row conflicted with itself.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)] // the grid has not read the row again yet
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void A_lob_read_after_a_write_goes_with_that_write(bool byRowId, bool readAgain)
    {
        var tracker = new ChangeTracker(Kunden);
        var row = WithLob(byRowId, new LobValue("alt", 3));
        tracker.SetValue(row, I("NAME"), "Anne");
        var write = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        if (readAgain)
        {
            tracker.Adopt([WithLob(byRowId, new LobValue("trigger", 7))]);
        }

        tracker.SetContent(row, I("NOTIZ"), loaded: "trigger", value: "mine");
        Assert.Equal("trigger", Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);

        tracker.UndoFlush(write);

        Assert.True(OracleTypeMapper.ValuesEqual(Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")], "alt"));
    }

    /// <summary>The other side: the write left the LOB alone, so its whole value stays the reference – the preview misses a change behind it.</summary>
    [Fact]
    public void A_lob_a_write_left_alone_is_still_expected_as_a_whole_after_the_undo()
    {
        var text = new string('a', 300);
        var tracker = new ChangeTracker(Kunden);
        var row = WithLob(byRowId: true, LobValue.FromContent(text));
        tracker.SetValue(row, I("NAME"), "Anne");
        var write = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.Adopt([row]);
        tracker.SetContent(row, I("NOTIZ"), loaded: text, value: "mine");

        tracker.UndoFlush(write);

        Assert.Equal(text, Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);
    }

    /// <summary>
    /// Two writes of one row taken back, then the first redone: it locks the row, and from then on every value read counts as this
    /// transaction's own. So it checks what the other write still waits to change, too – else somebody else's value there became the
    /// reference, and the second redo replaced it without asking.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_redo_also_checks_the_columns_a_later_write_taken_back_will_change(bool byRowId)
    {
        var tracker = new ChangeTracker(Kunden);
        var row = WithLob(byRowId, new LobValue("alt", 3));
        tracker.SetValue(row, I("NAME"), "Anne");
        var first = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "neu");
        var second = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.UndoFlush(second);
        tracker.UndoFlush(first);

        var redo = Assert.Single(tracker.PendingOperations(first));

        Assert.Equal([I("NAME")], redo.Values.Keys);
        Assert.Equal(("Anna", "alt"), (redo.Expected[I("NAME")], redo.Expected[I("NOTIZ")]));

        // Written, the row is locked by this transaction: what it holds now is the reference, a trigger's value included.
        tracker.MarkFlushed([redo], new Dictionary<Guid, RowKey>());
        tracker.Adopt([WithLob(byRowId, new LobValue("trigger", 7))]);
        Assert.True(OracleTypeMapper.ValuesEqual(Assert.Single(tracker.PendingOperations(second)).Expected[I("NOTIZ")], "trigger"));
    }

    /// <summary>The same with a delete taken back: once the row counts as written its delete checks nothing, so the redo before it checks the whole row.</summary>
    [Fact]
    public void A_redo_checks_the_whole_row_when_a_delete_taken_back_follows()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Anna");
        tracker.SetValue(row, I("NAME"), "Anne");
        var write = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.Delete(row);
        var delete = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        var checkedByDelete = new ChangeTracker(Kunden);
        checkedByDelete.Delete(row);
        var whole = Assert.Single(checkedByDelete.PendingOperations()).Expected;
        tracker.UndoFlush(delete);
        tracker.UndoFlush(write);

        var redo = Assert.Single(tracker.PendingOperations(write));

        Assert.Equal(OperationKind.Update, redo.Kind);
        Assert.Equal(whole.Keys.Order(), redo.Expected.Keys.Order());
    }

    private static RowData WithLob(bool byRowId, object? lob)
    {
        var values = Row(1, "Anna").Values.ToArray();
        values[I("NOTIZ")] = lob;
        return new RowData(byRowId ? new RowKey.RowId("AAAX") : new RowKey.PrimaryKey([1m]), values);
    }

    // ---------- LOB editor (WP-10) ----------

    private static readonly ColumnInfo Bild = Col("BILD", "BLOB");

    [Fact]
    public void Lob_values_are_checked_as_whole_text_or_bytes()
    {
        Assert.True(OracleTypeMapper.IsLob(C("NOTIZ")));
        Assert.True(OracleTypeMapper.IsLob(Bild));
        Assert.False(OracleTypeMapper.IsLob(C("NAME")));

        Assert.Equal("lang", OracleTypeMapper.CheckContent(C("NOTIZ"), "lang").Value);
        Assert.Equal(ParsedValue.Ok(null), OracleTypeMapper.CheckContent(C("NOTIZ"), "")); // '' is NULL
        Assert.Equal([1, 2], (byte[])OracleTypeMapper.CheckContent(Bild, new byte[] { 1, 2 }).Value!);
        Assert.Contains("erwartet Bytes", OracleTypeMapper.CheckContent(Bild, "text").Error);
        Assert.Contains("NOT NULL", OracleTypeMapper.CheckContent(Col("PFLICHT", "CLOB", nullable: false), null).Error);

        Assert.Equal(OracleTypeHint.Clob, OracleTypes.BindTypeOf(C("NOTIZ").DataType));
        Assert.Equal(OracleTypeHint.NClob, OracleTypes.BindTypeOf(Col("N", "NCLOB").DataType));
        Assert.Equal(OracleTypeHint.Blob, OracleTypes.BindTypeOf(Bild.DataType));
    }

    [Fact]
    public void A_lob_known_by_preview_and_length_equals_the_whole_value_it_starts()
    {
        var text = new string('a', 300);
        var preview = new LobValue(text[..200], 300);

        Assert.True(OracleTypeMapper.ValuesEqual(preview, text));
        Assert.False(OracleTypeMapper.ValuesEqual(preview, text + "b"));
        Assert.False(OracleTypeMapper.ValuesEqual(preview, "b" + text[1..]));
        Assert.True(OracleTypeMapper.ValuesEqual(new LobValue(null, 3), new byte[] { 1, 2, 3 }));
        Assert.Equal(preview, LobValue.FromContent(text));
    }

    [Fact]
    public void Lob_cells_are_not_edited_as_text_but_as_a_whole_against_the_loaded_value()
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Anna") with { Values = [1m, "Anna", null, null, null, null, null, new LobValue("alt", 3), 1m, "ANNA"] };

        Assert.Contains("LOB-Editor", tracker.SetValue(row, I("NOTIZ"), "neu").Error);

        var result = tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "ganz neu");

        Assert.True(result.IsValid);
        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal("ganz neu", update.Values[I("NOTIZ")]);
        Assert.Equal("alt", update.Expected[I("NOTIZ")]); // the whole loaded value, not the preview
        Assert.Equal(OracleTypeHint.Clob, DmlBuilder.Update(Kunden, update.Key, update.Values).Parameters[0].Type);

        tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "alt");
        Assert.Empty(tracker.PendingOperations()); // back to what the database holds
    }

    /// <summary>
    /// Code review R24: opened again, the LOB editor shows the pending text but reads the value of now. Taken as the reference, it hid
    /// what somebody else had written meanwhile, and the write replaced it without asking.
    /// </summary>
    [Theory]
    [InlineData("theirs")] // another length than the grid's preview says
    [InlineData("neu")]
    public void A_pending_lob_edited_again_still_expects_what_it_was_first_edited_on(string theirs)
    {
        var tracker = new ChangeTracker(Kunden);
        var row = Row(1, "Anna") with { Values = [1m, "Anna", null, null, null, null, null, new LobValue("alt", 3), 1m, "ANNA"] };
        tracker.SetContent(row, I("NOTIZ"), loaded: "alt", value: "mine");

        tracker.SetContent(row, I("NOTIZ"), loaded: theirs, value: "mine, longer");
        Assert.Equal("alt", Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);

        tracker.UndoEdit();
        tracker.RedoEdit();
        Assert.Equal("alt", Assert.Single(tracker.PendingOperations()).Expected[I("NOTIZ")]);

        tracker.SetContent(row, I("NOTIZ"), loaded: theirs, value: theirs);
        Assert.Empty(tracker.PendingOperations()); // what the database holds now: nothing to write
    }

    [Fact]
    public void New_rows_take_lob_values_and_empty_means_null()
    {
        var tracker = new ChangeTracker(Kunden);
        var added = tracker.AddRow();
        tracker.SetValue(added, I("ID"), "7");

        Assert.True(tracker.SetContent(added, I("NOTIZ"), "Text").IsValid);
        Assert.Equal("Text", Assert.Single(tracker.PendingOperations()).Values[I("NOTIZ")]);

        Assert.True(tracker.SetContent(added, I("NOTIZ"), "").IsValid);
        Assert.False(Assert.Single(tracker.PendingOperations()).Values.ContainsKey(I("NOTIZ")));
        Assert.Contains("erwartet Text", tracker.SetContent(added, I("NOTIZ"), new byte[] { 1 }).Error);
    }

    [Fact]
    public void Whole_lob_values_show_as_preview_in_the_grid_and_shortened_in_dialogs()
    {
        var text = new string('x', 1200);

        Assert.Equal(new string('x', 200) + " …", CellFormatter.Format(C("NOTIZ"), text));
        Assert.Equal("‹BLOB 3 B›", CellFormatter.Format(Bild, new byte[] { 1, 2, 3 }));

        var bind = BindValues.Format(new QueryParameter("v7", text, OracleTypeHint.Clob), mask: false);
        Assert.Equal("'" + new string('x', BindValues.MaxTextLength) + "' … (1.200 Zeichen)", bind);
        Assert.EndsWith("… (100 Bytes)", BindValues.Format(new QueryParameter("v8", new byte[100], OracleTypeHint.Blob), mask: false));
    }

    [Fact]
    public void Whole_lob_is_selected_by_row_key_as_a_plain_query()
    {
        var spec = QueryBuilder.BuildSelectLob(Kunden, new RowKey.PrimaryKey([4711m]), I("NOTIZ"));

        Assert.Equal("SELECT \"NOTIZ\"\n  FROM \"APP\".\"KUNDEN\"\n WHERE \"ID\" = :k0", spec.Sql);
        Assert.Equal(4711m, Assert.Single(spec.Parameters).Value);
        Assert.True(OracleSession.IsReadOnlyStatement(spec.Sql));
    }

    // ---------- a row read again while it is only edited (deep review 3.84.0 write path, A7) ----------

    [Fact]
    public void A_row_read_again_shows_what_others_changed_beside_the_edit()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier", 10m), I("NAME"), "Müller");
        var change = tracker.Find(new RowKey.PrimaryKey([1m]))!;

        tracker.Adopt([Row(1, "Lang", 20m)]); // F5: someone else changed both columns

        Assert.Equal(20m, change.ValueOf(I("BETRAG")));
        Assert.Equal("Müller", change.ValueOf(I("NAME")));
        Assert.Equal("Meier", Assert.Single(tracker.PendingOperations()).Expected[I("NAME")]); // still a conflict

        // The value of before is an edit now, not "unchanged"; the one shown is no edit.
        tracker.SetValue(Row(1, "Lang", 20m), I("BETRAG"), "10");
        Assert.Equal(10m, tracker.PendingOperations().Single().Values[I("BETRAG")]);
        Assert.Equal(20m, tracker.PendingOperations().Single().Expected[I("BETRAG")]);
        tracker.SetValue(Row(1, "Lang", 20m), I("BETRAG"), "20");
        Assert.Equal([I("NAME")], change.PendingColumns);

        // The edit back to what it was edited on would hide the other's value: it stays an edit, and a conflict.
        tracker.SetValue(Row(1, "Lang", 20m), I("NAME"), "Meier");
        Assert.Equal("Meier", tracker.PendingOperations().Single().Expected[I("NAME")]);

        // Dropped, the column shows what the row holds; edited anew, it goes by that.
        tracker.SetValue(Row(1, "Lang", 20m), I("BETRAG"), "30");
        tracker.Revert(change, I("NAME"));
        Assert.Equal("Lang", change.ValueOf(I("NAME")));
        tracker.SetValue(Row(1, "Lang", 20m), I("NAME"), "Kurz");
        Assert.Equal("Lang", tracker.PendingOperations().Single().Expected[I("NAME")]);
    }

    [Fact]
    public void A_write_taken_back_keeps_the_reference_its_edit_had()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier"), I("NAME"), "Müller");
        tracker.Adopt([Row(1, "Lang")]);
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>()); // "overwrite"
        tracker.Adopt([Row(1, "Müller")]);
        tracker.UndoFlush(batch);
        tracker.Adopt([Row(1, "Lang")]);

        Assert.Equal("Meier", Assert.Single(tracker.PendingOperations()).Expected[I("NAME")]);
    }

    [Fact]
    public void A_delete_mark_and_a_row_by_rowid_keep_the_row_as_the_user_saw_it()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.Delete(Row(1, "Meier", 10m));
        tracker.Adopt([Row(1, "Meier", 20m)]);
        Assert.Equal(10m, Assert.Single(tracker.PendingOperations()).Expected[I("BETRAG")]);

        var unkeyed = new ChangeTracker(Kunden with { PrimaryKey = [] });
        var row = Row(1, "Meier", 10m) with { Key = new RowKey.RowId("AAA") };
        unkeyed.SetValue(row, I("NAME"), "Müller");
        unkeyed.Adopt([Row(2, "Meier", 20m) with { Key = new RowKey.RowId("AAA") }]); // another row took the ROWID over
        Assert.Equal(1m, Assert.Single(unkeyed.PendingOperations()).Expected[I("ID")]);
    }

    /// <summary>
    /// Code review R26: what an open LOB editor compares with follows only a write of its very cell, and only to a whole value. The first
    /// version took the grid's preview after any write of the tab: a change behind it, or somebody else's text, went unnoticed.
    /// </summary>
    [Fact]
    public void An_open_lob_editor_follows_only_writes_of_its_own_cell()
    {
        var tracker = new ChangeTracker(Kunden);
        var (one, two) = (new RowKey.PrimaryKey([1m]), new RowKey.PrimaryKey([2m]));
        var opened = ChangeTracker.Now;
        tracker.SetContent(Row(1, "Anna"), I("NOTIZ"), loaded: "alt", value: "neu");
        tracker.SetValue(Row(2, "Bert"), I("NAME"), "Berta");
        var batch = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        Assert.Equal((true, "gelesen"), Follow(two)); // its LOB was not written
        Assert.Equal((true, "neu"), Follow(one));
        tracker.UndoFlush(batch);
        Assert.Equal((true, "alt"), Follow(one));

        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.Clear(); // committed: nobody knows the whole value any more
        Assert.Equal((false, "gelesen"), Follow(one));
        Assert.Equal((true, "gelesen"), Follow(two));
        opened = ChangeTracker.Now; // opened after it all
        Assert.Equal((true, "gelesen"), Follow(one));

        (bool, object?) Follow(RowKey key)
        {
            object? reference = "gelesen";
            return (tracker.TryFollowLob(key, I("NOTIZ"), opened, ref reference), reference);
        }
    }

    /// <summary>Code review R26, 8 and 10: what is known of a LOB goes along with a key written later, and ends where nobody knows.</summary>
    [Fact]
    public void What_is_known_of_a_written_lob_goes_along_with_its_row()
    {
        var tracker = new ChangeTracker(Kunden);
        var opened = ChangeTracker.Now;
        RowKey one = new RowKey.PrimaryKey([1m]), nine = new RowKey.PrimaryKey([9m]);
        tracker.SetContent(Row(1, "Anna"), I("NOTIZ"), loaded: "alt", value: "neu");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SetValue(Row(1, "Anna"), I("ID"), "9");
        var key = tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey> { [tracker.Find(one)!.Id] = nine });
        Assert.Equal((true, "neu"), Follow(nine));
        Assert.Equal((true, "gelesen"), Follow(one)); // another row may take the key

        tracker.UndoFlush(key);
        Assert.Equal((true, "neu"), Follow(one));

        opened = ChangeTracker.Now; // read "neu"; then a PL/SQL block ends the transaction – committed or rolled back, nobody knows
        tracker.SetValue(Row(1, "Anna"), I("NAME"), "Anne");
        tracker.DiscardPending();
        tracker.SetValue(Row(1, "Anna"), I("NAME"), "Anne");
        tracker.ForgetFlushed();
        Assert.Equal((false, "gelesen"), Follow(one));

        (bool, object?) Follow(RowKey row)
        {
            object? reference = "gelesen";
            return (tracker.TryFollowLob(row, I("NOTIZ"), opened, ref reference), reference);
        }
    }

    /// <summary>
    /// R26: "Set value" reads rows of the range that are not loaded. One edited before F5 brought somebody else's value was compared with
    /// the value of before: the same one again counted as no change, and the other's stayed in the database.
    /// </summary>
    [Fact]
    public void A_value_set_for_many_rows_is_compared_with_the_row_as_just_read()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier", 10m), I("NAME"), "Müller");

        tracker.SeeAgain([Row(1, "Meier", 20m)]);
        tracker.SetCells([Row(1, "Meier", 20m)], [I("BETRAG")], CellFill.Value("10"));

        var update = Assert.Single(tracker.PendingOperations());
        Assert.Equal((10m, 20m, "Meier"), (update.Values[I("BETRAG")], update.Expected[I("BETRAG")], update.Expected[I("NAME")]));
    }

    /// <summary>R26: taken back with Ctrl+Z the change is not tracked, F5 passes it by, and Ctrl+Y brought the row of before back.</summary>
    [Fact]
    public void An_edit_applied_again_after_F5_shows_the_row_as_read()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier", 10m), I("NAME"), "Müller");
        tracker.UndoEdit();
        tracker.Adopt([Row(1, "Meier", 20m)]);
        var change = Assert.Single(tracker.RedoEdit());

        tracker.SeeAgain([Row(1, "Meier", 20m)]);
        Assert.Equal((20m, "Müller"), (change.ValueOf(I("BETRAG")), change.ValueOf(I("NAME"))));

        // Written, it goes by the write: the grid may hold the row of before still.
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.SeeAgain([Row(1, "Meier", 5m)]);
        Assert.Equal((20m, "Müller"), (change.ValueOf(I("BETRAG")), change.ValueOf(I("NAME"))));
    }

    /// <summary>A6: a value for a new row that was committed or removed meanwhile hung on nothing, and no one was told.</summary>
    [Fact]
    public void A_new_row_that_is_no_longer_there_takes_no_value()
    {
        var tracker = new ChangeTracker(Kunden);
        var added = tracker.AddRow();
        tracker.Clear();

        Assert.False(tracker.SetValue(added, I("NAME"), "Neu").IsValid);
        Assert.False(tracker.SetContent(added, I("NOTIZ"), "Text").IsValid);
        Assert.False(tracker.CanUndoEdit);
    }

    /// <summary>Deep review 3.84.0 write path, C: a column written twice shows the second value, not the row as read in between.</summary>
    [Fact]
    public void A_column_written_again_no_longer_goes_by_the_row_read_before()
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier"), I("NAME"), "Müller");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());
        tracker.Adopt([Row(1, "Müller")]);
        tracker.SetValue(Row(1, "Müller"), I("NAME"), "Schulz");
        tracker.MarkFlushed(tracker.PendingOperations(), new Dictionary<Guid, RowKey>());

        var change = tracker.Find(new RowKey.PrimaryKey([1m]))!;
        Assert.Equal(("Schulz", "Schulz"), (change.ValueOf(I("NAME")), change.ExpectedOf(I("NAME"))));
    }

    /// <summary>
    /// Code review R24, 1: a colleague wrote the cell after it was edited, and F5 showed the row again. Taken back and repeated, the edit
    /// counted as made on the colleague's value and overwrote it unasked.
    /// </summary>
    [Theory]
    [InlineData("delete, undo")]
    [InlineData("revert, undo")]
    [InlineData("discard all, undo")]
    [InlineData("undo, redo")]
    [InlineData("a refused proposal")]
    public void An_edit_taken_back_and_repeated_keeps_what_it_was_made_on(string how)
    {
        var tracker = new ChangeTracker(Kunden);
        tracker.SetValue(Row(1, "Meier"), I("NAME"), "Müller");
        tracker.Adopt([Row(1, "Lang")]);
        switch (how)
        {
            case "delete, undo":
                tracker.Delete(Row(1, "Lang"));
                tracker.UndoEdit();
                break;
            case "revert, undo":
                tracker.Revert(new RowKey.PrimaryKey([1m]));
                tracker.UndoEdit();
                break;
            case "discard all, undo":
                tracker.DiscardPending();
                tracker.UndoEdit();
                break;
            case "undo, redo":
                tracker.UndoEdit();
                tracker.RedoEdit();
                break;
            default:
                tracker.AllOrNone(t => { t.SetValue(Row(1, "Lang"), I("NAME"), "Lang"); return (List<string>)["no"]; });
                break;
        }

        var operation = Assert.Single(tracker.PendingOperations());
        Assert.Equal(("Müller", "Meier"), (operation.Values[I("NAME")], operation.Expected[I("NAME")]));
    }

    /// <summary>Second code review R24, N4: a LOB read whole and edited keeps that text as its reference through F5, Ctrl+Z and Ctrl+Y.</summary>
    [Fact]
    public void An_edited_lob_keeps_the_whole_text_it_was_made_on()
    {
        var details = Kunden with { Columns = [.. Kunden.Columns, new ColumnInfo("LANG", "CLOB", null, false, null, null, true, false, null, 9)] };
        var column = details.Columns.Count - 1;
        RowData Loaded(string preview, long length)
        {
            var row = Row(1, "Meier");
            return row with { Values = [.. row.Values, new LobValue(preview, length)] };
        }

        var tracker = new ChangeTracker(details);
        tracker.SetContent(Loaded("Anfang", 9), column, "Anfang ab", "neu");
        tracker.Adopt([Loaded("Anfang", 9)]);
        tracker.UndoEdit();
        tracker.Adopt([Loaded("Anfang", 9)]);
        tracker.RedoEdit();

        Assert.Equal("Anfang ab", Assert.Single(tracker.PendingOperations()).Expected[column]);
    }

    /// <summary>Review 3.86.0, A19: Oracle 23 since 23.26 names the missing privilege; it read as "Oracle refused the change".</summary>
    [Theory]
    [InlineData("ORA-01031")]
    [InlineData("ORA-41900")]
    public void A_write_without_the_right_says_so(string code) => Assert.StartsWith(
        FerretSharp.Core.Resources.DataText.WriteFailedNoPrivilege, WriteFailedException.Describe(new FerretSharp.Core.Connections.DatabaseException("missing", code)), StringComparison.Ordinal);
}
