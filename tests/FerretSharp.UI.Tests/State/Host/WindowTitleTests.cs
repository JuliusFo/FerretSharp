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
    /// </summary>
    [Fact]
    public void The_connection_shown_comes_first_the_others_in_their_order()
    {
        string[] names = ["A", "B", "C", "D", "E"];
        var scopes = names.Select(n => _app.Window.Show(TestApp.Profile(n))).ToList();

        _app.Window.Show(scopes[^1]);

        Assert.Equal("E · A · B +2 – FerretSharp", WindowTitle.Of(_app.Window));
        Assert.Equal("E · A · B +2", WindowTitle.Label(_app.Window));

        _app.Window.Show(scopes[1]);

        Assert.Equal("B · A · C +2 – FerretSharp", WindowTitle.Of(_app.Window));
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
