using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.Integration.Tests;

/// <summary>Points in the past against Oracle (WP-78, ADR 0048): reading AS OF an SCN, a time turned into an SCN, setting rows back.</summary>
public sealed partial class DataDiffTests
{
    [Fact]
    public async Task The_read_path_as_of_an_scn_shows_the_filter_as_it_was_with_whole_lobs_by_key()
    {
        await CreateAsync("TT_ORDERS", "ID NUMBER(10) PRIMARY KEY, STATUS VARCHAR2(20), NOTE CLOB",
            "INSERT INTO TT_ORDERS VALUES (1, 'open', 'first note')", "INSERT INTO TT_ORDERS VALUES (2, 'open', NULL)");
        var table = await DetailsAsync("TT_ORDERS");
        var scn = await StartAfterAsync("TT_ORDERS");
        await RunAsync("UPDATE TT_ORDERS SET STATUS = 'done', NOTE = 'changed' WHERE ID = 1", "DELETE FROM TT_ORDERS WHERE ID = 2");
        var open = new FilterCondition("STATUS", FilterOperator.Equals, ["open"]);
        var then = _data.AsOf(scn);

        var page = await then.ReadPageAsync(table, [open], [], new PageSpec(0, 10), Ct);

        Assert.Equal([1m, 2m], page.Rows.Select(r => r.Values[0]));
        Assert.Null(page.DataAsOf); // the rows are of the SCN, not of a snapshot
        Assert.Equal(2L, await then.CountAsync(table, [open], Ct));
        Assert.Equal(0L, await _data.CountAsync(table, [open], Ct));
        var row = Assert.Single(await then.ReadByKeysAsync(table, [0], [[1m]], wholeLobs: true, maxRows: null, Ct));
        Assert.Equal("first note", row.Values[2]);
        Assert.Equal("first note", (await then.ReadLobAsync(table, row.Key, 2, Ct)).Value);

        // The read session of a read-only profile (Prod) runs in read-only transactions: AS OF works there too.
        var (profile, password) = oracle.RequireProfile();
        await using var locked = await OracleSession.OpenAsync(
            OracleConnectionStringFactory.Create(profile, password), new SessionContext("FerretSharp", "Time travel locked"), Ct);
        await locked.UseReadOnlySnapshotsAsync(Ct);
        var lockedPage = await new OracleDataAccess(locked).AsOf(scn).ReadPageAsync(table, [open], [], new PageSpec(0, 10), Ct);
        Assert.Equal([1m, 2m], lockedPage.Rows.Select(r => r.Values[0]));
    }

    /// <summary>A relation filter reads every table of its path at the tab's point (WP-80): the order was open then, whatever it is now.</summary>
    [Fact]
    public async Task A_relation_filter_reads_the_other_tables_as_of_the_same_scn()
    {
        await CreateAsync("TT_ITEMS", "ORDER_ID NUMBER(10), STATE VARCHAR2(20)");
        await CreateAsync("TT_HEADS", "ID NUMBER(10) PRIMARY KEY", "INSERT INTO TT_HEADS VALUES (1)", "INSERT INTO TT_HEADS VALUES (2)", "INSERT INTO TT_ITEMS VALUES (1, 'open')");
        var (heads, items) = (await DetailsAsync("TT_HEADS"), await DetailsAsync("TT_ITEMS"));
        var scn = Math.Max(await StartAfterAsync("TT_ITEMS"), await StartAfterAsync("TT_HEADS"));
        await RunAsync("UPDATE TT_ITEMS SET STATE = 'done'", "INSERT INTO TT_ITEMS VALUES (2, 'open')");
        var filter = RowFilter.Of([FilterCondition.Over(new(RelationMatch.Has, [new(null, "TT_ITEMS", true, ["ID"], ["ORDER_ID"])],
            [new FilterCondition("STATE", FilterOperator.Equals, ["open"])]))]).With(new(t => t == items.Table.Ref ? items : null));

        Assert.Equal([1m], (await _data.AsOf(scn).ReadPageAsync(heads, filter, [], new PageSpec(0, 10), Ct)).Rows.Select(r => r.Values[0]));
        Assert.Equal([2m], (await _data.ReadPageAsync(heads, filter, [], new PageSpec(0, 10), Ct)).Rows.Select(r => r.Values[0]));
    }

    [Fact]
    public async Task A_time_before_now_becomes_an_scn_of_the_same_database_and_the_rights_decide_how_exact_now_is()
    {
        var now = await _data.CurrentPointAsync(exact: false, Ct);
        var back = await _data.PointBackAsync(TimeSpan.FromMinutes(1), Ct);

        Assert.True(back.Scn <= now.Scn);
        Assert.Equal(now.Database, back.Database);
        Assert.Matches("^[^/]+/[^/]+/[0-9]+$", now.Database); // CON_DBID without any grant
        TestContext.Current.SendDiagnosticMessage($"Database {now.Database}, SCN now {now.Scn}, a minute ago {back.Scn}");

        // The test user has no SELECT_CATALOG_ROLE: V$DATABASE is refused – the app maps the time then.
        try
        {
            var exact = await _data.CurrentPointAsync(exact: true, Ct);
            Assert.Equal(now.Database, exact.Database);
            Assert.True(exact.Scn >= now.Scn);
        }
        catch (DatabaseException ex)
        {
            Assert.True(ex.IsAny(OracleErrorCodes.MissingRights), ex.Message);
        }

        TestContext.Current.SendDiagnosticMessage($"Undo reaches about {await _data.UndoReachAsync(Ct)}");
        await using var connection = new OracleConnection(oracle.RequireConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SYS_CONTEXT('USERENV', 'CON_DBID') FROM dual";
        TestContext.Current.SendDiagnosticMessage($"CON_DBID without rights: {await command.ExecuteScalarAsync(Ct)}");

        var error = await Assert.ThrowsAsync<DatabaseException>(() => _data.PointBackAsync(TimeSpan.FromDays(3650), Ct));
        Assert.NotNull(DataDiffErrors.ExplainPoint(error, DateTimeOffset.Now.AddYears(-10)));
    }

    [Fact]
    public async Task Rows_set_back_as_pending_changes_bring_the_table_back_to_its_start_point_once_written()
    {
        await CreateAsync("TT_RESTORE", "ID NUMBER(10) PRIMARY KEY, STATUS VARCHAR2(20), NOTE CLOB",
            "INSERT INTO TT_RESTORE VALUES (1, 'open', 'kept text')",
            "INSERT INTO TT_RESTORE VALUES (2, 'open', TO_CLOB(RPAD('x', 4000, 'x')) || RPAD('y', 1000, 'y'))"); // beyond a VARCHAR2 in SQL
        var table = await DetailsAsync("TT_RESTORE");
        var scn = await StartAfterAsync("TT_RESTORE");
        await RunAsync("UPDATE TT_RESTORE SET STATUS = 'done', NOTE = NULL WHERE ID = 1", "DELETE FROM TT_RESTORE WHERE ID = 2",
            "INSERT INTO TT_RESTORE VALUES (3, 'new', NULL)");
        var diff = DataDiff.Pair(table, [], await _data.ReadDiffAsync(table, [], scn, Ct));
        Assert.Equal(3, diff.Rows.Count);

        var (profile, password) = oracle.RequireProfile();
        await using var workspace = await new OracleDatabaseConnector().OpenAsync(profile, password, "Restore", Ct);
        var read = await DataRestore.ReadAsync(_data.AsOf(scn), workspace.Data, table, compared: null, diff.Rows, Ct);
        var tracker = new ChangeTracker(table);
        Assert.Equal(3, tracker.Restore(read.Rows).Restored);
        var operations = tracker.PendingOperations();
        await workspace.Editor.FlushAsync(table, operations, new FlushOptions(), Ct);
        await workspace.Editor.CommitAsync(Ct);

        var now = DataDiff.Pair(table, [], await _data.ReadDiffAsync(table, [], scn, Ct));
        Assert.Empty(now.Rows); // as it was – the 5000 characters of the CLOB too, not its preview
        var note = await _data.ReadLobAsync(table, new RowKey.PrimaryKey([2m]), 2, Ct);
        Assert.True(note.Value is string { Length: 5000 } text && text == new string('x', 4000) + new string('y', 1000), "The CLOB came back cut.");
    }

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A2, A19, A39: with a filter, rows that moved into it are set back and not deleted; staff
    /// whose manager is gone get it back in one write, the manager first; an empty LOB stays empty, it is not NULL.
    /// </summary>
    [Fact]
    public async Task Rows_of_a_filter_and_of_a_table_that_references_itself_are_set_back_in_one_write()
    {
        await CreateAsync("TT_STAFF",
            "ID NUMBER(10) PRIMARY KEY, STATUS VARCHAR2(20), MANAGER_ID NUMBER(10) REFERENCES TT_STAFF (ID), CV CLOB DEFAULT EMPTY_CLOB() NOT NULL, PHOTO BLOB DEFAULT EMPTY_BLOB() NOT NULL",
            "INSERT INTO TT_STAFF (ID, STATUS) VALUES (10, 'active')",
            "INSERT INTO TT_STAFF (ID, STATUS, MANAGER_ID) VALUES (1, 'active', 10)",
            "INSERT INTO TT_STAFF (ID, STATUS, MANAGER_ID) VALUES (2, 'active', 10)",
            "INSERT INTO TT_STAFF (ID, STATUS) VALUES (3, 'left')", "INSERT INTO TT_STAFF (ID, STATUS) VALUES (4, 'active')");
        var table = await DetailsAsync("TT_STAFF");
        var scn = await StartAfterAsync("TT_STAFF");
        await RunAsync("UPDATE TT_STAFF SET MANAGER_ID = NULL WHERE ID = 1", "DELETE FROM TT_STAFF WHERE ID = 2", "DELETE FROM TT_STAFF WHERE ID = 10",
            "UPDATE TT_STAFF SET STATUS = 'active' WHERE ID = 3", "UPDATE TT_STAFF SET STATUS = 'left' WHERE ID = 4",
            "INSERT INTO TT_STAFF (ID, STATUS) VALUES (20, 'active')", "INSERT INTO TT_STAFF (ID, STATUS, MANAGER_ID) VALUES (21, 'active', 20)");
        IReadOnlyList<FilterCondition> active = [FilterCondition.Of("STATUS", FilterOperator.Equals, "active")];
        var diff = DataDiff.Pair(table, active, await _data.ReadDiffAsync(table, active, scn, Ct));
        Assert.Equal([(1m, DiffStatus.Changed), (2m, DiffStatus.Deleted), (3m, DiffStatus.Added), (4m, DiffStatus.Deleted), (10m, DiffStatus.Deleted), (20m, DiffStatus.Added), (21m, DiffStatus.Added)],
            diff.Rows.Select(r => (Id(r), r.Status)));

        var (profile, password) = oracle.RequireProfile();
        await using var workspace = await new OracleDatabaseConnector().OpenAsync(profile, password, "Restore", Ct);
        var read = await DataRestore.ReadAsync(_data.AsOf(scn), workspace.Data, table, _data.AsOf(await StartAfterAsync("TT_STAFF")), diff.Rows, Ct);
        var tracker = new ChangeTracker(table);
        tracker.UseSelfReferences([new ForeignKeyInfo("FK", table.Table.Ref, ["MANAGER_ID"], table.Table.Ref, ["ID"], FkSource.Declared)]);
        Assert.Equal(7, tracker.Restore(read.Rows).Restored);
        await workspace.Editor.FlushAsync(table, tracker.PendingOperations(), new FlushOptions(), Ct);
        await workspace.Editor.CommitAsync(Ct);

        Assert.Empty(DataDiff.Pair(table, [], await _data.ReadDiffAsync(table, [], scn, Ct)).Rows); // the whole table as it was
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A16: <c>MINUS</c> compares the instant, a job that changed only the zone left no trace.</summary>
    [Fact]
    public async Task A_change_of_the_time_zone_alone_is_a_change()
    {
        await CreateAsync("TT_ZONE", "ID NUMBER(10) PRIMARY KEY, AT TIMESTAMP(0) WITH TIME ZONE", "INSERT INTO TT_ZONE VALUES (1, TIMESTAMP '2026-01-01 12:00:00 +02:00')",
            "INSERT INTO TT_ZONE VALUES (2, TIMESTAMP '2026-01-01 12:00:00 +02:00')");
        var table = await DetailsAsync("TT_ZONE");
        var scn = await StartAfterAsync("TT_ZONE");
        await RunAsync("UPDATE TT_ZONE SET AT = TIMESTAMP '2026-01-01 10:00:00 +00:00' WHERE ID = 1");

        var row = Assert.Single(DataDiff.Pair(table, [], await _data.ReadDiffAsync(table, [], scn, Ct)).Rows);

        Assert.Equal((1m, DiffStatus.Changed), (Id(row), row.Status));
        Assert.Equal([1], row.Changed);
    }
}
