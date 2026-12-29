using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Tests.Compare;
using FerretSharp.Testing;
using static FerretSharp.Core.Tests.Compare.TestComparison;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>WP-47: the schema as read last and what the user saw of it, one file each per connection.</summary>
public sealed class SchemaStateStoreTests : IDisposable
{
    private const string Owner = "APP";
    private const string Source = "APP@db:1521/X";
    private static readonly Guid Connection = Guid.Parse("6f1c1f0e-5d0c-4c47-9a39-3a9a3d1c2b10");

    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    internal static SchemaState State(string owner = Owner) => new(
        owner,
        new DateTimeOffset(2026, 11, 30, 8, 15, 0, TimeSpan.FromHours(1)),
        [new TableSummary(owner, "AUFTRAG", TableKind.Table), new TableSummary(owner, "KUNDEN", TableKind.Table),
         new TableSummary("OTHER", "PREISE", TableKind.View, new SynonymInfo(owner, "PREISE"))],
        [new PlSqlObjectSummary(owner, "PKG_AUFTRAG", PlSqlKind.Package, "VALID", "INVALID")],
        [new ForeignKeyInfo("FK_AUFTRAG_KUNDE", new TableRef(owner, "AUFTRAG"), ["KUNDE_ID"], new TableRef(owner, "KUNDEN"), ["ID"], FkSource.Declared)],
        [new PrimaryKeyInfo(new TableRef(owner, "KUNDEN"), ["ID"])]);

    private static SchemaSnapshot Snapshot() => TestComparison.Snapshot(Owner,
        Table("KUNDEN", [Column("ID", "NUMBER", precision: 10, nullable: false), Column("NAME", "VARCHAR2", 100, charSemantics: true)],
            [PrimaryKey("PK_KUNDEN", "ID"), Check("CK_NAME", "NAME IS NOT NULL")], [UniqueIndex(Owner, "PK_KUNDEN", On("ID")), Index(Owner, "IX_NAME", On("NAME", descending: true))]),
        Table("V_KUNDEN", [Column("ID", "NUMBER")], kind: TableKind.View) with { Definition = "select id from kunden" });

    private static SeenState Seen(IReadOnlyList<string>? modelIssues = null) => new(
        Owner, new DateTimeOffset(2026, 11, 29, 17, 0, 0, TimeSpan.FromHours(1)), Snapshot(),
        [new PlSqlObjectSummary(Owner, "PKG_AUFTRAG", PlSqlKind.Package, "VALID", "VALID")], modelIssues);

    private static LastReadState Last(params ObjectStamp[] stamps) => new(Owner, new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(1)), Snapshot(), Seen().PlSqlObjects, stamps);

    /// <summary>WP-120: the time of the last DDL comes back to the second as the server gave it, or every start would read the structure again.</summary>
    [Fact]
    public async Task The_structure_read_last_comes_back_with_its_stamps()
    {
        var store = Store();
        var last = Last(new ObjectStamp("KUNDEN", "TABLE", "VALID", new DateTime(2026, 11, 30, 14, 5, 59)), new ObjectStamp("V_KUNDEN", "VIEW", "INVALID", new DateTime(2026, 11, 30)));

        Assert.True(await store.SaveLastAsync(Connection, last, Source, Ct));
        var read = await store.ReadLastAsync(Connection, Owner, Source, Ct);

        Assert.NotNull(read);
        Assert.Equal(last.CheckedAt, read.CheckedAt);
        Assert.Equal(new StampMove(true, false, false), ObjectStamps.Compare(last.Stamps, read.Stamps));
        Assert.Empty(SinceLastVisit.ObjectChanges(last.Snapshot, read.Snapshot));
        Assert.Null(await store.ReadLastAsync(Connection, "OTHER", Source, Ct));
    }

    private SchemaStateStore Store(AppSettings? settings = null) =>
        new(_folder.Combine("schema"), settings is null ? null : new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), settings));

    [Fact]
    public async Task A_saved_state_is_read_back_as_it_was()
    {
        var store = Store();
        var state = State();

        Assert.True(await store.SaveAsync(Connection, state, Source, Ct));
        var read = await store.ReadAsync(Connection, Owner, Source, Ct);

        Assert.NotNull(read);
        Assert.Equal(state.ReadAt, read.ReadAt);
        Assert.Equal(state.Tables, read.Tables);
        Assert.Equal(state.PlSqlObjects, read.PlSqlObjects);
        Assert.Equal(state.ForeignKeys.Select(SchemaCache.PairsOf), read.ForeignKeys.Select(SchemaCache.PairsOf));
        Assert.Equal(["ID"], Assert.Single(read.PrimaryKeys).Columns);
    }

    [Fact]
    public async Task Another_schema_or_another_connection_reads_nothing()
    {
        var store = Store();
        await store.SaveAsync(Connection, State(), Source, Ct);

        Assert.Null(await store.ReadAsync(Connection, "OTHER", Source, Ct));
        Assert.Null(await store.ReadAsync(Guid.NewGuid(), Owner, Source, Ct));
    }

    public static TheoryData<string> UnusableFiles => new()
    {
        "not json at all",
        """{"Version":99,"State":null}""",
        """{"Version":1}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":null,"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[null],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[{"Owner":"APP","Name":null,"Kind":0}],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[{"Owner":"APP","Name":"A","Kind":0},{"Owner":"APP","Name":"A","Kind":0}],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[],"PlSqlObjects":[],"ForeignKeys":[{"Name":"FK","From":{"Owner":"APP","Name":"A"},"FromColumns":null,"To":{"Owner":"APP","Name":"B"},"ToColumns":["ID"],"Source":0}],"PrimaryKeys":[]}}""",
        // Review WP-47: an empty name, and a foreign key with fewer columns on one side (the FK jump pairs the columns by position).
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[{"Owner":"APP","Name":"","Kind":0}],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[],"PlSqlObjects":[],"ForeignKeys":[{"Name":"FK","From":{"Owner":"APP","Name":"A"},"FromColumns":["A_ID","B_ID"],"To":{"Owner":"APP","Name":"B"},"ToColumns":["ID"],"Source":0}],"PrimaryKeys":[]}}""",
        // Review WP-87: a null entry or an empty column among the columns named like a key (a null entry made connecting fail).
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[],"KeyNamedColumns":[null]}}""",
        """{"Version":1,"State":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Tables":[],"PlSqlObjects":[],"ForeignKeys":[],"PrimaryKeys":[],"KeyNamedColumns":[{"Table":{"Owner":"APP","Name":"A"},"Column":""}]}}""",
    };

    /// <summary>A file cut short, edited by hand or of a newer version counts as no cache: the schema is read as before.</summary>
    [Theory]
    [MemberData(nameof(UnusableFiles))]
    public async Task An_unusable_file_reads_as_none(string content)
    {
        var store = Store();
        Directory.CreateDirectory(store.Directory);
        await File.WriteAllTextAsync(store.StatePath(Connection), content, Ct);

        Assert.Null(await store.ReadAsync(Connection, Owner, Source, Ct));
    }

    /// <summary>The store reads both switches at each use; without settings (tests) both are on.</summary>
    [Fact]
    public async Task With_the_cache_switched_off_nothing_is_written()
    {
        var store = Store(AppSettings.Default with { SchemaFromCache = false, SinceLastVisit = false });

        Assert.False(store.UseCache);
        Assert.False(store.UseSinceLastVisit);
        Assert.True(await store.SaveAsync(Connection, State(), Source, Ct));
        Assert.False(File.Exists(store.StatePath(Connection)));
        Assert.True(Store().UseCache && Store().UseSinceLastVisit);
    }

    /// <summary>
    /// WP-119: a state seen by a version that did not read INVISIBLE columns counts as nothing seen – each of them would be
    /// reported as new.
    /// </summary>
    [Fact]
    public async Task A_seen_state_of_an_older_structure_counts_as_nothing_seen()
    {
        var store = Store();
        Assert.True(await store.SaveSeenAsync(Connection, Seen([]), Source, Ct));
        var path = store.SeenPath(Connection);
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains("\"version\":4", text, StringComparison.Ordinal);

        await File.WriteAllTextAsync(path, text.Replace("\"version\":4", "\"version\":3", StringComparison.Ordinal), Ct);

        Assert.Null(await store.ReadSeenAsync(Connection, Owner, Source, Ct));
    }

    /// <summary>What was seen compares with itself read back without a difference: nothing counts as changed after a restart.</summary>
    [Fact]
    public async Task A_seen_state_read_back_compares_without_differences()
    {
        var store = Store();
        var seen = Seen(["table|APP.KUNDEN"]);

        Assert.True(await store.SaveSeenAsync(Connection, seen, Source, Ct));
        var read = await store.ReadSeenAsync(Connection, Owner, Source, Ct);

        Assert.NotNull(read);
        Assert.Equal(seen.SeenAt, read.SeenAt);
        Assert.Empty(SinceLastVisit.ObjectChanges(seen.Snapshot, read.Snapshot));
        Assert.Empty(SinceLastVisit.PlSqlChanges(seen.PlSqlObjects, read.PlSqlObjects));
        Assert.Equal(["table|APP.KUNDEN"], read.ModelIssues);
    }

    [Fact]
    public async Task A_seen_state_without_a_model_keeps_null()
    {
        var store = Store();
        await store.SaveSeenAsync(Connection, Seen(), Source, Ct);

        Assert.Null((await store.ReadSeenAsync(Connection, Owner, Source, Ct))!.ModelIssues);
        Assert.Null(await store.ReadSeenAsync(Connection, "OTHER", Source, Ct));
    }

    [Theory]
    [InlineData("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":null,"PlSqlObjects":[],"ModelIssues":null}""")]
    [InlineData("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Objects":[{"Name":"A","Kind":0,"Columns":null,"Constraints":[],"Indexes":[]}]},"PlSqlObjects":[],"ModelIssues":null}""")]
    [InlineData("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Objects":[{"Name":"A","Kind":0,"Columns":[],"Constraints":[],"Indexes":[{"Owner":"APP","Name":"I","IndexType":"NORMAL","Unique":false,"Status":"VALID","Columns":[null]}]}]},"PlSqlObjects":[],"ModelIssues":null}""")]
    [InlineData("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Objects":[]},"PlSqlObjects":[null],"ModelIssues":null}""")]
    [InlineData("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Objects":[]},"PlSqlObjects":[],"ModelIssues":[null]}""")]
    public async Task An_unusable_seen_file_reads_as_none(string content)
    {
        var store = Store();
        Directory.CreateDirectory(store.Directory);
        Task WriteAsync(string seen) => File.WriteAllTextAsync(store.SeenPath(Connection),
            $$"""{"Version":{{SchemaStateStore.CurrentSeenVersion}},"Seen":{{seen}},"Source":{{System.Text.Json.JsonSerializer.Serialize(Source)}}}""", Ct);

        // The frame is right (a new version left all cases at their version, and none looked at its content any more; R29, OT6).
        await WriteAsync("""{"Owner":"APP","SeenAt":"2026-11-30T08:00:00+01:00","Snapshot":{"Owner":"APP","ReadAt":"2026-11-30T08:00:00+01:00","Objects":[]},"PlSqlObjects":[],"ModelIssues":null}""");
        Assert.NotNull(await store.ReadSeenAsync(Connection, Owner, Source, Ct));

        await WriteAsync(content);
        Assert.Null(await store.ReadSeenAsync(Connection, Owner, Source, Ct));
    }

    /// <summary>A22: pointed at another database or login, the connection starts without what the files hold of the old one.</summary>
    [Fact]
    public async Task Files_of_another_database_count_as_none()
    {
        var store = Store();
        await store.SaveAsync(Connection, State(), Source, Ct);
        await store.SaveSeenAsync(Connection, Seen(), Source, Ct);
        await store.SaveLastAsync(Connection, Last(), Source, Ct);

        Assert.Null(await store.ReadLastAsync(Connection, Owner, "APP@db:1521/Y", Ct));
        Assert.Null(await store.ReadAsync(Connection, Owner, "APP@db:1521/Y", Ct));
        Assert.Null(await store.ReadSeenAsync(Connection, Owner, "APP@db:1521/Y", Ct));
        Assert.NotNull(await store.ReadAsync(Connection, Owner, Source, Ct));

        // a file from before says nothing about its database: still shown until the schema is read
        var path = store.StatePath(Connection);
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path, Ct)).Replace(",\"source\":" + System.Text.Json.JsonSerializer.Serialize(Source), "", StringComparison.Ordinal), Ct);
        Assert.DoesNotContain("db:1521", await File.ReadAllTextAsync(path, Ct), StringComparison.Ordinal);
        Assert.NotNull(await store.ReadAsync(Connection, Owner, "APP@db:1521/Y", Ct));
    }

    [Fact]
    public void The_source_names_database_and_login()
    {
        var profile = new ConnectionProfile(Connection, "ERP", ConnectionKind.Test, new HostPortAddress("db", 1521, "X", null), "app", null, false);

        Assert.Equal(Source, SchemaStateStore.SourceOf(profile));
        Assert.NotEqual(Source, SchemaStateStore.SourceOf(profile with { User = "app_read" }));
        Assert.NotEqual(Source, SchemaStateStore.SourceOf(profile with { Address = new HostPortAddress("db", 1521, "Y", null) }));
    }

    /// <summary>A10: a file held by another program is not "nothing seen" – the caller must not replace it.</summary>
    [Fact]
    public async Task A_seen_file_that_cannot_be_read_now_is_not_taken_for_none()
    {
        var store = Store();
        await store.SaveSeenAsync(Connection, Seen(), Source, Ct);
        await store.SaveLastAsync(Connection, Last(), Source, Ct);

        await using (File.Open(store.SeenPath(Connection), FileMode.Open, FileAccess.Read, FileShare.None))
        await using (File.Open(store.ReadPath(Connection), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => store.ReadSeenAsync(Connection, Owner, Source, Ct));
            await Assert.ThrowsAsync<IOException>(() => store.ReadLastAsync(Connection, Owner, Source, Ct)); // WP-120: the change since then would be lost
        }

        Assert.NotNull(await store.ReadSeenAsync(Connection, Owner, Source, Ct));
    }

    /// <summary>A28: quoting such a name throws where the explorer shows the object.</summary>
    [Fact]
    public void A_name_Oracle_cannot_have_makes_the_state_unusable()
    {
        Assert.True(SchemaStateStore.IsComplete(State()));
        Assert.False(SchemaStateStore.IsComplete(State() with { Tables = [new TableSummary(Owner, "A\"B", TableKind.Table)] }));
        Assert.False(SchemaStateStore.IsComplete(State() with { OtherSynonyms = [new OtherSynonym(new SynonymInfo(Owner, ""), "ERP", "PRODUKT", null)] }));
    }

    [Fact]
    public async Task Forgetting_a_connection_removes_its_files()
    {
        var store = Store();
        await store.SaveAsync(Connection, State(), Source, Ct);
        await store.SaveSeenAsync(Connection, Seen(), Source, Ct);

        await store.SaveLastAsync(Connection, Last(), Source, Ct);

        var halfWritten = store.SeenPath(Connection) + ".tmp"; // by a crash (deep review 3.86.0 schema-objects, A12)
        await File.WriteAllTextAsync(halfWritten, "{", Ct);

        Assert.Empty(await store.ForgetAsync(Connection));
        Assert.Empty(await store.ForgetAsync(Connection)); // nothing left: no error
        Assert.False(File.Exists(halfWritten));

        Assert.False(File.Exists(store.StatePath(Connection)));
        Assert.False(File.Exists(store.SeenPath(Connection)));
        Assert.False(File.Exists(store.ReadPath(Connection)));

        // Review WP-120, K7: a check that was still comparing writes after it – until the connection is saved once more.
        Assert.True(await store.SaveLastAsync(Connection, Last(), Source, Ct));
        Assert.False(File.Exists(store.ReadPath(Connection)));
        await store.AllowAsync(Connection);
        await store.SaveLastAsync(Connection, Last(), Source, Ct);
        Assert.True(File.Exists(store.ReadPath(Connection)));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the structure read last is refused like the seen one: a stamp without a name, an object twice, a file of an older version.</summary>
    [Fact]
    public async Task An_unusable_file_of_the_structure_read_last_counts_as_none()
    {
        var store = Store();
        async Task<LastReadState?> KeptAsync(LastReadState last)
        {
            Assert.True(await store.SaveLastAsync(Connection, last, Source, Ct));
            return await store.ReadLastAsync(Connection, Owner, Source, Ct);
        }

        Assert.NotNull(await KeptAsync(Last(new ObjectStamp("KUNDEN", "TABLE", "VALID", null))));
        Assert.Null(await KeptAsync(Last(new ObjectStamp(null!, "TABLE", "VALID", null))));
        var last = Last();
        Assert.Null(await KeptAsync(last with { Snapshot = last.Snapshot with { Objects = [.. last.Snapshot.Objects, last.Snapshot.Objects[0]] } }));

        await KeptAsync(last);
        var path = store.ReadPath(Connection);
        var text = await File.ReadAllTextAsync(path, Ct);
        var older = text.Replace($"\"version\":{SchemaStateStore.CurrentSeenVersion}", $"\"version\":{SchemaStateStore.CurrentSeenVersion - 1}", StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(text, older);
        await File.WriteAllTextAsync(path, older, Ct);
        Assert.Null(await store.ReadLastAsync(Connection, Owner, Source, Ct));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A12: a file another program holds stays, and is named – it holds definitions of the schema.</summary>
    [Fact]
    public async Task A_file_that_cannot_be_removed_is_named()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux removes a file that is held.");
        var store = Store();
        Assert.Empty(await store.ForgetAsync(Guid.NewGuid())); // nothing was ever kept
        await store.SaveLastAsync(Connection, Last(), Source, Ct);
        await store.SaveSeenAsync(Connection, Seen(), Source, Ct);
        await using var held = File.Open(store.ReadPath(Connection), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal([store.ReadPath(Connection)], await store.ForgetAsync(Connection));
        Assert.False(File.Exists(store.SeenPath(Connection)));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A19: what a column works out from its parts made a third of a file of dozens of megabytes, and nobody reads it back.</summary>
    [Fact]
    public async Task What_a_column_works_out_is_not_kept()
    {
        var store = Store();
        await store.SaveLastAsync(Connection, Last(), Source, Ct);

        var text = await File.ReadAllTextAsync(store.ReadPath(Connection), Ct);

        Assert.Contains("\"dataType\"", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("displayType", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("needsValue", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("canStayUnknown", text, StringComparison.OrdinalIgnoreCase);
    }
}
