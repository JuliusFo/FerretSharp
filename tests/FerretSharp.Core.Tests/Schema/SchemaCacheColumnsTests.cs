using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using NSubstitute;

namespace FerretSharp.Core.Tests.Schema;

/// <summary>The columns of whole schemas the C# model comparison and the quick open box share (WP-88).</summary>
public class SchemaCacheColumnsTests
{
    private const string Owner = "APP";
    private static readonly TableSummary Kunden = new(Owner, "KUNDEN", TableKind.Table);
    private static readonly TableSummary Produkt = new("ERP", "PRODUKT", TableKind.Table, new SynonymInfo(Owner, "S_PRODUKT"));

    private readonly ISchemaReader _reader = Substitute.For<ISchemaReader>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public SchemaCacheColumnsTests()
    {
        _reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns([Kunden]);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([Produkt], []));
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(Columns(("KUNDEN", "KUNDE_ID"), ("KUNDEN", "ORT"), ("BIN$X", "ID")));
        // ERP has more tables than the synonym reaches: only PRODUKT is listed
        _reader.GetColumnsAsync("ERP", Arg.Any<CancellationToken>()).Returns(Columns(("PRODUKT", "PRODUKT_ID"), ("LAGER", "LAGER_ID")));
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>> Columns(params (string Table, string Column)[] columns) =>
        columns.GroupBy(c => c.Table).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<ColumnInfo>)[.. g.Select((c, i) => new ColumnInfo(c.Column, "NUMBER", null, false, null, null, true, false, null, i + 1))]);

    private async Task<SchemaCache> LoadedAsync()
    {
        var cache = new SchemaCache(_reader, Owner);
        await cache.LoadAsync(Ct);
        return cache;
    }

    [Fact]
    public async Task The_columns_of_a_schema_are_read_once_until_the_schema_is_read_again()
    {
        var cache = await LoadedAsync();

        var first = await cache.GetColumnsAsync(Owner, Ct);
        Assert.Same(first, await cache.GetColumnsAsync(Owner, Ct));
        await _reader.Received(1).GetColumnsAsync(Owner, Arg.Any<CancellationToken>());

        var version = cache.ColumnsVersion;
        await cache.RefreshAsync(Ct);
        Assert.NotEqual(version, cache.ColumnsVersion);
        await cache.GetColumnsAsync(Owner, Ct);
        await _reader.Received(2).GetColumnsAsync(Owner, Arg.Any<CancellationToken>());

        version = cache.ColumnsVersion;
        cache.ForgetColumns(); // the C# model loads again (review WP-88)
        Assert.NotEqual(version, cache.ColumnsVersion);
        await cache.GetColumnsAsync(Owner, Ct);
        await _reader.Received(3).GetColumnsAsync(Owner, Arg.Any<CancellationToken>());
    }

    /// <summary>The read is shared: a caller giving up (the model load cancelled) leaves it to the others (review WP-88).</summary>
    [Fact]
    public async Task A_caller_giving_up_leaves_the_shared_read_to_the_others()
    {
        var read = new TaskCompletionSource<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(read.Task);
        var cache = await LoadedAsync();
        using var giveUp = new CancellationTokenSource();

        var cancelled = cache.GetColumnsAsync(Owner, giveUp.Token);
        var other = cache.GetColumnsAsync(Owner, Ct);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        read.SetResult(Columns(("KUNDEN", "KUNDE_ID")));

        Assert.Equal(["KUNDEN"], (await other).Keys);
        Assert.Equal(["KUNDEN"], (await cache.GetColumnsAsync(Owner, Ct)).Keys);
        await _reader.Received(1).GetColumnsAsync(Owner, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_failed_read_of_the_columns_is_read_again()
    {
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromException<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(new InvalidOperationException("boom")),
            _ => Task.FromResult(Columns(("KUNDEN", "KUNDE_ID"))));
        var cache = await LoadedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetColumnsAsync(Owner, Ct));

        Assert.Equal(["KUNDEN"], (await cache.GetColumnsAsync(Owner, Ct)).Keys);
    }

    /// <summary>Review 3.83.0, A25: with nobody waiting any more the failure stayed, and the next search showed it without reading.</summary>
    [Fact]
    public async Task A_read_that_fails_after_its_caller_gave_up_is_read_again()
    {
        var read = new TaskCompletionSource<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>();
        _reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns(_ => read.Task, _ => Task.FromResult(Columns(("KUNDEN", "KUNDE_ID"))));
        var cache = await LoadedAsync();
        using var giveUp = new CancellationTokenSource();
        var cancelled = cache.GetColumnsAsync(Owner, giveUp.Token);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        read.SetException(new InvalidOperationException("boom")); // continues the read right here

        Assert.Equal(["KUNDEN"], (await cache.GetColumnsAsync(Owner, Ct)).Keys);
    }

    [Fact]
    public async Task The_search_columns_are_those_of_the_listed_tables_of_every_owner()
    {
        var cache = await LoadedAsync();

        var columns = (await cache.GetSearchColumnsAsync(Ct)).Tables;

        Assert.Equal(["KUNDEN.KUNDE_ID", "KUNDEN.ORT", "S_PRODUKT.PRODUKT_ID"],
            columns.SelectMany(t => t.Columns.Select(c => $"{t.Table.DisplayName}.{c.Name}")));
    }

    /// <summary>
    /// Deep review 3.84.0 schema-objects, A9: one public synonym into a schema too large to read took the columns of the own one with it.
    /// </summary>
    [Fact]
    public async Task Another_schema_that_cannot_be_read_is_left_out_and_named()
    {
        _reader.GetColumnsAsync("ERP", Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(new DatabaseException("too long")));
        var cache = await LoadedAsync();

        var columns = await cache.GetSearchColumnsAsync(Ct);

        Assert.Equal(["KUNDEN"], columns.Tables.Select(t => t.Table.Name));
        Assert.Equal(["ERP"], columns.NotRead);
    }

    [Theory]
    [InlineData("ERP", true)] // the connection went: nothing more is asked
    [InlineData(Owner, false)] // the own schema is what is searched
    public async Task A_lost_connection_or_the_own_schema_not_read_fails_the_search(string owner, bool lost)
    {
        _reader.GetColumnsAsync(owner, Arg.Any<CancellationToken>()).Returns(
            Task.FromException<IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(new DatabaseException("gone") { IsConnectionLost = lost }));
        var cache = await LoadedAsync();

        await Assert.ThrowsAsync<DatabaseException>(() => cache.GetSearchColumnsAsync(Ct));
    }

    /// <summary>
    /// Deep review 3.84.0 schema-objects, A6: an object listed by one synonym is found by the others, too – a private one still wins a name
    /// two objects share.
    /// </summary>
    [Fact]
    public async Task An_object_is_found_by_each_of_its_synonyms_also_from_the_kept_state()
    {
        var kunde = new TableRef("CORE", "KUNDE");
        PlSqlObjectSummary Unit(SynonymInfo synonym) => new("CORE", "PKG", PlSqlKind.Package, "VALID", null, synonym);
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets(
            [
                new TableSummary("CORE", "KUNDE", TableKind.Table, new SynonymInfo("PUBLIC", "KUNDEN_ALLE")),
                new TableSummary("CORE", "KUNDE", TableKind.Table, new SynonymInfo(Owner, "KD")),
                new TableSummary("CORE", "KUNDE", TableKind.Table, new SynonymInfo("PUBLIC", "S_PRODUKT")),
                Produkt,
            ],
            [Unit(new SynonymInfo("PUBLIC", "HELFER")), Unit(new SynonymInfo(Owner, "PKG_KD"))]));
        var loaded = await LoadedAsync();
        var filled = new SchemaCache(_reader, Owner);
        filled.Fill(loaded.State!);

        foreach (var cache in new[] { loaded, filled })
        {
            Assert.Equal("KD", cache.Find(kunde)!.DisplayName);
            Assert.Equal(kunde, cache.FindSynonym("KD")?.Ref);
            Assert.Equal(kunde, cache.FindSynonym("KUNDEN_ALLE")?.Ref);
            Assert.Equal(Produkt, cache.FindSynonym("S_PRODUKT"));
            Assert.Equal(["KUNDEN_ALLE", "S_PRODUKT"], cache.OtherSynonymsOf(kunde).Select(s => s.Name));
            Assert.Equal(["KD"], ObjectSearch.FindTables(cache.Tables, "kunden alle", synonyms: cache.OtherSynonymsOf).Select(t => t.DisplayName));
            Assert.Equal(["PKG_KD"], ObjectSearch.FindPlSql(cache.PlSqlObjects, "helfer", cache.OtherSynonymsOf).Select(u => u.DisplayName));
            Assert.Empty(cache.OtherSynonymsOf(Produkt.Ref));
        }
    }

    [Fact]
    public async Task What_waits_for_the_schema_read_from_the_database_goes_on_after_the_first_load()
    {
        var cache = new SchemaCache(_reader, Owner);
        cache.Fill(new SchemaState(Owner, DateTimeOffset.Now, [], [], [], []));
        cache.EndCheck();
        Assert.False(cache.WhenRead.IsCompleted);

        await cache.LoadAsync(Ct);

        Assert.True(cache.WhenRead.IsCompletedSuccessfully);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the schema's own columns first, also if a synonym into another one is listed before.</summary>
    [Fact]
    public async Task The_own_columns_are_read_first()
    {
        _reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(new SynonymTargets([Produkt with { Synonym = new SynonymInfo(Owner, "A_PRODUKT") }], []));
        var asked = new List<string>();
        _reader.GetColumnsAsync(Arg.Do<string>(asked.Add), Arg.Any<CancellationToken>()).Returns(Columns(("X", "ID")));

        await (await LoadedAsync()).GetSearchColumnsAsync(Ct);

        Assert.Equal([Owner, "ERP"], asked);
    }
}
