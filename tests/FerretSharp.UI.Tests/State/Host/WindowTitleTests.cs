using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

public sealed class WindowTitleTests
{
    /// <summary>WP-112, decision of the user: the title names the window's connections, shortened with many.</summary>
    [Theory]
    [InlineData("FerretSharp")]
    [InlineData("FerretSharp – Prod-ABC", "Prod-ABC")]
    [InlineData("FerretSharp – Prod-ABC · Test-XYZ · Dev", "Prod-ABC", "Test-XYZ", "Dev")]
    [InlineData("FerretSharp – A · B · C +2", "A", "B", "C", "D", "E")]
    public void A_title_names_the_window_s_connections(string expected, params string[] names) =>
        Assert.Equal(expected, WindowTitle.Of(names));
}
