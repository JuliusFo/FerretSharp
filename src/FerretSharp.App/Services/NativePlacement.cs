using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.App.Services;

/// <summary>A window's place as Windows counts it, in physical pixels (deep review 3.84.0 app-host, AH3); the rule is <see cref="WindowPlacement"/>.</summary>
internal static class NativePlacement
{
    private const int RestoreToMaximized = 0x0002;
    private const int ShowMinimized = 2;
    private const int Hide = 0;

    /// <summary>The normal place counts from the area beside the taskbar: closer than this it is the same place, in pixels at any scale.</summary>
    private const int Taskbar = 200;
    private const uint NearestMonitor = 2;

    /// <summary>
    /// The window's normal bounds; null without a native window. Maximized also if it is minimized and was maximized before (AH6). Of a
    /// window docked to an edge (Win+arrow) Windows names the place before that as the normal one: there it is where it is seen.
    /// </summary>
    public static (PixelBounds Bounds, bool Maximized)? Of(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (handle == 0 || !GetWindowPlacement(handle, ref placement))
        {
            return null;
        }

        var r = placement.Normal;
        if (window.WindowState == WindowState.Normal && GetWindowRect(handle, out var seen)
            && ((seen.Right - seen.Left, seen.Bottom - seen.Top) != (r.Right - r.Left, r.Bottom - r.Top) || Math.Abs(seen.Left - r.Left) > Taskbar || Math.Abs(seen.Top - r.Top) > Taskbar))
        {
            r = seen;
        }

        // The scale of the monitor these bounds are on: a maximized window may be on another one.
        var dpi = GetDpiForMonitor(MonitorFromRect(ref r, NearestMonitor), 0, out var x, out _) == 0 ? x : GetDpiForWindow(handle);
        return (new PixelBounds(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (int)dpi),
            window.WindowState == WindowState.Maximized || (placement.ShowCommand == ShowMinimized && (placement.Flags & RestoreToMaximized) != 0));
    }

    /// <summary>Puts a window not shown yet at <paramref name="bounds"/>.</summary>
    public static void Set(Window window, PixelBounds bounds)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var placement = new Placement
        {
            Length = Marshal.SizeOf<Placement>(),
            ShowCommand = Hide,
            Normal = new Bounds { Left = bounds.Left, Top = bounds.Top, Right = bounds.Left + bounds.Width, Bottom = bounds.Top + bounds.Height },
        };
        // Twice: on a monitor of another scale the first one makes WPF scale the window, the second gives it its size.
        _ = SetWindowPlacement(handle, ref placement);
        _ = SetWindowPlacement(handle, ref placement);
    }

    /// <summary>The pointer in physical pixels; null if Windows does not say (another desktop is shown).</summary>
    public static (int X, int Y)? Pointer() => GetCursorPos(out var at) ? (at.X, at.Y) : null;

    public static IReadOnlyList<MonitorArea> Monitors()
    {
        var monitors = new List<MonitorArea>();
        EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref Bounds r, nint _) =>
        {
            if (GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0)
            {
                monitors.Add(new MonitorArea(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (int)dpi));
            }

            return true;
        }, 0);
        return monitors;
    }

    private delegate bool MonitorCallback(nint monitor, nint context, ref Bounds bounds, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, ShowCommand, MinX, MinY, MaxX, MaxY;
        public Bounds Normal;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint window, ref Placement placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint window, ref Placement placement);

    [StructLayout(LayoutKind.Sequential)]
    private struct Position
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Bounds bounds);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Position position);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref Bounds bounds, uint fallback);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint context, nint clip, MonitorCallback callback, nint data);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
}
