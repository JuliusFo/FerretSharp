using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>A monitor in physical pixels with its scale (96 = 100 %).</summary>
public sealed record MonitorArea(int Left, int Top, int Width, int Height, int Dpi)
{
    public bool Contains(double x, double y) => x >= Left && x < Left + Width && y >= Top && y < Top + Height;
}

/// <summary>
/// Whether a remembered place is on a screen, and where in physical pixels – for monitors with different scales (deep review 3.84.0
/// app-host, AH3). WPF counts a window's place in the scale of its monitor, but the whole desktop in that of the main one: a window on
/// a 100 % monitor beside a 200 % one was "on no screen" at every start, or opened on the other monitor. With one scale for all monitors
/// both are the same, and the places stay as WPF counts them.
/// </summary>
public static class WindowPlacement
{
    public static bool ScalesDiffer(IReadOnlyList<MonitorArea> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        return monitors.Select(m => m.Dpi).Distinct().Skip(1).Any();
    }

    /// <summary>A new window <paramref name="offset"/> below and right of <paramref name="owner"/>, on its monitor; sizes in device-independent pixels.</summary>
    public static PixelBounds Beside(PixelBounds owner, double offset, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(owner);
        int Scaled(double value) => (int)Math.Round(value * owner.Dpi / 96);
        return owner with { Left = owner.Left + Scaled(offset), Top = owner.Top + Scaled(offset), Width = Scaled(width), Height = Scaled(height) };
    }

    /// <summary>A window whose title bar lies under the pointer; null if the pointer is on none of <paramref name="monitors"/>.</summary>
    public static PixelBounds? Under(int x, int y, double grip, double width, double height, IReadOnlyList<MonitorArea> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        return monitors.FirstOrDefault(m => m.Contains(x, y)) is { } monitor
            ? Beside(new PixelBounds(x, y, 0, 0, monitor.Dpi), 0, width, height) with
            {
                Left = x - (int)Math.Round(grip * monitor.Dpi / 96),
                Top = y - (int)Math.Round(grip / 2 * monitor.Dpi / 96),
            }
            : null;
    }

    /// <summary>
    /// The pixels to open the window at; null if the middle of its title bar is on none of <paramref name="monitors"/>. On a monitor whose
    /// scale changed since, it keeps its size as the user sees it.
    /// </summary>
    public static PixelBounds? On(PixelBounds remembered, IReadOnlyList<MonitorArea> monitors)
    {
        ArgumentNullException.ThrowIfNull(remembered);
        ArgumentNullException.ThrowIfNull(monitors);
        // The remembered place counts without the main monitor's taskbar (GetWindowPlacement): a few pixels do not matter here.
        var monitor = monitors.FirstOrDefault(m => m.Contains(remembered.Left + remembered.Width / 2.0, remembered.Top + 8));
        return monitor is null ? null
            : monitor.Dpi == remembered.Dpi ? remembered
            : remembered with
            {
                Width = (int)Math.Round(remembered.Width * (double)monitor.Dpi / remembered.Dpi),
                Height = (int)Math.Round(remembered.Height * (double)monitor.Dpi / remembered.Dpi),
                Dpi = monitor.Dpi,
            };
    }
}
