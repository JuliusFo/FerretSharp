using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.Workspaces;

/// <summary>WP-112: where the windows were and which connections the other windows showed, for opening them again.</summary>
public sealed class WindowLayoutTests : IDisposable
{
    private static readonly Guid Dev = Guid.NewGuid(), Test = Guid.NewGuid(), Prod = Guid.NewGuid(), Abnahme = Guid.NewGuid();
    private static readonly WindowPlace MainPlace = new(10, 20, 1440, 900, Pixels: new PixelBounds(15, 30, 2160, 1350, 144));
    private static readonly WindowPlace SecondPlace = new(1940, 40, 1200, 800, Maximized: true);

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string File => _folder.Combine("windows.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_places_and_connections_of_the_windows_come_back_after_a_restart()
    {
        var second = Guid.NewGuid();
        var layout = new WindowLayout(File);
        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod, Test])], [Dev], null, Ct);

        var loaded = new WindowLayout(File);
        await loaded.LoadAsync(Ct);

        Assert.Equal(MainPlace, loaded.Main);
        var window = loaded.WindowOf(Test);
        Assert.NotNull(window);
        Assert.Equal(second, window.Id);
        Assert.Equal(SecondPlace, window.Place);
        Assert.Equal([Prod, Test], window.Connections);
        Assert.Null(loaded.WindowOf(Dev)); // in the main window
    }

    /// <summary>
    /// The last place of a tab's window of its own (WP-115) comes back after a restart and stays when the windows are saved;
    /// an unusable one (hand edit) is not used.
    /// </summary>
    [Fact]
    public async Task The_place_of_the_last_tab_window_comes_back_and_survives_saving_the_windows()
    {
        var layout = new WindowLayout(File);
        await layout.SaveSatelliteAsync(SecondPlace, Ct);
        await layout.SaveAsync(MainPlace, [], [Dev], null, Ct);

        var loaded = new WindowLayout(File);
        await loaded.LoadAsync(Ct);
        Assert.Equal(SecondPlace, loaded.Satellite);
        Assert.Equal(MainPlace, loaded.Main);

        await loaded.SaveSatelliteAsync(new WindowPlace(0, 0, 20, 20), Ct);
        Assert.Null(loaded.Satellite);
    }

    /// <summary>
    /// A connection disconnected in a window stays in it (connecting it opens that window again); one open in another
    /// window leaves it, and a window without connections is forgotten.
    /// </summary>
    [Fact]
    public async Task A_connection_counts_in_its_window_until_it_is_open_in_another()
    {
        Guid second = Guid.NewGuid(), third = Guid.NewGuid();
        var layout = new WindowLayout(File);
        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod, Test])], [Dev], null, Ct);

        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod])], [Dev], null, Ct); // Test disconnected
        Assert.Equal(second, layout.WindowOf(Test)?.Id);

        await layout.SaveAsync(MainPlace, [new WindowSlot(third, null, [Test])], [Dev], null, Ct); // second closed, Prod disconnected
        Assert.Equal(third, layout.WindowOf(Test)?.Id);
        Assert.Equal(second, layout.WindowOf(Prod)?.Id);

        await layout.SaveAsync(MainPlace, [], [Dev, Prod, Test], null, Ct); // both back in the main window
        Assert.Empty(layout.Windows);
    }

    [Theory]
    [InlineData("""{ "version": 1, "windows": [ { "id": "00000000-0000-0000-0000-000000000000", "connections": [] } ] }""")]
    [InlineData("""{ "version": 1, "main": { "left": 0, "top": 0, "width": 0, "height": 0 }, "windows": null }""")]
    [InlineData("""{ "version": 1, "main": { "left": 0, "top": 0, "width": 1e9, "height": 800 } }""")]
    [InlineData("""{ "version": 1, "main": { "left": -1e12, "top": 0, "width": 1200, "height": 800 } }""")]
    [InlineData("kaputt")]
    public async Task A_broken_or_hand_edited_file_remembers_nothing_of_what_it_cannot_use(string content)
    {
        await System.IO.File.WriteAllTextAsync(File, content, Ct);
        var layout = new WindowLayout(File);

        await layout.LoadAsync(Ct);

        Assert.Null(layout.Main);
        Assert.Empty(layout.Windows);
    }

    /// <summary>Review WP-112: a deleted connection is forgotten, a window with only deleted ones with it.</summary>
    [Fact]
    public async Task A_deleted_connection_and_a_window_left_without_connections_are_forgotten()
    {
        var layout = new WindowLayout(File);
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod, Test]), new WindowSlot(third, null, [Abnahme])], [Dev], null, Ct);

        await layout.SaveAsync(MainPlace, [], [], new HashSet<Guid> { Dev, Prod }, Ct); // Test and Abnahme deleted, all disconnected

        var read = new WindowLayout(File);
        await read.LoadAsync(Ct);
        var kept = Assert.Single(read.Windows);
        Assert.Equal(second, kept.Id);
        Assert.Equal([Prod], kept.Connections);
    }

    [Fact]
    public async Task A_file_of_a_newer_FerretSharp_stays_as_it_is()
    {
        const string newer = """{ "version": 99, "somethingNew": true }""";
        await System.IO.File.WriteAllTextAsync(File, newer, Ct);
        var layout = new WindowLayout(File);
        await layout.LoadAsync(Ct);

        await layout.SaveAsync(MainPlace, [new WindowSlot(Guid.NewGuid(), null, [Prod])], [], null, Ct);

        Assert.Equal(newer, await System.IO.File.ReadAllTextAsync(File, Ct));
        Assert.NotNull(layout.WindowOf(Prod)); // in memory until quitting
    }
}
