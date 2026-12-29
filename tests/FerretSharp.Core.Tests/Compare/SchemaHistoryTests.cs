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

        var full = SchemaHistoryStore.MaxRows / kept.Rows;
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
    [InlineData("ALTER TRIGGER app.t RENAME TO t2", "Unit APP.T, Unit APP.T2")] // deep review 3.86.0 schema-objects, A8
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
        OwnDdl[] own = [new(OwnDdlKind.Index, Owner, "IX"), new(OwnDdlKind.Unit, "APP", "P"), new(OwnDdlKind.Object, "OTHER", "FREMD")];

        var marked = OwnChanges.Mark(Entry(Row("FREMD"), Row("KUNDEN"), Row("P")) with { Units = [new(new(Owner, "P", PlSqlKind.Procedure), PlSqlChangeKind.Added)] }, own, before, before, []);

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

        var marked = OwnChanges.Mark(entry, Of(renamed ? "ALTER TABLE eltern RENAME TO p2" : "DROP TABLE eltern CASCADE CONSTRAINTS"), before, now, units);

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

        Assert.Equal(own, OwnChanges.Mark(entry, Of(statement), structure, structure, units).Units.Single().Own);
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

        var marked = OwnChanges.Mark(entry, [.. Of(statement), .. Of("CREATE OR REPLACE VIEW v AS SELECT id FROM kind")], before, now, units);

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


    private static OwnDdl[] Of(string statement, string login = Owner) => [.. OwnDdl.Of(statement).Select(o => o.On(login))];

    private static string Marked(SchemaSnapshot before, SchemaSnapshot now, string statement, string login = Owner)
    {
        var entry = new SchemaHistoryEntry(Owner, "APP@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(before, now), Owner), []);
        return string.Join(' ', OwnChanges.Mark(entry, Of(statement, login), before, now, []).Objects.Select(o => o.Name + (o.Own ? "*" : "")));
    }

    private static readonly ColumnInfo[] Ids = [Column("ID", "NUMBER"), Column("P_ID", "NUMBER")];

    /// <summary>Deep review 3.86.0 schema-objects, part C: a dropped index is known by its table before, a statement without owner is about the login's schema.</summary>
    [Fact]
    public void A_dropped_index_is_found_where_it_was_and_only_in_the_schema_meant()
    {
        var before = Snapshot(Owner, Table("KUNDEN", Ids, indexes: [Index(Owner, "IX", On("ID"))]));
        var now = Snapshot(Owner, Table("KUNDEN", Ids));

        Assert.Equal("KUNDEN*", Marked(before, now, "DROP INDEX ix"));
        Assert.Equal("KUNDEN", Marked(before, now, "DROP INDEX ix", login: "LESER"));
        Assert.Equal("KUNDEN*", Marked(before, now, "DROP INDEX app.ix", login: "LESER"));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, part C: a key the user added takes no foreign key along, and one that is still there did not go with a dropped key either: what happened
    /// to the child is someone else's.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_foreign_key_that_did_not_go_with_an_own_key_stays_news(bool keyAdded)
    {
        ConstraintInfo pk = PrimaryKey("PK_E", "ID"), uq = Unique("UQ_E", "P_ID");
        var key = ForeignKey("FK_P", ["P_ID"], new TableRef(Owner, "ELTERN"), ["ID"]);
        var before = Snapshot(Owner, Table("ELTERN", Ids, keyAdded ? [uq] : [pk, uq]), Table("KIND", Ids, [key]));
        var now = Snapshot(Owner, Table("ELTERN", Ids, keyAdded ? [pk, uq] : [pk]), Table("KIND", Ids, keyAdded ? [] : [key with { DeleteRule = "CASCADE" }]));

        Assert.Equal("ELTERN* KIND", Marked(before, now, keyAdded ? "ALTER TABLE eltern ADD CONSTRAINT pk_e PRIMARY KEY (id)" : "ALTER TABLE eltern DROP CONSTRAINT uq_e"));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: a table now spelled otherwise is the user's own by the name their statement had, the one of now.</summary>
    [Fact]
    public void An_own_change_of_a_table_spelled_otherwise_before_is_own() =>
        Assert.True(OwnChanges.Mark(Entry(Row("Kunden") with { Table = new TableRef(Owner, "KUNDEN") }), Of("ALTER TABLE kunden ADD (x DATE)"), Snapshot(Owner), Snapshot(Owner), []).Objects.Single().Own);

    /// <summary>Deep review 3.86.0 schema-objects, part C: decision of the user, 2026-12-28 – what becomes invalid by an own change is news: the trigger of a table renamed here.</summary>
    [Fact]
    public void A_trigger_invalid_by_an_own_rename_is_news()
    {
        var (before, now) = (Snapshot(Owner, Table("ELTERN", Ids)), Snapshot(Owner, Table("P2", Ids)));
        PlSqlObjectSummary[] units = [new(Owner, "TR", PlSqlKind.Trigger, "VALID") { TriggerOn = new TableRef(Owner, "ELTERN") }];
        var entry = new SchemaHistoryEntry(Owner, "APP@db", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SinceLastVisitRows.Of(SinceLastVisit.ObjectChanges(before, now), Owner),
            SinceLastVisitRows.Of(SinceLastVisit.PlSqlChanges(units, [units[0] with { Status = "INVALID" }])));

        var marked = OwnChanges.Mark(entry, Of("ALTER TABLE eltern RENAME TO p2"), before, now, units);

        Assert.All(marked.Objects, o => Assert.True(o.Own));
        Assert.False(marked.Units.Single().Own);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: a unit broken by someone else and then dropped here keeps what the user has not looked at, as a table does.</summary>
    [Fact]
    public void An_own_change_does_not_hide_that_a_unit_broke_before()
    {
        PlSqlObjectSummary Unit(string status) => new(Owner, "P", PlSqlKind.Procedure, status);
        var none = Snapshot(Owner);
        var entry = Entry() with { Units = [new(new(Owner, "P", PlSqlKind.Procedure), PlSqlChangeKind.Removed) { Own = true }] };

        Assert.Single(OwnChanges.TakeOver(new SeenState(Owner, DateTimeOffset.UnixEpoch, none, [Unit("VALID")], null), entry, none, none, [Unit("INVALID")], []).PlSqlObjects);
        Assert.Empty(OwnChanges.TakeOver(new SeenState(Owner, DateTimeOffset.UnixEpoch, none, [Unit("VALID")], null), entry, none, none, [Unit("VALID")], []).PlSqlObjects);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the oldest entries go, however few changes they hold, and a long text is cut on both sides.</summary>
    [Fact]
    public async Task At_most_500_entries_and_no_long_text_on_either_side()
    {
        var text = new string('x', SchemaHistoryEntry.MaxText + 1);
        var line = Assert.Single(SchemaHistoryEntry.Limited(Row("T", new VisitChangeLine(CompareKind.Check, "CK", VisitChange.Changed, text, text))).Lines);
        Assert.Equal((text[1..] + "…", text[1..] + "…"), (line.Before, line.After));

        var store = new SchemaHistoryStore(_folder.Path);
        var full = Enumerable.Range(0, SchemaHistoryStore.MaxEntries).Select(i => Entry(Row("T" + i)));
        await System.IO.File.WriteAllTextAsync(File, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Entries = full }, FerretSharp.Core.IO.JsonFiles.Options), Ct);
        await store.TryAddAsync(Connection, Entry(Row("NEU")), Ct);

        var entries = await store.LoadAsync(Connection, Ct);
        Assert.Equal((SchemaHistoryStore.MaxEntries, "NEU", "T498"), (entries.Count, entries[0].Objects[0].Name, entries[^1].Objects[0].Name));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: units and lines edited by hand, as the objects.</summary>
    [Fact]
    public async Task Units_edited_by_hand_are_left_out()
    {
        await System.IO.File.WriteAllTextAsync(File, """
            { "version": 1, "entries": [ { "owner": "APP", "units": [ null, { "unit": null }, { "unit": { "owner": "APP" } }, { "unit": { "owner": "APP", "name": "P" } } ] } ] }
            """, Ct);

        Assert.Equal(["P"], Assert.Single(await new SchemaHistoryStore(_folder.Path).LoadAsync(Connection, Ct)).Units.Select(u => u.Unit.Name));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A3: Oracle follows a change of the parent's key in each child – the column renamed, the key disabled with <c>CASCADE</c>. A foreign
    /// key that now starts at another column of the child did not follow it.
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE eltern RENAME COLUMN id TO nr", "ELTERN* KIND*")]
    [InlineData("ALTER TABLE eltern DISABLE PRIMARY KEY CASCADE", "ELTERN* KIND*")]
    [InlineData("ALTER TABLE eltern RENAME COLUMN id TO nr", "ELTERN* KIND", true)]
    [InlineData("ALTER TABLE andere ADD (neu DATE)", "ELTERN KIND")]
    public void Foreign_keys_that_follow_an_own_change_of_the_key_are_own(string statement, string expected, bool otherColumn = false)
    {
        var key = ForeignKey("FK_P", ["P_ID"], new TableRef(Owner, "ELTERN"), ["ID"]);
        var pk = PrimaryKey("PK_E", "ID");
        var before = Snapshot(Owner, Table("ELTERN", Ids, [pk]), Table("KIND", Ids, [key]));
        ColumnInfo[] renamed = [Column("NR", "NUMBER"), Ids[1]];
        var disabled = statement.Contains("DISABLE", StringComparison.Ordinal);
        var now = Snapshot(Owner,
            disabled ? Table("ELTERN", Ids, [pk with { Enabled = false, Validated = false }]) : Table("ELTERN", renamed, [PrimaryKey("PK_E", "NR")]),
            Table("KIND", Ids, [disabled ? key with { Enabled = false, Validated = false }
                : key with { ReferencedColumns = ["NR"], Columns = otherColumn ? ["ID"] : key.Columns }]));

        Assert.Equal(expected, Marked(before, now, statement));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A9: a view that broke and that the user repaired, by the same or another query, is no news; another change nobody looked at stays.</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void A_view_repaired_here_is_no_news(bool changedBefore, int left)
    {
        ObjectSnapshot V(string query, bool invalid) => Table("V", [Column("ID", "NUMBER")], kind: TableKind.View) with { Definition = query, Invalid = invalid };
        var seen = Snapshot(Owner, V("SELECT id FROM a", false));
        var before = Snapshot(Owner, V(changedBefore ? "SELECT id FROM fremd" : "SELECT id FROM a", true));
        var now = Snapshot(Owner, V("SELECT id FROM b", false));
        var entry = Entry(Row("V") with { Own = true }) with { Units = [] };

        var taken = OwnChanges.TakeOver(new SeenState(Owner, DateTimeOffset.UnixEpoch, seen, [], null), entry, before, now, [], []);

        Assert.Equal(left, SinceLastVisit.ObjectChanges(taken.Snapshot, now).Count);
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A6: the limits counted objects only – a schema imported anew each night, every constraint gone and back, made a file of a hundred
    /// megabytes. What is left out is said, of an object and of the entry.
    /// </summary>
    [Fact]
    public async Task The_lines_of_an_object_count_for_the_limits()
    {
        VisitChangeLine[] lines = [.. Enumerable.Range(0, SchemaHistoryEntry.MaxLines + 7).Select(i => new VisitChangeLine(CompareKind.Column, "C" + i, VisitChange.Added, null, "NUMBER"))];
        var one = Entry(Row("T", lines)).Limited();
        Assert.Equal((SchemaHistoryEntry.MaxLines, 7, 0, false), (one.Objects[0].Lines.Count, one.Objects[0].MoreLines, one.More, one.IsComplete));
        Assert.Equal(7, one.Limited().Objects[0].MoreLines); // cut already

        var large = Entry([.. Enumerable.Range(0, 200).Select(i => Row("T" + i, lines))]).Limited();
        Assert.InRange(large.Rows, SchemaHistoryEntry.MaxRows / 2, SchemaHistoryEntry.MaxRows);
        Assert.Equal(201, large.Objects.Count + large.Units.Count + large.More);

        var store = new SchemaHistoryStore(_folder.Path);
        for (var i = 0; i < 12; i++)
        {
            await store.TryAddAsync(Connection, Entry([.. large.Objects]), Ct);
        }

        var entries = await store.LoadAsync(Connection, Ct);
        Assert.InRange(entries.Sum(e => e.Rows), 1, SchemaHistoryStore.MaxRows);
        Assert.InRange(entries.Count, 9, 11);
        Assert.Equal(7, entries[0].Objects[0].MoreLines); // comes back from the file
    }

    /// <summary>Deep review 3.86.0 schema-objects, A13: an entry for a connection deleted meanwhile is not kept for later – nobody has to write it any more.</summary>
    [Fact]
    public async Task An_entry_of_a_deleted_connection_is_done_with()
    {
        var store = new SchemaHistoryStore(_folder.Path);
        await store.DeleteAsync(Connection, Ct);

        Assert.True(await store.TryAddAsync(Connection, Entry(Row("SPAET")), Ct));
        Assert.False(System.IO.File.Exists(File));
    }

    /// <summary>Code review of R38, K5: an entry written before the lines were limited is cut, not dropped with all before it.</summary>
    [Fact]
    public async Task A_long_entry_of_an_older_version_does_not_push_out_the_others()
    {
        VisitChangeLine[] lines = [.. Enumerable.Range(0, 40).Select(i => new VisitChangeLine(CompareKind.Column, "C" + i, VisitChange.Added, null, "NUMBER"))];
        var old = Entry([.. Enumerable.Range(0, SchemaHistoryEntry.MaxChanges).Select(i => Row("T" + i, lines))]);
        await System.IO.File.WriteAllTextAsync(File, System.Text.Json.JsonSerializer.Serialize(new { Version = 1, Entries = new[] { old, Entry(Row("ALT")) } }, FerretSharp.Core.IO.JsonFiles.Options), Ct);

        await new SchemaHistoryStore(_folder.Path).TryAddAsync(Connection, Entry(Row("NEU")), Ct);

        Assert.Equal(["NEU", "T0", "ALT"], (await new SchemaHistoryStore(_folder.Path).LoadAsync(Connection, Ct)).Select(e => e.Objects[0].Name));
    }
}
