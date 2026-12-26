using System.Text.Json;
using FerretSharp.Core.IO;

namespace FerretSharp.Core.Tests.IO;

/// <summary>R5b (review 3.31.0, B2): one way to read FerretSharp's own versioned JSON files; the stores decide what a state means.</summary>
public sealed class VersionedJsonFileTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private sealed record Doc(int Version, IReadOnlyList<string?>? Items, Shape? Shape = null);

    [System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "circle")]
    private abstract record Shape;

    private sealed record Circle(int Radius) : Shape;

    private string File1 => _folder.Combine("doc.json");

    private Task<JsonFileRead<Doc>> ReadAsync(string json, Func<Doc, bool>? complete = null)
    {
        File.WriteAllText(File1, json);
        return VersionedJsonFile.ReadAsync(File1, 1, JsonFiles.Options, Ct, complete,
            doc => doc with { Items = (doc.Items ?? []).OfType<string>().ToList() });
    }

    [Fact]
    public async Task A_missing_file_is_missing() =>
        Assert.Equal(JsonFileState.Missing, (await VersionedJsonFile.ReadAsync<Doc>(File1, 1, JsonFiles.Options, Ct)).State);

    /// <summary>
    /// Review 3.84.0 saved-state, GS1: whatever cannot be opened for another reason than "not found" is there but not readable –
    /// File.Exists says no to a share that does not answer, too. Played by a folder: it exists, but not as a file.
    /// </summary>
    [Fact]
    public async Task What_cannot_be_opened_for_another_reason_is_not_missing()
    {
        Assert.False(File.Exists(_folder.Path));

        var read = await VersionedJsonFile.ReadAsync<Doc>(_folder.Path, 1, JsonFiles.Options, Ct);

        Assert.Equal(JsonFileState.Unreadable, read.State);
    }

    [Fact]
    public async Task A_good_file_is_read_and_normalized()
    {
        var read = await ReadAsync("""{ "version": 1, "items": ["a", null, "b"] }""");

        Assert.Equal((JsonFileState.Ok, 1), (read.State, read.Version));
        Assert.Equal(["a", "b"], read.Document!.Items!);
    }

    [Fact]
    public async Task Null_collections_become_empty() =>
        Assert.Empty((await ReadAsync("""{ "version": 1, "items": null }""")).Document!.Items!);

    /// <summary>The version first: a newer file with a shape this FerretSharp cannot read is newer, not broken.</summary>
    [Fact]
    public async Task A_newer_file_is_not_deserialized()
    {
        var read = await ReadAsync("""{ "version": 2, "items": 42, "shape": { "type": "square" } }""");

        Assert.Equal((JsonFileState.Newer, 2, null), (read.State, read.Version, read.Document));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "version": 1 }""")]
    public async Task No_document_or_an_incomplete_one_is_empty(string json) =>
        Assert.Equal(JsonFileState.Empty, (await ReadAsync(json, complete: d => d.Items is not null)).State);

    /// <summary>Deep review 3.84.0 outside-input: a version written as text threw an InvalidOperationException nobody caught.</summary>
    [Theory]
    [InlineData("\"1\"", JsonFileState.Ok)]
    [InlineData("\"2\"", JsonFileState.Newer)]
    [InlineData("\"x\"", JsonFileState.Broken)]
    [InlineData("[]", JsonFileState.Broken)]
    public async Task A_version_that_is_no_number_does_not_throw(string version, object state) =>
        Assert.Equal(state, (await ReadAsync($$"""{ "version": {{version}}, "items": [] }""")).State);

    [Theory]
    [InlineData("{ kaputt")]
    [InlineData("""{ "version": 1, "items": 42 }""")]
    [InlineData("""{ "version": 1, "items": [], "shape": { "radius": 3 } }""")] // no "type": NotSupportedException
    public async Task No_json_or_a_shape_that_does_not_fit_is_broken(string json)
    {
        var read = await ReadAsync(json);

        Assert.Equal(JsonFileState.Broken, read.State);
        Assert.NotNull(read.Error);
    }

    /// <summary>
    /// Second review pass of fix/robustness: read as text, a file saved as ANSI by hand ("Müller" with the byte 0xFC) was read
    /// with U+FFFD in its place, and the next save kept it. It is broken, without text to mend; a BOM is no problem.
    /// </summary>
    [Fact]
    public async Task A_file_that_is_no_utf8_is_broken_and_a_bom_is_read()
    {
        File.WriteAllBytes(File1, [.. "{ \"version\": 1, \"items\": [\"M"u8, 0xFC, .. "ller\"] }"u8]);
        var ansi = await VersionedJsonFile.ReadAsync<Doc>(File1, 1, JsonFiles.Options, Ct);
        File.WriteAllBytes(File1, [0xEF, 0xBB, 0xBF, .. "{ \"version\": 1, \"items\": [\"Müller\"] }"u8]);
        var bom = await VersionedJsonFile.ReadAsync<Doc>(File1, 1, JsonFiles.Options, Ct);

        Assert.Equal((JsonFileState.Broken, null), (ansi.State, ansi.Content));
        Assert.Equal("Die Datei ist nicht als UTF-8 gespeichert.", ansi.Error?.Message);
        Assert.Equal(["Müller"], bom.Document!.Items!);
    }

    [Fact]
    public async Task A_locked_file_is_unreadable()
    {
        File.WriteAllText(File1, """{ "version": 1, "items": [] }""");
        using var locked = new FileStream(File1, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var read = await VersionedJsonFile.ReadAsync<Doc>(File1, 1, JsonFiles.Options, Ct);

        Assert.Equal(JsonFileState.Unreadable, read.State);
        Assert.IsAssignableFrom<IOException>(read.Error);
    }

    [Fact]
    public void A_copy_of_a_file_is_kept_once()
    {
        File.WriteAllText(File1, "{ kaputt");
        var now = new DateTimeOffset(2026, 10, 14, 9, 30, 0, TimeSpan.Zero);

        var copy = VersionedJsonFile.KeepCopy(File1, now);
        var again = VersionedJsonFile.KeepCopy(File1, now.AddMinutes(1));

        Assert.Equal(File1 + ".bad-20261014-093000", copy);
        Assert.Equal(copy, again);
        Assert.Equal("{ kaputt", File.ReadAllText(copy));
    }
}
