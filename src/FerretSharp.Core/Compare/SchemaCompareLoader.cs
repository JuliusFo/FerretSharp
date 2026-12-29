using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Compare;

/// <summary>What became of one side: its snapshot, or why there is none.</summary>
/// <param name="NeedsPassword">No password is stored for the connection: ask for one and load this side again.</param>
public sealed record SideResult(SchemaSnapshot? Snapshot, DatabaseException? Error = null, bool NeedsPassword = false)
{
    public bool Loaded => Snapshot is not null;

    /// <summary>The profile it was read with; null if the connection is gone.</summary>
    public ConnectionProfile? ReadWith { get; init; }
}

/// <summary>
/// Reads the snapshots of the sides of a comparison (WP-20). There is exactly one active connection; every
/// connection of the comparison gets its own short-lived session (ACTION <see cref="SessionAction"/>), closed when its
/// sides are read. Sides of the same connection share the session; different connections load in parallel. A side
/// that fails (VPN, rights, wrong schema) does not stop the others.
/// </summary>
public sealed class SchemaCompareLoader(ConnectionManager connections, IDatabaseConnector connector, TimeProvider? time = null)
{
    public const string SessionAction = "Schema-Vergleich";

    /// <param name="progress">Side index and its step (<see cref="CompareText.StepConnecting"/>, then the reader's steps); called on any thread.</param>
    /// <returns>One result per side, in order.</returns>
    /// <exception cref="OperationCanceledException">Cancelled; the sessions opened so far are closed.</exception>
    public async Task<IReadOnlyList<SideResult>> LoadAsync(
        IReadOnlyList<CompareSide> sides,
        Action<int, string>? progress,
        CancellationToken cancellationToken)
    {
        var results = new SideResult[sides.Count];
        var groups = sides.Select((side, index) => (side, index)).GroupBy(s => s.side.ConnectionId);

        // Task.Run, not Task.Yield: under the UI thread's context Yield comes back to it, and the snapshots were read
        // there – the window stopped responding while comparing. On the pool the connections also open in parallel.
        await Task.WhenAll(groups.Select(group =>
            Task.Run(() => LoadConnectionAsync(group.Key, group.ToList(), progress, results, cancellationToken), CancellationToken.None)));
        return results;
    }

    /// <summary>The connection as saved now: what a side of it is read with; null if it is gone.</summary>
    public ConnectionProfile? SavedProfile(Guid connectionId) => connections.Profiles.FirstOrDefault(p => p.Id == connectionId);

    private async Task LoadConnectionAsync(
        Guid connectionId,
        IReadOnlyList<(CompareSide Side, int Index)> sides,
        Action<int, string>? progress,
        SideResult[] results,
        CancellationToken cancellationToken)
    {
        void FailAll(SideResult result)
        {
            foreach (var (_, index) in sides)
            {
                results[index] = result;
            }
        }

        if (SavedProfile(connectionId) is not { } profile)
        {
            FailAll(new SideResult(null, new DatabaseException(CompareText.ConnectionGone)));
            return;
        }

        if (!connections.HasPassword(connectionId))
        {
            FailAll(new SideResult(null, new MissingPasswordException(profile), NeedsPassword: true) { ReadWith = profile });
            return;
        }

        foreach (var (_, index) in sides)
        {
            progress?.Invoke(index, CompareText.StepConnecting);
        }

        IDatabaseConnection connection;
        try
        {
            // In attempts like every other session (review 3.70.0, B1); the snapshot is read as the user is allowed to.
            connection = await OwnSession.OpenAsync(connector, connections, profile, SessionAction, time ?? TimeProvider.System, readOnlySnapshots: false, cancellationToken);
        }
        catch (DatabaseException ex)
        {
            // A wrong password typed for this run is forgotten (OwnSession) and asked for again (A12), as when connecting.
            FailAll(new SideResult(null, ex, NeedsPassword: !connections.HasPassword(connectionId)) { ReadWith = profile });
            return;
        }

        // Cancelling ends this at once, also on a silent path (review 3.83.0, A4): the caller gets a cancel, never these results.
        await OwnSession.UseAsync(connection, async (session, ct) =>
        {
            foreach (var (side, index) in sides)
            {
                try
                {
                    var snapshot = await session.Schema.ReadSnapshotAsync(
                        side.OwnerFor(profile), new SyncProgress<string>(step => progress?.Invoke(index, step)), ct);
                    results[index] = new SideResult(snapshot) { ReadWith = profile };
                }
                catch (DatabaseException ex)
                {
                    results[index] = new SideResult(null, ex) { ReadWith = profile };
                    if (ex.IsConnectionLost)
                    {
                        // The session is gone: the remaining sides of this connection cannot be read either.
                        foreach (var (_, rest) in sides.Where(s => results[s.Index] is null))
                        {
                            results[rest] = new SideResult(null, ex) { ReadWith = profile };
                        }

                        return false;
                    }
                }
            }

            return true;
        }, cancellationToken);
    }
}
