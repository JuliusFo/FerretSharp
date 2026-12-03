using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.UI.State;

/// <summary>
/// The open connections for the agent tools (WP-99): what each scope already loaded – schema, C# model, code use. Read on a
/// pool thread; the hub's list is copied under its lock, the rest are properties that are replaced whole.
/// </summary>
public sealed class AgentConnections(ConnectionHub hub, ReportExceptionSource exceptions) : IAgentConnections
{
    public IReadOnlyList<AgentConnection> Open =>
    [
        .. hub.Open
            .Where(scope => scope.Active.Profile is not null)
            .Select(scope =>
            {
                var profile = scope.Active.Profile!;
                return new AgentConnection(
                    profile,
                    scope.Active.IsConnected ? scope.Active.Schema : null,
                    scope.Active.ServerVersion,
                    scope.Models.Mapping,
                    profile.ClrProject is null ? null : ct => scope.Usage.EnsureAsync(ct),
                    () => exceptions.For(profile).Exceptions);
            }),
    ];
}
