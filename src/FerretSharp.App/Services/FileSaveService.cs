using System.IO;
using System.Text;
using System.Windows;
using FerretSharp.Core.IO;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Win32;

namespace FerretSharp.App.Services;

public sealed class FileSaveService : IFileSaveService
{
    public async Task<string?> SaveTextAsync(string fileName, string filter, string text, bool utf8Bom, string? folder = null)
    {
        var path = await AskAsync(fileName, filter, folder);
        if (path is not null)
        {
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: utf8Bom);
            await WriteAsync(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
        }

        return path;
    }

    public async Task<string?> SaveBytesAsync(string fileName, string filter, byte[] content)
    {
        var path = await AskAsync(fileName, filter);
        if (path is not null)
        {
            await WriteAsync(path, content);
        }

        return path;
    }

    /// <summary>Whole or not at all, like an export: a share that breaks off left half a file where the old one had been.</summary>
    private static Task WriteAsync(string path, byte[] content) => AtomicFile.WriteExportAsync(path, async (stream, ct) =>
    {
        await stream.WriteAsync(content, ct);
        return true;
    }, CancellationToken.None);

    public Task<string?> AskPathAsync(string fileName, string filter) => AskAsync(fileName, filter);

    private static async Task<string?> AskAsync(string fileName, string filter, string? folder = null)
    {
        // A remembered folder that is gone (renamed repository, other machine, a share behind a lost VPN) is no reason to
        // fail or to freeze: the dialog picks one.
        var initial = folder is null ? null : (await PathProbe.StartOfAsync(folder)).Folder;
        // Names of the database or a project can hold anything once quoted: a separator in them must not pick the folder.
        fileName = SuggestedFileName.Of(fileName);
        var extension = Path.GetExtension(fileName);
        return await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var dialog = new SaveFileDialog
            {
                FileName = fileName,
                InitialDirectory = initial,
                DefaultExt = extension,
                Filter = $"{filter} (*{extension})|*{extension}|{CommonText.AllFiles} (*.*)|*.*",
                AddExtension = true,
                OverwritePrompt = true,
            };
            return dialog.ShowDialog(OwnerWindow.Current!) == true ? dialog.FileName : null;
        }).Task;
    }
}
