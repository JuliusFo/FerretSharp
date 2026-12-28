using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests;

internal static class ShellStateTestExtensions
{
    /// <summary>
    /// A click in the shown connection: <see cref="ShellState.OpenTable(Guid?, TableSummary, TabMode?, string?)"/> in its active
    /// workspace. The app names the workspace at every call (review 3.76.0 structure, A8); most tests have only one.
    /// </summary>
    public static TableTab? OpenTable(this ShellState shell, TableSummary table, TabMode? mode = null) =>
        shell.OpenTable(shell.ActiveWorkspace?.WorkspaceId, table, mode);
}
