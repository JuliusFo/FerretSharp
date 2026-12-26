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
}
