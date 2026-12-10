using System.Globalization;

namespace FerretSharp.UI.State;

/// <summary>What <c>dom.js dragTab</c> answers when a tab was dragged in its bar.</summary>
public static class TabDrop
{
    private const string Out = "out:";

    /// <summary>
    /// The screen point where the tab was released outside its window (WP-115: <c>out:screenX:screenY</c>), else null –
    /// dropped on a tab of the bar, or not dropped.
    /// </summary>
    public static ScreenPoint? OutOfWindow(string? drop)
    {
        if (drop is null || !drop.StartsWith(Out, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = drop[Out.Length..].Split(':');
        return parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            && double.IsFinite(x) && double.IsFinite(y)
            ? new ScreenPoint(x, y)
            : null;
    }
}
