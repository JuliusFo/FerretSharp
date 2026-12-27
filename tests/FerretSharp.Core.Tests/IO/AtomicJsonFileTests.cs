using System.Text.Json;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Tests.Connections;

namespace FerretSharp.Core.Tests.IO;

public sealed class AtomicJsonFileTests : IDisposable
{
    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Doc(int Version, string Text);

    private sealed class Broken
    {
        public string Text => throw new InvalidOperationException("kaputt");
    }

    [Fact]
    public async Task Creates_the_directory_and_replaces_the_file()
    {
        var path = _folder.Combine("sub", "doc.json");

        await AtomicJsonFile.WriteAsync(path, new Doc(1, "eins"), JsonSerializerOptions.Web, Ct);
        await AtomicJsonFile.WriteAsync(path, new Doc(2, "zwei"), JsonSerializerOptions.Web, Ct);

        Assert.Equal(new Doc(2, "zwei"), JsonSerializer.Deserialize<Doc>(await File.ReadAllTextAsync(path, Ct), JsonSerializerOptions.Web));
        Assert.False(File.Exists(path + ".tmp"));
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS4: called from the UI thread, reading, writing and forcing to the disk ran there. A write under way
    /// is waited for before the app exits.
    /// </summary>
    [Fact]
    public async Task Files_are_read_and_written_off_the_ui_thread()
    {
        using var ui = new UiThread();
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var options = new JsonSerializerOptions { Converters = { new ThreadNoting(threads) } };
        var path = _folder.Combine("threads.json");

        await ui.RunAsync(async () =>
        {
            var writing = AtomicJsonFile.WriteAsync(path, new Noted(), options, Ct);
            await AtomicJsonFile.WhenWrittenAsync();
            Assert.True(writing.IsCompletedSuccessfully);
            await VersionedJsonFile.ReadAsync<Noted>(path, 1, options, Ct);
        });

        Assert.Equal(2, threads.Count);
        Assert.DoesNotContain(ui.ThreadId, threads);
    }

    /// <summary>
    /// Code review of R28, 4: of several changes right before quitting only the first was written – the next waited for the UI thread,
    /// which the exit blocks.
    /// </summary>
    [Theory]
    [InlineData("settings")]
    [InlineData("connections")]
    [InlineData("favorites")]
    [InlineData("comparisons")]
    [InlineData("groups")]
    public async Task Everything_saved_before_the_exit_is_written(string kind)
    {
        var path = _folder.Combine("file.json");
        using var ui = new UiThread();
        var settings = await AppSettingsService.OpenAsync(new SettingsStore(path), DateTimeOffset.Now, Ct);
        var connections = new ConnectionStore(path);
        var favorites = new FavoriteStore(path);
        var comparisons = new ComparisonStore(path);
        var groups = new ConnectionGroupState(path);
        Task Save(string name) => kind switch
        {
            "settings" => settings.UpdateAsync(s => s with { SqlScriptsPath = name }, Ct),
            "connections" => connections.SaveAsync(new ConnectionsFile([TestProfiles.HostPort(name)]), Ct),
            "favorites" => favorites.SaveAsync([new Favorite(SchemaObjectKind.Table, name)], Ct),
            "comparisons" => comparisons.UpdateAsync(_ => [new SavedComparison(Guid.NewGuid(), name, [])], Ct),
            _ => groups.SetOrderAsync([name], Ct),
        };

        var written = await ui.RunAsync(() =>
        {
            foreach (var name in new[] { "eins", "zwei", "drei" })
            {
                _ = Save(name);
            }

#pragma warning disable xUnit1031 // the exit blocks this thread, too (App.FinishWrites)
            // It waits for the saves of the whole process, those of the tests beside this one too: some hold theirs for a while (R34).
            Assert.True(Task.Run(AtomicJsonFile.WhenWrittenAsync).Wait(TimeSpan.FromMinutes(1)));
#pragma warning restore xUnit1031
            return Task.FromResult(File.ReadAllText(path));
        });

        Assert.Contains("\"drei\"", written);
    }

    private sealed record Noted;

    private sealed class ThreadNoting(System.Collections.Concurrent.ConcurrentBag<int> threads) : System.Text.Json.Serialization.JsonConverter<Noted>
    {
        public override Noted Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            threads.Add(Environment.CurrentManagedThreadId);
            reader.Skip();
            return new Noted();
        }

        public override void Write(Utf8JsonWriter writer, Noted value, JsonSerializerOptions options)
        {
            threads.Add(Environment.CurrentManagedThreadId);
            writer.WriteStartObject();
            writer.WriteEndObject();
        }
    }

    [Fact]
    public async Task A_failed_write_keeps_the_old_file_and_removes_the_temporary_one()
    {
        var path = _folder.Combine("doc.json");
        await AtomicJsonFile.WriteAsync(path, new Doc(1, "eins"), JsonSerializerOptions.Web, Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => AtomicJsonFile.WriteAsync(path, new Broken(), JsonSerializerOptions.Web, Ct));

        Assert.Equal(new Doc(1, "eins"), JsonSerializer.Deserialize<Doc>(await File.ReadAllTextAsync(path, Ct), JsonSerializerOptions.Web));
        Assert.False(File.Exists(path + ".tmp"));
    }

    public void Dispose()
    {
        _folder.Dispose();
    }
}
