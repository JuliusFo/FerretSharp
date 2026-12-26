using FerretSharp.Core.Connections;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Tests.Connections;

namespace FerretSharp.Core.Tests.IO;

/// <summary>
/// Review 3.84.0 saved-state, GS1: the data folder on a share that did not answer at the start looked empty, and the first save
/// after it was back replaced the file with the little in memory. A file that was missing when read is created, never replaced.
/// </summary>
public sealed class FilesThatComeBackTests : IDisposable
{
    private const string Before = """{ "version": 1, "kept": "what the user had" }""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("connections")]
    [InlineData("settings")]
    [InlineData("favorites")]
    [InlineData("presets")]
    public async Task A_file_missing_when_read_is_not_replaced_once_it_is_there(string kind)
    {
        var path = _folder.Combine("file.json");
        Func<Task> save;
        switch (kind)
        {
            case "connections":
                var connections = new ConnectionStore(path);
                await connections.LoadAsync(Ct);
                save = () => connections.SaveAsync(new ConnectionsFile([TestProfiles.HostPort()]), Ct);
                break;
            case "settings":
                var settings = await AppSettingsService.OpenAsync(new SettingsStore(path), DateTimeOffset.Now, Ct);
                save = () => settings.UpdateAsync(s => s with { ExplorerWidth = 300 }, Ct);
                break;
            case "favorites":
                var favorites = new FavoriteStore(path);
                await favorites.LoadAsync(Ct);
                save = () => favorites.SaveAsync([new Favorite(SchemaObjectKind.Table, "KUNDE")], Ct);
                break;
            default:
                var presets = new FilterPresetStore(path);
                await presets.LoadAsync(Ct);
                save = () => presets.SaveAsync([], Ct);
                break;
        }

        await File.WriteAllTextAsync(path, Before, Ct);
        var error = await Assert.ThrowsAsync<IOException>(save);

        Assert.Contains("starte FerretSharp neu", error.Message);
        Assert.Equal(Before, await File.ReadAllTextAsync(path, Ct));

        // On a real first start it is created, and the next save replaces it as ever.
        File.Delete(path);
        await save();
        await save();
        Assert.NotEqual(Before, await File.ReadAllTextAsync(path, Ct));
    }
}
