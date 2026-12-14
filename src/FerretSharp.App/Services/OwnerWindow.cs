using System.Windows;

namespace FerretSharp.App.Services;

/// <summary>
/// The window a native dialog belongs to (WP-112): the one the user works in – the request came from a click or key there –,
/// else the main window.
/// </summary>
internal static class OwnerWindow
{
    public static Window? Current =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
}
