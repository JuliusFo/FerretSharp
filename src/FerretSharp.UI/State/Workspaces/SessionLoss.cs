using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// What giving up a workspace's session loses, said the same wherever it is offered (WP-101): the SQL editor's and LINQ
/// console's run, the status bar, the leave dialog, a read in the background, a time travel's restore. Before, the run named
/// the changes and the dialog a fixed text about writes and commits.
/// </summary>
public static class SessionLoss
{
    /// <summary>
    /// The writes of the open transaction that would be lost; empty without one. Read without the session, which is busy.
    /// </summary>
    public static IReadOnlyList<WriteAction> Of(WorkspaceManager workspaces, Guid workspaceId) =>
        workspaces.TransactionOf(workspaceId) is { Mode: TransactionMode.ReadWrite } ? workspaces.ActionsOf(workspaceId) : [];

    /// <summary>What becomes of <paramref name="actions"/>: the transaction rolled back, statements gone, grid writes pending again.</summary>
    public static string Describe(IReadOnlyList<WriteAction> actions)
    {
        if (actions.Count == 0)
        {
            return SqlEditorText.Run_LossNothing;
        }

        var statements = actions.Count(a => a.Kind != WriteActionKind.Grid);
        var parts = new List<string> { TextFormat.Plural(actions.Count, SqlEditorText.Run_LossOne, SqlEditorText.Run_LossOther) };
        if (statements > 0)
        {
            parts.Add(TextFormat.Plural(statements, SqlEditorText.Run_LossStatementsOne, SqlEditorText.Run_LossStatementsOther));
        }

        if (actions.Count > statements)
        {
            parts.Add(SqlEditorText.Run_LossGrid);
        }

        return string.Join(" ", parts);
    }
}
