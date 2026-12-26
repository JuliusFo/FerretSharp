using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// What runs once per connect after the connection is up (WP-47): a schema shown from the cache is checked against the
/// database (<see cref="WorkspaceLifecycle.CheckCachedSchemaAsync"/>), then the structure is compared with what the user
/// saw last (<see cref="SinceLastVisitService"/>). Each connect has a schema cache of its own; it is the key
/// (<see cref="SinceLastVisitService.TryStart"/>, one per app), so a reconnect runs again and a repeated notice of the same
/// connect does not.
/// </summary>
public sealed class SchemaAfterConnect(WorkspaceLifecycle lifecycle, SinceLastVisitService sinceLastVisit)
{
    /// <summary>The work for the connection's current connect, or null if it is not connected or the work was started already.</summary>
    public Func<Task>? Next(ConnectionScope scope)
    {
        if (!scope.Active.IsConnected || scope.Active.Schema is not { } schema || sinceLastVisit.HasStarted(schema))
        {
            return null;
        }

        return () => RunAsync(scope, schema);
    }

    private async Task RunAsync(ConnectionScope scope, SchemaCache schema)
    {
        // Marked when it really starts, not when it was handed out (review WP-47): work queued by a shell that reloads
        // before running it would otherwise never run – and the C# model and DDL wait for the check.
        if (!sinceLastVisit.TryStart(schema))
        {
            return;
        }

        if (schema.IsFromCache)
        {
            await lifecycle.CheckCachedSchemaAsync(scope, schema);
            await schema.WhenRead; // the check failed: "Reload schema" or DDL makes up for it, then the changes are looked for all the same
        }

        if (ReferenceEquals(scope.Active.Schema, schema) && !schema.IsFromCache)
        {
            // Off the UI thread: the seen state is read and compared there, a file of a few megabytes.
            await Task.Run(() => sinceLastVisit.CheckAsync(scope, schema, CancellationToken.None));
        }
    }
}
