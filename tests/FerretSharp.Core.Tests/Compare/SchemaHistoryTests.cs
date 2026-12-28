using FerretSharp.Core.Compare;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using static FerretSharp.Core.Tests.Compare.TestComparison;

namespace FerretSharp.Core.Tests.Compare;

/// <summary>WP-120: the history of schema changes in its file, and which of them were made here.</summary>
public sealed class SchemaHistoryTests : IDisposable
{
    private const string Owner = "APP";
    private static readonly Guid Connection = Guid.NewGuid();
    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private static VisitObjectRow Row(string name, params VisitChangeLine[] lines) => new(name, CompareKind.Table, VisitChange.Changed, lines, new TableRef(Owner, name));

    private static SchemaHistoryEntry Entry(params VisitObjectRow[] objects) =>
        new(Owner, "APP@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(15), objects, [new(new(Owner, "P", PlSqlKind.Procedure), PlSqlChangeKind.NowInvalid) { Own = true }]);

    private string File => Path.Combine(_folder.Path, Connection.ToString("D") + ".json");

    [Fact]
    public async Task An_entry_comes_back_as_it_was_with_long_texts_cut()
    {
        var store = new SchemaHistoryStore(_folder.Path);
        var emoji = new string('x', SchemaHistoryEntry.MaxText - 1) + "😀 and more"; // the cut must not halve it
        Assert.True(await store.TryAddAsync(Connection, Entry(Row("KUNDEN", new VisitChangeLine(CompareKind.Check, "CK", VisitChange.Changed, "A > 0", emoji))), Ct));

        var entry = Assert.Single(await new SchemaHistoryStore(_folder.Path).LoadAsync(Connection, Ct));

        Assert.Equal((Owner, "APP@db", DateTimeOffset.UnixEpoch.AddMinutes(15)), (entry.Owner, entry.Source, entry.To));
        Assert.Equal(new VisitUnitRow(new(Owner, "P", PlSqlKind.Procedure), PlSqlChangeKind.NowInvalid) { Own = true }, Assert.Single(entry.Units));
        var line = Assert.Single(Assert.Single(entry.Objects).Lines);
        Assert.Equal((CompareKind.Check, "A > 0", new string('x', SchemaHistoryEntry.MaxText - 1) + "…"), (line.Kind, line.Before, line.After));
    }

    /// <summary>A delivery that changes thousands of objects neither fills the file nor pushes out what came before all at once.</summary>
    [Fact]
    public async Task Large_entries_are_cut_and_the_oldest_go()
    {
        var store = new SchemaHistoryStore(_folder.Path);
        var large = Entry([.. Enumerable.Range(0, SchemaHistoryEntry.MaxChanges + 5).Select(i => Row("T" + i))]);
        var kept = large.Limited();
        Assert.Equal((SchemaHistoryEntry.MaxChanges, 0, 6), (kept.Objects.Count, kept.Units.Count, kept.More));

        var full = SchemaHistoryStore.MaxChanges / SchemaHistoryEntry.MaxChanges;
        await System.IO.File.WriteAllTextAsync(File, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Entries = Enumerable.Repeat(kept, full) }, FerretSharp.Core.IO.JsonFiles.Options), Ct);
        await store.TryAddAsync(Connection, Entry(Row("NEU")), Ct);

        var entries = await store.LoadAsync(Connection, Ct);
        Assert.Equal(full, entries.Count);
        Assert.Equal("NEU", entries[0].Objects[0].Name);
    }

    [Theory]
    [InlineData("""{ "version": 1, "entries": [ null, { "owner": "APP", "objects": [ null, { "name": "A" }, { "name": "B", "table": { "owner": "APP", "name": "B" } } ] } ] }""", 1)]
    [InlineData("""{ "version": 2, "entries": [] }""", 0)] // a newer FerretSharp's stays as it is
    public async Task A_file_edited_by_hand_or_newer_does_no_harm(string text, int entries)
    {
        await System.IO.File.WriteAllTextAsync(File, text, Ct);
        var store = new SchemaHistoryStore(_folder.Path);

        Assert.Equal(entries, (await store.LoadAsync(Connection, Ct)).Count);
        Assert.Equal(entries == 1 ? ["B"] : [], (await store.LoadAsync(Connection, Ct)).SelectMany(e => e.Objects).Select(o => o.Name));
        Assert.Equal(entries == 1, (await store.TryLoadAsync(Connection, Ct)).Known); // "not known" is not "none"
        Assert.Equal(entries == 1, await store.TryAddAsync(Connection, Entry(Row("NEU")), Ct));
    }

    [Theory]
    [InlineData("alter table kunden add (x number)", "Object KUNDEN")]
    [InlineData("ALTER TABLE app.\"Kunden\" RENAME TO neu", "Object APP.Kunden, Object APP.NEU")]
    [InlineData("ALTER TABLE kunden RENAME COLUMN a TO b", "Object KUNDEN")]
    [InlineData("RENAME kunden TO neu", "Object KUNDEN, Object NEU")]
    [InlineData("FLASHBACK TABLE a TO BEFORE DROP RENAME TO b", "Object A, Object B")]
    [InlineData("CREATE OR REPLACE NO FORCE NONEDITIONABLE EDITIONING VIEW v AS SELECT 1 FROM t", "Object V")]
    [InlineData("CREATE GLOBAL TEMPORARY TABLE t (id NUMBER)", "Object T")]
    [InlineData("CREATE TABLE kind (id NUMBER REFERENCES kunden)", "Object KIND")] // the parent is not changed
    [InlineData("CREATE OR REPLACE FORCE EDITIONABLE VIEW v AS SELECT * FROM kunden", "Object V")]
    [InlineData("DROP MATERIALIZED VIEW mv", "Object MV")]
    [InlineData("CREATE MATERIALIZED VIEW LOG ON kunden", "")]
    [InlineData("CREATE UNIQUE INDEX i ON kunden (a)", "Object KUNDEN")]
    [InlineData("ALTER INDEX app.i REBUILD", "Index APP.I")]
    [InlineData("DROP INDEX i", "Index I")]
    [InlineData("COMMENT ON COLUMN app.kunden.x IS 'table view'", "Object APP.KUNDEN")]
    [InlineData("CREATE OR REPLACE TRIGGER t BEFORE INSERT ON kunden BEGIN NULL; END;", "Unit T")]
    [InlineData("DROP PACKAGE BODY pk", "Unit PK")]
    [InlineData("CREATE SEQUENCE s", "")]
    [InlineData("GRANT SELECT ON kunden TO x", "")]
    [InlineData("CREATE SYNONYM s FOR table1", "")]
    [InlineData("SELECT * FROM kunden", "")]
    public void Ddl_names_the_objects_it_changes(string statement, string expected) =>
        Assert.Equal(expected, string.Join(", ", OwnDdl.Of(statement).Select(o => $"{o.Kind} {(o.Owner is null ? "" : o.Owner + ".")}{o.Name}")));

    /// <summary>
    /// A trigger may be named like a table, an index is known by its table, and DDL on another schema's object of the same name is not
    /// about this one.
    /// </summary>
    [Fact]
    public void Own_changes_are_told_by_kind_owner_and_index()
    {
        var before = Snapshot(Owner, Table("KUNDEN", [Column("ID", "NUMBER")], indexes: [Index(Owner, "IX", On("ID"))]), Table("P", [Column("ID", "NUMBER")]), Table("FREMD", [Column("ID", "NUMBER")]));
        OwnDdl[] own = [new(OwnDdlKind.Index, null, "IX"), new(OwnDdlKind.Unit, "APP", "P"), new(OwnDdlKind.Object, "OTHER", "FREMD")];

        var marked = OwnChanges.Mark(Entry(Row("FREMD"), Row("KUNDEN"), Row("P")) with { Units = [new(new(Owner, "P", PlSqlKind.Procedure), PlSqlChangeKind.Added)] }, own, Owner, before, before, []);

        Assert.Equal([false, true, false], marked.Objects.Select(o => o.Own));
        Assert.True(marked.Units.Single().Own);
    }

    /// <summary>
    /// Review, M2: with a dropped table go its triggers and the foreign keys to it; a renamed one leaves keys that name it anew. A table with
    /// another change beside keeps it, a trigger of another table is someone else's, and what became invalid stays news (decision of the user).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_goes_with_an_own_table_is_own(bool renamed)
    {
        ColumnInfo[] columns = [Column("ID", "NUMBER"), Column("P_ID", "NUMBER")];
        ConstraintInfo KeyTo(string table) => ForeignKey("FK_P", ["P_ID"], new TableRef(Owner, table), ["ID"]);
        ConstraintInfo[] left = renamed ? [KeyTo("P2")] : [];
        var before = Snapshot(Owner, Table("ELTERN", [columns[0]]), Table("KIND", columns, [KeyTo("ELTERN")]), Table("KIND2", columns, [KeyTo("ELTERN")]));
        var now = Snapshot(Owner, [Table("KIND", columns, left), Table("KIND2", [.. columns, Column("NEU", "DATE")], left), .. renamed ? new[] { Table("P2", [columns[0]]) } : []]);
        PlSqlObjectSummary Trigger(string name, string on) => new(Owner, name, PlSqlKind.Trigger, "VALID") { TriggerOn = new TableRef(Owner, on) };
        PlSqlObjectSummary[] units = [Trigger("TR", "ELTERN"), Trigger("TR_KIND", "KIND"), new(Owner, "PK", PlSqlKind.Package, "VALID")];
        var entry = new SchemaHistoryEntry(Owner, "APP@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(before, now), Owner),
            SinceLastVisitRows.Of(SinceLastVisit.PlSqlChanges(units, [units[2] with { Status = "INVALID" }])));

        var marked = OwnChanges.Mark(entry, OwnDdl.Of(renamed ? "ALTER TABLE eltern RENAME TO p2" : "DROP TABLE eltern CASCADE CONSTRAINTS"), Owner, before, now, units);

        Assert.Equal(renamed ? ["ELTERN*", "KIND*", "KIND2", "P2*"] : ["ELTERN*", "KIND*", "KIND2"], marked.Objects.Select(o => o.Name + (o.Own ? "*" : "")));
        Assert.Equal(["PK", "TR*", "TR_KIND"], marked.Units.Select(u => u.Unit.Name + (u.Own ? "*" : "")));
    }

    /// <summary>
    /// Connected again right after an own DROP TABLE, only the units are compared at first: the trigger is known by the statement alone. After
    /// another own DDL on the table it was dropped by someone else.
    /// </summary>
    [Theory]
    [InlineData("DROP TABLE eltern", true)]
    [InlineData("ALTER TABLE eltern ADD (neu DATE)", false)]
    public void A_trigger_of_a_dropped_table_is_own_before_the_structure_is_read(string statement, bool own)
    {
        var structure = Snapshot(Owner, Table("ELTERN", [Column("ID", "NUMBER")]));
        PlSqlObjectSummary[] units = [new(Owner, "TR", PlSqlKind.Trigger, "VALID") { TriggerOn = new TableRef(Owner, "ELTERN") }];
        var entry = Entry() with { Units = SinceLastVisitRows.Of(SinceLastVisit.PlSqlChanges(units, [])) };

        Assert.Equal(own, OwnChanges.Mark(entry, OwnDdl.Of(statement), Owner, structure, structure, units).Units.Single().Own);
    }

    /// <summary>
    /// Decision of the user, 2026-12-28: the foreign keys that go with an own <c>DROP PRIMARY KEY CASCADE</c> are own. One dropped while the
    /// user only added a column to the parent is someone else's, and so is a lost trigger of a view replaced here: easily missed, it stays news.
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE eltern DROP PRIMARY KEY CASCADE", true)]
    [InlineData("ALTER TABLE eltern ADD (neu DATE)", false)]
    public void Foreign_keys_that_go_with_an_own_key_are_own(string statement, bool own)
    {
        ColumnInfo[] parent = [Column("ID", "NUMBER")];
        ColumnInfo[] child = [Column("ID", "NUMBER"), Column("P_ID", "NUMBER")];
        ObjectSnapshot V(string query) => Table("V", [Column("ID", "NUMBER")], kind: TableKind.View) with { Definition = query };
        var before = Snapshot(Owner, Table("ELTERN", parent, [PrimaryKey("PK_E", "ID")]), Table("KIND", child, [ForeignKey("FK_P", ["P_ID"], new TableRef(Owner, "ELTERN"), ["ID"])]), V("SELECT id FROM eltern"));
        var now = Snapshot(Owner, own ? Table("ELTERN", parent) : Table("ELTERN", [.. parent, Column("NEU", "DATE")], [PrimaryKey("PK_E", "ID")]), Table("KIND", child), V("SELECT id FROM kind"));
        PlSqlObjectSummary[] units = [new(Owner, "TR_V", PlSqlKind.Trigger, "VALID") { TriggerOn = new TableRef(Owner, "V") }];
        var entry = new SchemaHistoryEntry(Owner, "APP@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(before, now), Owner),
            SinceLastVisitRows.Of(SinceLastVisit.PlSqlChanges(units, [])));

        var marked = OwnChanges.Mark(entry, [.. OwnDdl.Of(statement), .. OwnDdl.Of("CREATE OR REPLACE VIEW v AS SELECT id FROM kind")], Owner, before, now, units);

        Assert.Equal(["ELTERN*", own ? "KIND*" : "KIND", "V*"], marked.Objects.Select(o => o.Name + (o.Own ? "*" : "")));
        Assert.False(marked.Units.Single().Own);
    }

    /// <summary>
    /// Own changes become seen – but not on an object with a change of someone else the user has not looked at: taking over its state of
    /// now would hide that one, too.
    /// </summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void An_own_change_does_not_hide_one_nobody_looked_at(bool changedBefore, int left)
    {
        var id = Column("ID", "NUMBER");
        var (seen, before, now) = (
            Snapshot(Owner, Table("KUNDEN", [id])),
            Snapshot(Owner, Table("KUNDEN", changedBefore ? [id, Column("FREMD", "DATE")] : [id])),
            Snapshot(Owner, Table("KUNDEN", [id, .. changedBefore ? new[] { Column("FREMD", "DATE") } : [], Column("MEINS", "DATE")]), Table("NEU", [id])));
        var entry = Entry(Row("KUNDEN") with { Own = true }, Row("NEU") with { Own = true }) with { Units = [] };

        var taken = OwnChanges.TakeOver(new SeenState(Owner, DateTimeOffset.UnixEpoch, seen, [], null), entry, before, now, [], []);

        Assert.Equal(left, SinceLastVisit.ObjectChanges(taken.Snapshot, now).Count);
    }
}
