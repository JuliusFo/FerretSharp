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
                var profile = scope.Active.Profile!;
                profile = profile with { AgentAccess = Access(profile), AgentHiddenColumns = Hidden(profile) };
                return new AgentConnection(
                    profile,
                    scope.Active.IsConnected ? scope.Active.Schema : null,
                    scope.Active.ServerVersion,
                    scope.Models.Mapping,
                    profile.ClrProject is null ? null : ct => scope.Usage.EnsureAsync(ct),
                    () => exceptions.For(profile).Exceptions,
                    scope.Active.IsConnected ? scope.Active.AgentRows : null);
            }),
    ];

    /// <summary>
    /// The lower of the open and the saved release: an open connection keeps the profile it connected with when the session
    /// would change (kind, address, user – <see cref="ConnectionProfile.SessionDiffers"/>), but a release withdrawn in the
    /// dialog applies at once, also then, and a deleted connection is released no more (review WP-99).
    /// </summary>
    private AgentAccess Access(ConnectionProfile open)
    {
        var stored = saved.Profiles.FirstOrDefault(p => p.Id == open.Id)?.AgentAccess ?? AgentAccess.Off;
        return stored < open.AgentAccess ? stored : open.AgentAccess;
    }

    /// <summary>
    /// The columns hidden from agents in the open and the saved profile together (WP-99 M2): a pattern added in the dialog
    /// applies at once, also while the open connection keeps its profile.
    /// </summary>
    private string? Hidden(ConnectionProfile open) =>
        AgentHiddenColumns.Union(open.AgentHiddenColumns, saved.Profiles.FirstOrDefault(p => p.Id == open.Id)?.AgentHiddenColumns);
}
