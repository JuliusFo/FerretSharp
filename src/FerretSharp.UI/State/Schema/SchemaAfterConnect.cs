using System.Runtime.CompilerServices;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// What runs once per connect after the connection is up (WP-47): a schema shown from the cache is checked against the
/// database (<see cref="WorkspaceLifecycle.CheckCachedSchemaAsync"/>), then the structure is compared with what the user
/// saw last (<see cref="SinceLastVisitService"/>). Each connect has a schema cache of its own; it is the key, so a reconnect
/// runs again and a repeated notice of the same connect does not.
/// </summary>
public sealed class SchemaAfterConnect(WorkspaceLifecycle lifecycle, SinceLastVisitService sinceLastVisit)
{
    private readonly ConditionalWeakTable<SchemaCache, object> _started = [];

    /// <summary>The work for the connection's current connect, or null if it is not connected or the work was started already.</summary>
    public Func<Task>? Next(ConnectionScope scope)
    {
        if (!scope.Active.IsConnected || scope.Active.Schema is not { } schema || !_started.TryAdd(schema, scope))
        {
            return null;
        }

        return () => RunAsync(scope, schema);
    }

    private async Task RunAsync(ConnectionScope scope, SchemaCache schema)
    {
        if (schema.IsFromCache)
        {
            await lifecycle.CheckCachedSchemaAsync(scope, schema);
        }

        if (ReferenceEquals(scope.Active.Schema, schema) && !schema.IsFromCache)
        {
            // Off the UI thread: the seen state is read and compared there, a file of a few megabytes.
            await Task.Run(() => sinceLastVisit.CheckAsync(scope, schema, CancellationToken.None));
        }
    }
}
