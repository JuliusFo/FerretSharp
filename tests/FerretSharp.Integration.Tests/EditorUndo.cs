using FerretSharp.Core.Data;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// ↶ as the app does it (<c>WorkspaceEditing.UndoLastAsync</c>): the newest action, through <see cref="IDataEditor.UndoToAsync"/>.
/// R11 B2 removed the editor's own "undo last", which nothing in the app called.
/// </summary>
internal static class EditorUndo
{
    /// <returns>The action taken back; null if there is none.</returns>
    public static async Task<WriteAction?> UndoNewestAsync(this IDataEditor editor, CancellationToken cancellationToken) =>
        editor.Actions is [.., var newest] ? (await editor.UndoToAsync(newest.Id, newest.Id, cancellationToken)).Single() : null;
}
