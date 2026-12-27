using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Deep review 3.84.0 app-host, AH3: where a window opens with monitors of different scales.</summary>
public sealed class WindowPlacementTests
{
    private static readonly MonitorArea Laptop = new(0, 0, 2880, 1800, 192);
    private static readonly MonitorArea Beside = new(2880, 0, 1920, 1080, 96);

    [Theory]
    [InlineData(3100, 100, 1200, 96, 3100, 1200)] // on the 100 % monitor beside: was "on no screen", at every start in the middle
    [InlineData(200, 100, 2000, 192, 200, 2000)]
    [InlineData(200, 100, 1000, 96, 200, 2000)] // the laptop had 100 % then: as large as the user saw it
    [InlineData(-1900, 100, 1200, 96, null, null)] // the monitor on the left is gone
    [InlineData(3100, 1200, 1200, 96, null, null)] // below the smaller monitor, inside the box around both
    public void A_window_opens_on_its_monitor(int left, int top, int width, int dpi, int? expectedLeft, int? expectedWidth)
    {
        var place = WindowPlacement.On(new PixelBounds(left, top, width, 800, dpi), [Laptop, Beside]);

        Assert.Equal(expectedLeft, place?.Left);
        Assert.Equal(expectedWidth, place?.Width);
    }

    /// <summary>Code review of R32, 1: a window without a place of its own opened with the main window's numbers in another scale – beside every monitor.</summary>
    [Fact]
    public void A_new_window_opens_beside_its_owner_or_under_the_pointer()
    {
        Assert.Equal(new PixelBounds(3148, 148, 1200, 800, 96), WindowPlacement.Beside(new PixelBounds(3100, 100, 1500, 900, 96), 48, 1200, 800));
        Assert.Equal(new PixelBounds(196, 196, 2400, 1600, 192), WindowPlacement.Beside(new PixelBounds(100, 100, 2600, 1700, 192), 48, 1200, 800));
        Assert.Equal(new PixelBounds(920, 460, 1200, 800, 192), WindowPlacement.Under(1000, 500, 40, 600, 400, [Laptop, Beside]));
        Assert.Null(WindowPlacement.Under(-10, 500, 40, 600, 400, [Laptop, Beside]));
    }

    [Fact]
    public void Monitors_of_one_scale_keep_the_places_as_WPF_counts_them()
    {
        Assert.False(WindowPlacement.ScalesDiffer([Laptop, Laptop with { Left = 2880 }]));
        Assert.True(WindowPlacement.ScalesDiffer([Laptop, Beside]));
        Assert.False(WindowPlacement.ScalesDiffer([]));
    }
}
