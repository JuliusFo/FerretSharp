using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

public sealed partial class WorkspaceLifecycle
{
    /// <summary>
    /// The history of a row (WP-124, ADR 0079) on the connection's read session: committed versions only, and never behind a statement of the
    /// workspace. Read when asked, not followed (decision of the user, 2026-12-28).
    /// </summary>
    public Task<DbResult<RowHistory>> ReadRowHistoryAsync(Guid workspaceId, TableDetails table, RowKey.PrimaryKey key, CancellationToken cancellationToken)
    {
        var active = ScopeOf(workspaceId).Active;
        return shell.RunDbAsync(logger, active,
            () => active.Reads.ReadAsync((data, ct) => RowHistory.ReadAsync(data, table, key, _time, ct), cancellationToken), cancellationToken);
    }
}
