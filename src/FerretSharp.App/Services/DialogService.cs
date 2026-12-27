using System.Windows;

namespace FerretSharp.App.Services;

public sealed class DialogService : IDialogService
{
    public void ShowError(string title, Exception exception)
    {
        // Unexpected (non-database) errors only; database errors use the Blazor ErrorDialog with code and statement.
        Show(title, exception.Message, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK);
    }

    /// <summary>
    /// Without an owner before the first and after the last window: with null as owner the box throws, and an error while the app ended
    /// took the process down before the workspaces were saved (deep review 3.84.0 app-host, AH7).
    /// </summary>
    private static MessageBoxResult Show(string title, string message, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult preset) =>
        OwnerWindow.Current is { } owner
            ? MessageBox.Show(owner, message, title, buttons, image, preset)
            : MessageBox.Show(message, title, buttons, image, preset);

    public bool Ask(string title, string message) =>
        Show(title, message, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    public bool? AskYesNoCancel(string title, string message) =>
        Show(title, message, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };
}
