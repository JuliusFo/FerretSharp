using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>Links and scripts waiting for their connection to be shown (WP-37; PendingOpen since R6b).</summary>
public sealed partial class ShellState
{
    /// <summary>The schema of each connection with workspaces (from <see cref="SyncWorkspaces"/>), to find a linked table.</summary>
    private readonly Dictionary<Guid, SchemaCache> _schemas;

    /// <summary>A link waiting for its connection to be shown with its workspaces (<see cref="OpenLinkIn"/>).</summary>
    private readonly PendingOpen<TableLink> _pendingLink = new();

    /// <summary>A script waiting for its connection to be shown with its workspaces (<see cref="OpenSqlIn"/>).</summary>
    private readonly PendingOpen<PendingSql> _pendingSql = new();

    /// <param name="FromSatellite">
    /// Asked for from a tab in a window of its own (WP-115): the window of the connection comes forward when it opens. Noted
    /// at the click, not asked when it opens – the user may be in another satellite by then (third review WP-115).
    /// </param>
    private sealed record PendingSql(string Text, bool FromSatellite);

    private readonly ConnectionFailures _failures = new();

    /// <summary>
    /// Opens the table of a confirmed link (WP-37) in a new tab of the connection's active workspace – right away if the
    /// connection is shown, otherwise once it is (the caller shows or connects it). Only the latest link waits.
    /// </summary>
    public void OpenLinkIn(Guid connectionId, TableLink link)
    {
        if (OtherWindowOf(connectionId) is { } other)
        {
            other.OpenLinkIn(connectionId, link); // WP-112: it opens in the window the connection is in
            return;
        }

        _pendingLink.Wait(connectionId, link);
        Set(OpenPendingLink);
    }

    /// <summary>
    /// A connection's failure after each change of it: the error of the last attempt to connect, or why it was lost; null
    /// if none. A new failure drops a link or script waiting for that connection, so it does not open on its own when the
    /// user connects again later (<see cref="ConnectionFailures"/>).
    /// </summary>
    /// <param name="reconnecting">
    /// It connects again by itself: the history keeps the loss and how that ends (<see cref="AutoReconnect"/>), not each attempt.
    /// </param>
    public void ReportConnectionFailure(Guid connectionId, object? failure, bool reconnecting = false)
    {
        _failures.Report(connectionId, failure, DropPendingFor);
        Work.NotedFailures.Report(connectionId, failure, _ =>
        {
            if (!reconnecting)
            {
                NoteFailure(connectionId, failure!);
            }
        });
    }

    /// <summary>A connection was lost or did not open: into the history (WP-110) – the user may look at another one.</summary>
    private void NoteFailure(Guid connectionId, object failure)
    {
        var (text, error) = failure switch
        {
            DatabaseException lost => (ConnectionViewText.Connection_Lost, lost),
            ConnectionError refused => (ShellText.Status_ConnectionFailed, refused.ToException()), // a logon trigger writes what it likes
            _ => (ShellText.Status_ConnectionFailed, (DatabaseException?)null),
        };
        Note(new Notice(text, error is null ? [] : [error.Display], DateTimeOffset.UtcNow), NoticeLevel.Error, new(connectionId), error);
    }

    /// <summary>A link or script waiting for <paramref name="connectionId"/> no longer opens on its own: connecting failed or was cancelled.</summary>
    internal void DropPendingFor(Guid connectionId)
    {
        _pendingLink.DropFor(connectionId);
        _pendingSql.DropFor(connectionId);
    }

    /// <summary>
    /// The connection connects in another window: the link or script waiting for it opens there (review 3.83.0 windows, A30).
    /// </summary>
    internal void GiveWaitingTo(ShellState other, Guid connectionId)
    {
        if (_pendingLink.Take(connectionId) is { } link)
        {
            other._pendingLink.Wait(connectionId, link);
        }

        if (_pendingSql.Take(connectionId) is { } sql)
        {
            other._pendingSql.Wait(connectionId, sql);
        }
    }

    /// <summary>What waits for a connection other than <paramref name="shown"/> no longer opens on its own.</summary>
    private void DropPendingExcept(Guid? shown)
    {
        _pendingLink.DropExcept(shown);
        _pendingSql.DropExcept(shown);
    }

    private void OpenPendingLink()
    {
        if (ActiveWorkspace is not { } workspace || CurrentConnection is not { } shown || !_schemas.TryGetValue(shown, out var schema)
            || _pendingLink.Take(shown) is not { } link)
        {
            return;
        }

        if (LinkedTable(schema, link) is not { } table)
        {
            ShowNotice(TextFormat.Format(ShellText.Link_TableMissing, link.Table, schema.Owner), level: NoticeLevel.Warning);
            return;
        }

        var tab = new TableTab(workspace.WorkspaceId, table) { AppliedFilters = link.Filters, Sorts = link.Sorts, FitToStructure = true };
        tab.UseViewOrData(link.Mode ?? TabMode.Data); // a link built by hand may ask for "Usage" without a linked project
        tab.SetFilterRows(link.Filters);
        InsertAfterActive(workspace, tab);
    }

    /// <summary>
    /// The linked table on this connection: by owner and name, else by name in the connection's schema (Test and Prod
    /// have the same tables, the schema name may differ), else a synonym of that name.
    /// </summary>
    public static TableSummary? LinkedTable(SchemaCache schema, TableLink link) => LinkedTable(schema, new TableRef(link.Owner, link.Table));

    /// <summary>The table on this connection that matches <paramref name="table"/> of another one, found as a link finds it (also the columns view's script).</summary>
    public static TableSummary? LinkedTable(SchemaCache schema, TableRef table) =>
        schema.Find(table)
        ?? schema.Tables.FirstOrDefault(t => t.Owner == schema.Owner && t.Name == table.Name && t.Synonym is null)
        ?? schema.Tables.FirstOrDefault(t => t.Synonym?.Name == table.Name); // not any other schema's table of that name

    /// <summary>
    /// Opens a SQL tab with <paramref name="text"/> in the active workspace of the connection (WP-22: the DDL proposal of
    /// the schema comparison, to run there) – right away if it is shown, otherwise once it is (the caller shows or
    /// connects it). Only the latest request waits.
    /// </summary>
    public void OpenSqlIn(Guid connectionId, string text)
    {
        if (OtherWindowOf(connectionId) is { } other)
        {
            other.OpenSqlIn(connectionId, text); // WP-112: it opens in the window the connection is in
            return;
        }

        _pendingSql.Wait(connectionId, new PendingSql(text, FocusedSatellite() is not null));
        OpenPendingSql();
    }

    private void OpenPendingSql()
    {
        if (ActiveWorkspace is { } workspace && _pendingSql.Take(CurrentConnection) is { } pending)
        {
            NewSql(workspace, pending.Text, variables: null, byUser: false);
            if (pending.FromSatellite)
            {
                Focus?.Invoke();
            }
        }
    }
}
