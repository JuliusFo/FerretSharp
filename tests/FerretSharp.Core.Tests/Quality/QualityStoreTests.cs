using FerretSharp.Core.Quality;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.Quality;

/// <summary>The last results per connection (WP-43): numbers and times, no values; docs/architecture.md 1.7.</summary>
public sealed class QualityStoreTests : IDisposable
{
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly DateTimeOffset At = new(2026, 12, 28, 14, 32, 0, TimeSpan.Zero);

    private static readonly QualityState State = new(
        [new(new("SHOP", "AUFTRAG"), ["BEARBEITER_ID"], new("SHOP", "MITARBEITER"), ["ID"], 12, 3, At)],
        [new(new("SHOP", "KUNDEN"), "KUNDENART", 2, At)],
        new(["SEQ_RECHNUNG"], At));

    private readonly TestFolder _folder = new();
    private readonly QualityStore _store;

    public QualityStoreTests() => _store = new(_folder.Path);

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string File => Path.Combine(_folder.Path, $"{Id:N}.json");

    private Task<QualityState> ReadAsync(string source = "FERRET@db", string owner = "SHOP") => new QualityStore(_folder.Path).ReadAsync(Id, source, owner, Ct);

    [Fact]
    public async Task What_was_found_last_is_there_after_a_restart()
    {
        Assert.True(await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct));

        var read = await ReadAsync();

        Assert.Equal(12, Assert.Single(read.Relations).Rows);
        Assert.Equal(["BEARBEITER_ID"], read.Relations[0].FromColumns);
        Assert.Equal((2, At), (Assert.Single(read.Enums).Unknown, read.Enums[0].At));
        Assert.Equal(["SEQ_RECHNUNG"], read.Sequences!.Behind);
    }

    [Theory]
    [InlineData("OTHER@db", "SHOP")]
    [InlineData("FERRET@db", "OTHER")]
    public async Task Results_of_another_database_login_or_schema_count_as_none(string source, string owner)
    {
        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);

        Assert.Same(QualityState.None, await ReadAsync(source, owner));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("""{"version":1,"source":"FERRET@db","owner":"SHOP","relations":[null,{"rows":3}],"enums":[{"table":null}],"sequences":{"at":"2026-12-28T14:32:00Z"}}""")]
    public async Task A_broken_file_or_entry_is_nothing_checked_and_the_next_check_replaces_it(string content)
    {
        await System.IO.File.WriteAllTextAsync(File, content, Ct);

        var read = await ReadAsync();
        Assert.Empty(read.Relations);
        Assert.Empty(read.Enums);
        Assert.Null(read.Sequences);

        await _store.ReadAsync(Id, "FERRET@db", "SHOP", Ct);
        Assert.True(await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct));
        Assert.Single((await ReadAsync()).Relations);
    }

    [Fact]
    public async Task A_file_of_a_newer_version_stays()
    {
        const string newer = """{"version":2,"something":"else"}""";
        await System.IO.File.WriteAllTextAsync(File, newer, Ct);

        await _store.ReadAsync(Id, "FERRET@db", "SHOP", Ct);
        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);

        Assert.Equal(newer, await System.IO.File.ReadAllTextAsync(File, Ct));
    }

    /// <summary>Review WP-43, 9: held by a backup while the page loaded, the file lost every number the next check did not count again.</summary>
    [Fact]
    public async Task Numbers_of_a_file_that_was_held_while_loading_are_kept_beside_the_new_ones()
    {
        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);
        var later = new QualityStore(_folder.Path);
        await using (new FileStream(File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Same(QualityState.None, await later.ReadAsync(Id, "FERRET@db", "SHOP", Ct));
        }

        var other = State.Relations[0] with { FromColumns = ["VERTRETER_ID"], Rows = 7 };
        Assert.True(await later.SaveAsync(Id, "FERRET@db", "SHOP", new([other], [State.Enums[0] with { Unknown = 5 }], null), Ct));

        var read = await ReadAsync();
        Assert.Equal([7L, 12L], read.Relations.Select(r => r.Rows));
        Assert.Equal(5, Assert.Single(read.Enums).Unknown); // the new number of the same column
        Assert.Equal(["SEQ_RECHNUNG"], read.Sequences!.Behind);

        // A long run saves more than once, and whoever saves never learned of the old numbers (second pass of the review).
        Assert.True(await later.SaveAsync(Id, "FERRET@db", "SHOP", new([other with { Rows = 8 }], [], null), Ct));
        Assert.Equal([8L, 12L], (await ReadAsync()).Relations.Select(r => r.Rows));

        await later.ReadAsync(Id, "FERRET@db", "SHOP", Ct); // now it knows them all: what it leaves out is gone
        Assert.True(await later.SaveAsync(Id, "FERRET@db", "SHOP", new([other], [], null), Ct));
        Assert.Single((await ReadAsync()).Relations);
    }

    [Fact]
    public async Task A_check_that_ends_after_the_connection_was_deleted_brings_no_file_back()
    {
        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);
        Assert.Empty(await _store.DeleteAsync(Id, Ct));

        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);
        Assert.False(System.IO.File.Exists(File));

        await _store.AllowAsync(Id, Ct);
        await _store.SaveAsync(Id, "FERRET@db", "SHOP", State, Ct);
        Assert.True(System.IO.File.Exists(File));
    }
}
