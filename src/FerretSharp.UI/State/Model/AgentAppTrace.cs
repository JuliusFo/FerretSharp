using FerretSharp.Core.Agent;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.Settings;

namespace FerretSharp.UI.State;

/// <summary>
/// The app statements (WP-33) for the agent tools (WP-99 M4): only while the user turned on "App statements for agents", and
/// never the app's command line. Read on a pool thread: the settings and the process are replaced whole, the recording is
/// taken under the trace's lock (<see cref="AppTraceService.Snapshot"/>).
/// </summary>
public sealed class AgentAppTrace(AppTraceService trace, AppSettingsService settings) : IAgentAppTrace
{
    public bool Released => settings.Current.AgentAppStatements;

    public AgentAppRecording? Recording =>
        trace.Process is { } process
            ? Of(process, trace.Match)
            : null;

    /// <remarks>
    /// Several connections that fit the app equally well (a reader and a writer on one address): one that hides columns is
    /// enough, it may be the app's (deep review 3.84.0 outside input, OA4).
    /// </remarks>
    private AgentAppRecording Of(TraceableProcess process, AppConnectionMatch match) => new(
        TraceableProcess.NameOf(process.Name, process.CommandLine), trace.Status == TraceStatus.Recording, match.Profile?.Id, trace.Snapshot,
        (match.Profile is { } profile ? [profile] : match.Candidates).Any(p => AgentHiddenColumns.Parse(p.AgentHiddenColumns).Count > 0));
}
