using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class WindowTitleTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>
    /// WP-112, decision of the user: the title names the window's connections, shortened with many; the app's name comes
    /// last (decision of the user 2026-12-15).
    /// </summary>
    [Theory]
    [InlineData("FerretSharp")]
    [InlineData("Prod-ABC – FerretSharp", "Prod-ABC")]
    [InlineData("Prod-ABC · Test-XYZ · Dev – FerretSharp", "Prod-ABC", "Test-XYZ", "Dev")]
    [InlineData("A · B · C +2 – FerretSharp", "A", "B", "C", "D", "E")]
    public void A_title_names_the_window_s_connections(string expected, params string[] names) =>
        Assert.Equal(expected, WindowTitle.Of(names));

    /// <summary>
    /// Decision of the user 2026-12-15: the connection the window shows comes first, so it is never counted away in the
    /// "+n" of a window with many; the others keep the order they were opened in. The menus name the window the same way.
    /// The host re-sets the native title only on <see cref="ConnectionHub.Changed"/>, so a switch – also Alt+O – must report
    /// (review of the title change).
    /// </summary>
    [Fact]
    public void The_connection_shown_comes_first_the_others_in_their_order()
    {
        string[] names = ["A", "B", "C", "D", "E"];
        var scopes = names.Select(n => _app.Window.Show(TestApp.Profile(n))).ToList();
        var changed = 0;
        _app.Hub.Changed += () => changed++;

        Assert.Equal("E · A · B +2 – FerretSharp", WindowTitle.Of(_app.Window));
        Assert.Equal("E · A · B +2", WindowTitle.Label(_app.Window));

        _app.Window.Show(scopes[1]);

        Assert.Equal(1, changed);
        Assert.Equal("B · A · C +2 – FerretSharp", WindowTitle.Of(_app.Window));

        Assert.True(_app.Window.ShowPrevious());

        Assert.Equal(2, changed);
        Assert.Equal("E · A · B +2 – FerretSharp", WindowTitle.Of(_app.Window));
    }

    /// <summary>
    /// Review of the title change: the host re-sets the native titles only on <see cref="ConnectionHub.Changed"/>. A rename
    /// reached the open connection after the host had read the old name, and the hub said nothing – the title kept the old
    /// name until the next switch. A save that changes nothing of an open connection stays quiet.
    /// </summary>
    [Fact]
    public async Task A_renamed_connection_renames_its_window()
    {
        var profile = TestApp.Profile("Test-XYZ");
        await _app.OpenAsync(profile);
        var changed = 0;
        _app.Hub.Changed += () => changed++;

        _app.Hub.UseSaved([profile]);

        Assert.Equal(0, changed);

        _app.Hub.UseSaved([profile with { Name = "Test-NEU" }]);

        Assert.Equal(1, changed);
        Assert.Equal("Test-NEU – FerretSharp", WindowTitle.Of(_app.Window));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
