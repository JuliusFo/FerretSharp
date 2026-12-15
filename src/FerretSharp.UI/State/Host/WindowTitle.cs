using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// The title of a window (WP-112, decision of the user): it names the window's connections, so the windows can be told
/// apart in the taskbar – <c>Prod-ABC · Test-XYZ – FerretSharp</c>, shortened with many; just <c>FerretSharp</c> without one.
/// The connection the window shows comes first, the app's name last (decision of the user 2026-12-15): a cut-off title in the
/// taskbar or Alt+Tab keeps what tells the windows apart, and the one shown never disappears into the count.
/// The menus name a window by the same names (<see cref="Label"/>).
/// </summary>
public static class WindowTitle
{
    /// <summary>How many connection names a title spells out; the rest are counted.</summary>
    public const int NamesShown = 3;

    private const string App = "FerretSharp";

    public static string Of(ShellWindow window) => Of(NamesOf(window));

    /// <summary>A tab's window of its own (WP-115): <c>KUNDEN – Test-XYZ – FerretSharp</c>, the tab first, so the taskbar tells them apart.</summary>
    public static string OfTab(string caption, string? connection) =>
        string.IsNullOrEmpty(connection) ? $"{caption} – {App}" : $"{caption} – {connection} – {App}";

    public static string Of(IReadOnlyList<string> names) => names.Count == 0 ? App : Label(names) + " – " + App;

    /// <summary>The window as the menus name it: its connections; without one "main window", or the app's name for another.</summary>
    public static string Label(ShellWindow window) =>
        NamesOf(window) is { Count: > 0 } names ? Label(names) : window.IsMain ? ShellText.Window_Main : App;

    public static string Label(IReadOnlyList<string> names) =>
        string.Join(" · ", names.Take(NamesShown)) + (names.Count > NamesShown ? $" +{names.Count - NamesShown}" : "");

    /// <summary>The window's connections, the one it shows first, the others in the order they were opened.</summary>
    private static List<string> NamesOf(ShellWindow window) =>
        window.Open.OrderBy(s => s != window.Current).Select(s => s.Profile?.Name).OfType<string>().ToList();
}
