using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Data;

/// <summary>Setting rows of a data diff back to the start point as pending changes (WP-78, ADR 0048), and the rules for points in time.</summary>
public sealed class DataRestoreTests
{
    private static ColumnInfo Col(string name, string type, bool identity = false, bool always = false, bool isVirtual = false) =>
        new(name, type, null, false, null, null, true, identity, null, 0, IsVirtual: isVirtual, IdentityAlways: always);

    private static readonly TableDetails Orders = new(
        new TableSummary("APP", "ORDERS", TableKind.Table),
        [Col("ID", "NUMBER", identity: true), Col("STATUS", "VARCHAR2"), Col("NOTE", "CLOB"), Col("TOTAL", "NUMBER", isVirtual: true), Col("LEGACY", "LONG")],
        ["ID"], [], false);

    private static RowData Row(decimal id, string? status, object? note = null, object? legacy = null) =>
        new(new RowKey.PrimaryKey([id]), [id, status, note, 99m, legacy]);

    [Fact]
    public void A_deleted_row_comes_back_as_an_insert_a_changed_one_as_an_update_of_its_old_values_an_added_one_as_a_delete()
    {
        var tracker = new ChangeTracker(Orders);

        var result = tracker.Restore([
            new RestoreRow(DiffStatus.Deleted, Row(1, "open", "a long text"), null),
            new RestoreRow(DiffStatus.Changed, Row(2, "open", "old"), Row(2, "done", "new")),
            new RestoreRow(DiffStatus.Added, null, Row(3, "new")),
        ]);

        Assert.Equal((3, 0, 0, 3), (result.Restored, result.AlreadyChanged, result.NotRestorable, result.Changes.Count));
        var operations = tracker.PendingOperations();
        var insert = operations.Single(o => o.Kind == OperationKind.Insert);
        // The identity BY DEFAULT keeps its value, the virtual column is left out (and the LONG, not read).
        Assert.Equal(new Dictionary<int, object?> { [0] = 1m, [1] = "open", [2] = "a long text" }, insert.Values);
        var update = operations.Single(o => o.Kind == OperationKind.Update);
        Assert.Equal(new Dictionary<int, object?> { [1] = "open", [2] = "old" }, update.Values);
        Assert.Equal("done", update.Expected[1]); // checked against what the workspace reads now
        Assert.Equal(new RowKey.PrimaryKey([3m]), operations.Single(o => o.Kind == OperationKind.Delete).Key);

        tracker.UndoEdit(); // one step: Ctrl+Z takes all of it back
        Assert.False(tracker.HasChanges);
    }

    /// <summary>
    /// R11 A5: a deleted row whose column was NULL came back with the column's default – the INSERT left the NULL out, as a new
    /// row of the grid does (which keeps doing so, decision of the user).
    /// </summary>
    [Fact]
    public void A_deleted_row_comes_back_with_its_nulls_written_not_the_defaults()
    {
        var tracker = new ChangeTracker(Orders);
        tracker.Restore([new RestoreRow(DiffStatus.Deleted, Row(1, null), null)]);
        var grid = tracker.AddRow();
        tracker.SetValue(grid, 1, "x");
        tracker.SetValue(grid, 1, ""); // emptied again

        var inserts = tracker.PendingOperations().Where(o => o.Kind == OperationKind.Insert).ToList();
        Assert.Equal(new Dictionary<int, object?> { [0] = 1m, [1] = null, [2] = null }, inserts[0].Values);
        Assert.Empty(inserts[1].Values); // the grid's own row: the default applies
    }

    [Fact]
    public void Rows_the_tab_has_changes_of_and_values_that_cannot_be_written_back_are_left_alone()
    {
        var tracker = new ChangeTracker(Orders);
        tracker.SetValue(Row(2, "done"), 1, "typed");

        var result = tracker.Restore([
            new RestoreRow(DiffStatus.Changed, Row(2, "open"), Row(2, "done")),
            new RestoreRow(DiffStatus.Deleted, Row(4, "open", legacy: new NotNullMarker("LONG")), null), // a LONG is not read, so not written back
            new RestoreRow(DiffStatus.Deleted, Row(5, "open"), null),
        ]);

        Assert.Equal((1, 1, 1), (result.Restored, result.AlreadyChanged, result.NotRestorable));
        Assert.Equal("typed", tracker.Find(new RowKey.PrimaryKey([2m]))!.ValueOf(1)); // the user's edit stays
    }

    /// <summary>
    /// Review of WP-78: values the grid never writes came back changed – TIMESTAMP(9) without its nanoseconds, a time zone region as
    /// a fixed offset, INTERVAL as text; a NOT NULL column added since the start point read NULL then, its UPDATE failed with
    /// ORA-01407; a deleted row whose key a new row of the tab has already collided (ORA-00001).
    /// </summary>
    [Theory]
    [InlineData("TIMESTAMP(9)", 9)]
    [InlineData("TIMESTAMP(6) WITH TIME ZONE", 6)]
    [InlineData("INTERVAL DAY(2) TO SECOND(6)", 6)]
    [InlineData("BINARY_DOUBLE", null)]
    public void A_value_that_cannot_come_back_exactly_leaves_its_row_alone(string type, int? scale)
    {
        var table = new TableDetails(Orders.Table,
            [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2"), new ColumnInfo("AT", type, null, false, null, scale, true, false, null, 0)], ["ID"], [], false);
        RowData Values(decimal id, string name, object? at) => new(new RowKey.PrimaryKey([id]), [id, name, at]);
        var tracker = new ChangeTracker(table);

        var result = tracker.Restore([
            new RestoreRow(DiffStatus.Deleted, Values(1, "old", "a value"), null),
            new RestoreRow(DiffStatus.Changed, Values(2, "old", "a value"), Values(2, "new", "another")),
            new RestoreRow(DiffStatus.Changed, Values(3, "old", "same"), Values(3, "new", "same")), // not written: comes back
        ]);

        Assert.Equal((1, 2), (result.Restored, result.NotRestorable));
        Assert.Equal([1], tracker.PendingOperations().Single().Values.Keys);
    }

    /// <summary>
    /// Second review of WP-78: two TIMESTAMP(9) values that differ only in their nanoseconds read alike – the diff saw a change,
    /// the row came back with nothing pending and without a word.
    /// </summary>
    [Fact]
    public void A_changed_row_that_reads_alike_with_fractions_beyond_dotnet_is_counted_not_dropped()
    {
        var table = new TableDetails(Orders.Table, [Col("ID", "NUMBER"), new ColumnInfo("AT", "TIMESTAMP(9)", null, false, null, 9, true, false, null, 0)],
            ["ID"], [], false);
        var at = new DateTime(2026, 11, 9, 9, 30, 0);
        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m, at]);

        var result = new ChangeTracker(table).Restore([new RestoreRow(DiffStatus.Changed, row, row)]);

        Assert.Equal((0, 1), (result.Restored, result.NotRestorable));
    }

    [Fact]
    public void A_not_null_column_reading_null_then_is_left_out_and_a_deleted_row_whose_key_a_new_row_has_stays_away()
    {
        var table = Orders with
        {
            Columns = [.. Orders.Columns.Select(c => c.Name switch { "STATUS" => c with { Nullable = false }, "ID" => c with { IsIdentity = false }, _ => c })],
        };
        var tracker = new ChangeTracker(table);
        var added = tracker.AddRow();
        tracker.SetValue(added, 0, "7");

        var result = tracker.Restore([
            new RestoreRow(DiffStatus.Changed, Row(2, null, "old"), Row(2, "added since", "new")), // STATUS added since: NULL then
            new RestoreRow(DiffStatus.Deleted, Row(7, "gone"), null),
        ]);

        Assert.Equal((1, 1), (result.Restored, result.AlreadyChanged));
        Assert.Equal([2], tracker.PendingOperations().Single(o => o.Kind == OperationKind.Update).Values.Keys); // only NOTE
    }

    [Fact]
    public async Task Rows_with_a_lob_beyond_what_is_loaded_whole_are_left_out_unread()
    {
        var then = Substitute.For<IDataAccess>();
        var now = Substitute.For<IDataAccess>();
        var huge = new DiffRow(DiffStatus.Deleted, new RowKey.PrimaryKey([1m]),
            new RowData(new RowKey.PrimaryKey([1m]), [1m, "x", new LobValue("abc", LobLimits.MaxLoadLength + 1), 0m, null]), null, new HashSet<int>());

        var read = await DataRestore.ReadAsync(then, now, Orders, compared: null, [huge], TestContext.Current.CancellationToken);

        Assert.Equal((0, 1), (read.Rows.Count, read.TooLarge));
        foreach (var side in new[] { then, now })
        {
            await side.DidNotReceive().ReadByKeysAsync(Arg.Any<TableDetails>(), Arg.Any<IReadOnlyList<int>?>(), Arg.Any<IReadOnlyList<IReadOnlyList<object>>>(),
                Arg.Any<bool>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public void Deleted_rows_of_a_table_with_an_identity_generated_always_are_refused()
    {
        var always = Orders with { Columns = [Col("ID", "NUMBER", identity: true, always: true), .. Orders.Columns.Skip(1)] };
        var tracker = new ChangeTracker(always);

        Assert.NotNull(ChangeTracker.RestoreUnavailable(always, deletedRows: true));
        Assert.NotNull(ChangeTracker.RestoreUnavailable(Orders with { Table = Orders.Table with { Kind = TableKind.MaterializedView } }, deletedRows: false));
        Assert.Throws<RefusedException>(() => tracker.Restore([new RestoreRow(DiffStatus.Deleted, Row(1, "open"), null)]));

        // A changed row keeps its id: setting its other values back works, the identity is never written.
        var result = tracker.Restore([new RestoreRow(DiffStatus.Changed, Row(2, "open"), Row(2, "done"))]);
        Assert.Equal(1, result.Restored);
        Assert.Equal([1], tracker.PendingOperations().Single().Values.Keys);
    }

    private static IDataAccess Holding(params RowData[] rows)
    {
        var data = Substitute.For<IDataAccess>();
        data.ReadByKeysAsync(Orders, Arg.Any<IReadOnlyList<int>?>(), Arg.Any<IReadOnlyList<IReadOnlyList<object>>>(), true, null, Arg.Any<CancellationToken>())
            .Returns(rows);
        return data;
    }

    /// <summary>A row of the diff as its comparison saw it: LOBs as preview and length, the LONG not compared.</summary>
    private static DiffRow Seen(DiffStatus status, decimal id, string? now = null, object? note = null) =>
        new(status, new RowKey.PrimaryKey([id]), null, status == DiffStatus.Deleted ? null : Row(id, now, note), new HashSet<int>());

    [Fact]
    public async Task The_rows_are_read_whole_then_as_of_the_start_and_now_in_the_workspace_and_those_changed_since_are_counted()
    {
        var then = Holding(Row(1, "open", "whole text"), Row(2, "open"), Row(4, "open"), Row(6, "old"));
        var now = Holding(Row(2, "done", "whole note", legacy: new NotNullMarker("LONG")), Row(3, "new"), Row(4, "changed again"), Row(6, "inserted again"),
            Row(7, "worked on"));

        var read = await DataRestore.ReadAsync(then, now, Orders, compared: null,
            [
                Seen(DiffStatus.Deleted, 1), Seen(DiffStatus.Changed, 2, "done", new LobValue("whole", 10)), Seen(DiffStatus.Added, 3, "new"),
                Seen(DiffStatus.Changed, 4, "done"), Seen(DiffStatus.Added, 5, "new"), Seen(DiffStatus.Deleted, 6), Seen(DiffStatus.Added, 7, "new"),
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal([(1m, DiffStatus.Deleted), (2m, DiffStatus.Changed), (3m, DiffStatus.Added)],
            read.Rows.Select(r => ((decimal)((RowKey.PrimaryKey)(r.Now ?? r.Then)!.Key).Values[0]!, r.Status)));
        Assert.Equal("whole text", read.Rows[0].Then!.Values[2]);
        // 4 and 7 changed again since (review 3.83.0 copy-export-restore, A4: set back or deleted all the same, someone's change
        // was gone without a word), 5 deleted, 6 inserted again.
        Assert.Equal(4, read.Gone);
        await then.Received(1).ReadByKeysAsync(Orders, Arg.Is<IReadOnlyList<int>?>(k => k!.SequenceEqual(new[] { 0 })),
            Arg.Is<IReadOnlyList<IReadOnlyList<object>>>(k => k.Count == 7), true, null, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Review 3.83.0 copy-export-restore, A2: with a filter, a row that moved into it shows as added and one that left it as deleted.
    /// The first was deleted from the table although it was there at the start, the second counted as inserted again.
    /// </summary>
    [Fact]
    public async Task With_a_filter_a_row_that_moved_into_it_or_out_of_it_gets_its_old_values()
    {
        var then = Holding(Row(1, "open"), Row(2, "done"));
        var now = Holding(Row(1, "done"), Row(2, "open"), Row(3, "done"));

        var read = await DataRestore.ReadAsync(then, now, Orders, compared: Holding(Row(2, "open")),
            [Seen(DiffStatus.Added, 1, "done"), Seen(DiffStatus.Deleted, 2), Seen(DiffStatus.Added, 3, "done")], TestContext.Current.CancellationToken);
        var tracker = new ChangeTracker(Orders);
        tracker.Restore(read.Rows);

        Assert.Equal(0, read.Gone);
        var operations = tracker.PendingOperations();
        Assert.Equal(["open", "done"], operations.Where(o => o.Kind == OperationKind.Update).Select(o => o.Values[1]));
        Assert.Equal(new RowKey.PrimaryKey([3m]), operations.Single(o => o.Kind == OperationKind.Delete).Key); // really new since
    }

    /// <summary>Code review R20, M1: what a row that left the filter holds now the diff never showed – a change of it after the comparison was overwritten.</summary>
    [Fact]
    public async Task A_row_that_left_the_filter_and_changed_after_the_comparison_is_left_alone()
    {
        var then = Holding(Row(2, "done", "a"), Row(4, "done", "a"), Row(5, "done", "a"));
        var now = Holding(Row(2, "open", "a"), Row(4, "open", "a colleague's"), Row(5, "done", "a new row of this key"));
        var compared = Holding(Row(2, "open", "a"), Row(4, "open", "a"));

        var read = await DataRestore.ReadAsync(then, now, Orders, compared,
            [Seen(DiffStatus.Deleted, 2), Seen(DiffStatus.Deleted, 4), Seen(DiffStatus.Deleted, 5)], TestContext.Current.CancellationToken);

        Assert.Equal(new RowKey.PrimaryKey([2m]), Assert.Single(read.Rows).Now!.Key);
        Assert.Equal(2, read.Gone);
    }

    /// <summary>Code review R20, K5: another time zone region of the same offset is a difference the values do not show.</summary>
    [Fact]
    public void A_change_of_the_time_zone_region_alone_is_counted_not_dropped()
    {
        var table = Orders with { Columns = [Orders.Columns[0], Col("AT", "TIMESTAMP(6) WITH TIME ZONE")] };
        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(1))]);

        var result = new ChangeTracker(table).Restore([new RestoreRow(DiffStatus.Changed, row, row)]);

        Assert.Equal((0, 1), (result.Restored, result.NotRestorable));
    }

    /// <summary>Review 3.83.0 copy-export-restore, A18: by ROWID a row brought back gets another one; set back again, it was there twice.</summary>
    [Fact]
    public void A_deleted_row_without_a_primary_key_comes_back_only_once()
    {
        var table = Orders with { PrimaryKey = [] };
        var gone = new RestoreRow(DiffStatus.Deleted, new RowData(new RowKey.RowId("AAA"), Row(1, "open").Values), null);
        var tracker = new ChangeTracker(table);

        Assert.Equal([new RowKey.RowId("AAA")], tracker.Restore([gone]).BroughtBack.Select(c => c.BringsBack));
        var again = tracker.Restore([gone]);

        Assert.Equal((0, 1), (again.Restored, again.AlreadyChanged));
        Assert.Single(tracker.PendingOperations());
        tracker.UndoEdit(); // taken back, it can come back again
        Assert.Equal(1, tracker.Restore([gone]).Restored);
    }

    /// <summary>
    /// Review 3.83.0 copy-export-restore, A19: staff whose manager was deleted (and set to NULL before) – the update to manager 10
    /// ran before 10 was inserted (ORA-02291), a new manager was deleted before the staff hired since (ORA-02292).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the key is a CHAR: padded in its own column, without padding in the VARCHAR2 that points to it (random breaks of R34)
    public void Rows_of_a_table_that_references_itself_are_written_after_the_rows_they_point_to(bool padded)
    {
        var type = padded ? "VARCHAR2" : "NUMBER";
        var table = new TableDetails(new TableSummary("APP", "STAFF", TableKind.Table), [Col("ID", type), Col("MANAGER_ID", type)], ["ID"], [], false);
        object Key(int id) => padded ? $"{id}".PadRight(10) : (decimal)id;
        RowData Staff(int id, int? manager) => new(new RowKey.PrimaryKey([Key(id)]), [Key(id), padded ? manager?.ToString() : (decimal?)manager]);
        var tracker = new ChangeTracker(table);
        tracker.UseSelfReferences([new ForeignKeyInfo("FK_MANAGER", table.Table.Ref, ["MANAGER_ID"], table.Table.Ref, ["ID"], FkSource.Declared)]);

        tracker.Restore([
            new RestoreRow(DiffStatus.Changed, Staff(1, 10), Staff(1, null)),
            new RestoreRow(DiffStatus.Deleted, Staff(5, 10), null),
            new RestoreRow(DiffStatus.Deleted, Staff(10, null), null),
            new RestoreRow(DiffStatus.Added, null, Staff(20, null)),
            new RestoreRow(DiffStatus.Added, null, Staff(21, 20)),
        ]);

        var order = tracker.PendingOperations()
            .Select(o => (o.Kind, Id: Convert.ToInt32(o.Kind == OperationKind.Insert ? o.Values[0] : ((RowKey.PrimaryKey)o.Key).Values[0]))).ToList();
        Assert.Equal(5, order.Count);
        Assert.True(order.IndexOf((OperationKind.Insert, 10)) < order.IndexOf((OperationKind.Update, 1)));
        Assert.True(order.IndexOf((OperationKind.Insert, 10)) < order.IndexOf((OperationKind.Insert, 5)));
        Assert.True(order.IndexOf((OperationKind.Delete, 21)) < order.IndexOf((OperationKind.Delete, 20)));
    }

    [Fact]
    public void Rows_that_point_at_each_other_in_a_circle_are_all_written()
    {
        var table = new TableDetails(new TableSummary("APP", "STAFF", TableKind.Table), [Col("ID", "NUMBER"), Col("MANAGER_ID", "NUMBER")], ["ID"], [], false);
        RowData Staff(decimal id, decimal? manager) => new(new RowKey.PrimaryKey([id]), [id, manager]);
        var tracker = new ChangeTracker(table);
        tracker.UseSelfReferences([new ForeignKeyInfo("FK_MANAGER", table.Table.Ref, ["MANAGER_ID"], table.Table.Ref, ["ID"], FkSource.Declared)]);

        tracker.Restore([new RestoreRow(DiffStatus.Deleted, Staff(1, 2), null), new RestoreRow(DiffStatus.Deleted, Staff(2, 1), null)]);

        Assert.Equal(2, tracker.PendingOperations().Count);
    }

    [Theory]
    [InlineData(100, "FREE/FREEPDB1", 200, "FREE/FREEPDB1", false)]
    [InlineData(100, null, 200, "FREE/FREEPDB1", false)] // saved by an older version: only the SCN counts
    [InlineData(100, "FREE/FREEPDB1", 200, "", false)] // the database did not say its name
    [InlineData(100, "FREE/FREEPDB1", 200, "PROD/ERP", true)] // the profile reaches another database now
    [InlineData(300, "FREE/FREEPDB1", 200, "FREE/FREEPDB1", true)] // the database was set up anew under its name
    public void A_saved_point_belongs_to_the_database_by_name_and_an_scn_not_ahead_of_it(long scn, string? database, long nowScn, string nowDatabase, bool dropped) =>
        Assert.Equal(dropped, TimePoints.Mismatch(scn, database, new DatabasePoint(nowScn, nowDatabase)) is not null);

    [Fact]
    public void A_chosen_time_lies_before_now()
    {
        var now = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.FromHours(1));

        Assert.Equal((TimeSpan.FromMinutes(15), null), TimePoints.Back(now.AddMinutes(-15), now));
        Assert.Equal(TimeSpan.Zero, TimePoints.Back(now.AddMilliseconds(500), now).Back); // a click's worth ahead counts as now
        Assert.NotNull(TimePoints.Back(now.AddMinutes(1), now).Error);
    }
}
