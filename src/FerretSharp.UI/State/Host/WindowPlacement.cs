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
