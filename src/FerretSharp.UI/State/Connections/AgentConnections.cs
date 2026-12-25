using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;

namespace FerretSharp.UI.State;

/// <summary>
/// The open connections for the agent tools (WP-99): what each scope already loaded – schema, C# model, code use – and the
/// rows over the agents' own session (M2). Read on a pool thread; the hub's list is copied under its lock, the rest are
/// properties that are replaced whole.
/// </summary>
public sealed class AgentConnections(ConnectionHub hub, ConnectionManager saved, ReportExceptionSource exceptions) : IAgentConnections
{
    public IReadOnlyList<AgentConnection> Open =>
    [
        .. hub.Open
            .Where(scope => scope.Active.Profile is not null)
            .Select(scope =>
            {
                var profile = Effective(scope.Active.Profile!, saved);
                return new AgentConnection(
                    profile,
                    scope.Active.IsConnected ? scope.Active.Schema : null,
                    scope.Active.ServerVersion,
                    scope.Models.Mapping,
                    profile.ClrProject is null ? null : ct => scope.Usage.EnsureAsync(ct),
                    () => exceptions.For(profile).Exceptions,
                    scope.Active.IsConnected ? scope.Active.AgentRows : null,
                    scope.Active.IsConnected ? scope.Active.AgentDiagnostics : null);
            }),
    ];

    public event Action? Changed
    {
        add
        {
            hub.Changed += value;
            saved.Changed += value;
        }

        remove
        {
            hub.Changed -= value;
            saved.Changed -= value;
        }
    }

    /// <summary>
    /// The profile agents see for an open connection: the stricter of the open and the saved one (<see cref="Access"/>). The
    /// window checks it again when it acts for an agent (review of WP-99 M3: a switch withdrawn while a proposal waited).
    /// </summary>
    public static ConnectionProfile Effective(ConnectionProfile open, ConnectionManager saved)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(saved);
        var stored = saved.Profiles.FirstOrDefault(p => p.Id == open.Id);
        var effective = open with
        {
            AgentAccess = Access(open, stored),
            AgentHiddenColumns = AgentHiddenColumns.Union(open.AgentHiddenColumns, stored?.AgentHiddenColumns),
            // Acting in the window (WP-99 M3) only while both allow it and the connection is released at all.
            AgentUi = open.AgentUi && stored?.AgentUi == true && Access(open, stored) != AgentAccess.Off,
        };

        // Saved as production while the session waits for reconnecting: the agent tools treat it as production at once (no
        // run_select; E2E WP-99 M2; WP-103: in the saved environment).
        return stored is { IsProduction: true } && !open.IsProduction ? effective.InEnvironment(stored.Environment) : effective;
    }

    /// <summary>
    /// The lower of the open and the saved release: an open connection keeps the profile it connected with when the session
    /// would change (kind, address, user – <see cref="ConnectionProfile.AppliesAtOnce"/>), but a release withdrawn in the
    /// dialog applies at once, also then, and a deleted connection is released no more (review WP-99).
    /// </summary>
    /// <remarks>
    /// The columns hidden from agents count from both profiles together (WP-99 M2), and a connection saved as Prod counts as
    /// Prod: whatever the dialog tightens applies at once, also while the open connection keeps its profile.
    /// </remarks>
    private static AgentAccess Access(ConnectionProfile open, ConnectionProfile? stored)
    {
        var release = stored?.AgentAccess ?? AgentAccess.Off;
        return release < open.AgentAccess ? release : open.AgentAccess;
    }
}
