using System.Globalization;
using FerretSharp.Core.Settings;

namespace FerretSharp.UI.State;

/// <summary>
/// Dragged sizes as CSS custom properties; the stylesheet falls back to its default where one is missing, and while a
/// handle is dragged <c>dom.js dragSize</c> sets the same property on the same element. The explorer's width holds for the
/// whole app (in the settings, on the app root), so does the dock's (WP-92: one width for every panel); the editor heights of the SQL editor and the LINQ console are per tab
/// (decision of the user, in the tab's state, on its view). The side panels of the relationship view carry their width as
/// a plain style of their own (<see cref="Width"/>), the dock of "Build query" its height (<see cref="Height"/>).
/// </summary>
public static class PanelSizes
{
    public const string ExplorerWidth = "--explorer-width";
    public const string DockWidth = "--dock-width";
    public const string SqlEditorHeight = "--sql-editor-height";
    public const string LinqEditorHeight = "--linq-editor-height";

    /// <summary>The style of the app root for the sizes in the settings; null if all are the defaults.</summary>
    public static string? Style(AppSettings settings) =>
        Property(ExplorerWidth, settings.ExplorerWidth) + Property(DockWidth, settings.ShownDockWidth) is { Length: > 0 } style ? style : null;

    /// <summary>The style that carries one dragged size, e.g. a tab's editor height on its view; null for the default.</summary>
    public static string? Property(string variable, int? pixels) =>
        pixels is > 0 ? string.Create(CultureInfo.InvariantCulture, $"{variable}: {pixels}px;") : null;

    /// <summary>
    /// The style of a panel with its own dragged width; null for the default of the stylesheet. Null, not the default in
    /// pixels: going back to it must drop the attribute, and with it the width <c>dragSize</c> set on the element.
    /// </summary>
    public static string? Width(int? pixels) =>
        pixels is > 0 ? string.Create(CultureInfo.InvariantCulture, $"width: {pixels}px;") : null;

    /// <summary>The same for a panel with its own dragged height (the dock of "Build query", WP-97).</summary>
    public static string? Height(int? pixels) =>
        pixels is > 0 ? string.Create(CultureInfo.InvariantCulture, $"height: {pixels}px;") : null;
}
