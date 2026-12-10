using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.Workspaces;

/// <summary>WP-112: where the windows were and which connections the other windows showed, for opening them again.</summary>
public sealed class WindowLayoutTests : IDisposable
{
    private static readonly Guid Dev = Guid.NewGuid(), Test = Guid.NewGuid(), Prod = Guid.NewGuid();
    private static readonly WindowPlace MainPlace = new(10, 20, 1440, 900);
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
        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod, Test])], [Dev], Ct);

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
    /// A connection disconnected in a window stays in it (connecting it opens that window again); one open in another
    /// window leaves it, and a window without connections is forgotten.
    /// </summary>
    [Fact]
    public async Task A_connection_counts_in_its_window_until_it_is_open_in_another()
    {
        Guid second = Guid.NewGuid(), third = Guid.NewGuid();
        var layout = new WindowLayout(File);
        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod, Test])], [Dev], Ct);

        await layout.SaveAsync(MainPlace, [new WindowSlot(second, SecondPlace, [Prod])], [Dev], Ct); // Test disconnected
        Assert.Equal(second, layout.WindowOf(Test)?.Id);

        await layout.SaveAsync(MainPlace, [new WindowSlot(third, null, [Test])], [Dev], Ct); // second closed, Prod disconnected
        Assert.Equal(third, layout.WindowOf(Test)?.Id);
        Assert.Equal(second, layout.WindowOf(Prod)?.Id);

        await layout.SaveAsync(MainPlace, [], [Dev, Prod, Test], Ct); // both back in the main window
        Assert.Empty(layout.Windows);
    }

    [Theory]
    [InlineData("""{ "version": 1, "windows": [ { "id": "00000000-0000-0000-0000-000000000000", "connections": [] } ] }""")]
    [InlineData("""{ "version": 1, "main": { "left": 0, "top": 0, "width": 0, "height": 0 }, "windows": null }""")]
    [InlineData("kaputt")]
    public async Task A_broken_or_hand_edited_file_remembers_nothing_of_what_it_cannot_use(string content)
    {
        await System.IO.File.WriteAllTextAsync(File, content, Ct);
        var layout = new WindowLayout(File);

        await layout.LoadAsync(Ct);

        Assert.Null(layout.Main);
        Assert.Empty(layout.Windows);
    }

    [Fact]
    public async Task A_file_of_a_newer_FerretSharp_stays_as_it_is()
    {
        const string newer = """{ "version": 99, "somethingNew": true }""";
        await System.IO.File.WriteAllTextAsync(File, newer, Ct);
        var layout = new WindowLayout(File);
        await layout.LoadAsync(Ct);

        await layout.SaveAsync(MainPlace, [new WindowSlot(Guid.NewGuid(), null, [Prod])], [], Ct);

        Assert.Equal(newer, await System.IO.File.ReadAllTextAsync(File, Ct));
        Assert.NotNull(layout.WindowOf(Prod)); // in memory until quitting
    }
}
