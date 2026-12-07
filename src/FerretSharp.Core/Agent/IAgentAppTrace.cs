using FerretSharp.Core.AppTrace;

namespace FerretSharp.Core.Agent;

/// <summary>
/// The statements of the app the user attached on the page "App statements" (WP-33), for agents (WP-99 M4, ADR 0058): only
/// while the user turned on "App statements for agents" in Settings › Agents (off by default, decision of the user 2026-12-04).
/// Read from any thread.
/// </summary>
public interface IAgentAppTrace
{
    /// <summary>The user lets agents see the recording (Settings › Agents).</summary>
    bool Released { get; }

    /// <summary>The recording of the app attached last; null if the user attached none.</summary>
    AgentAppRecording? Recording { get; }
}

/// <summary>A recording as agents see it: never the app's command line (it may hold a connection string).</summary>
/// <param name="App">The app's name (<see cref="TraceableProcess.NameOf"/>).</param>
/// <param name="Recording">Attached and recording now; false once detached or ended.</param>
/// <param name="ConnectionId">The connection of the app (<see cref="AppConnectionMatch"/>); named to the agent only if released.</param>
/// <param name="HidesColumns">
/// The saved profile of that connection hides columns from agents – also when it is not open (review of R10, #1): numbers in
/// the statements are then masked (decision of the user on review 3.75.0, A14).
/// </param>
public sealed record AgentAppRecording(string App, bool Recording, Guid? ConnectionId, RecordingSnapshot Snapshot, bool HidesColumns);
