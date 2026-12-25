using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// A connection open in FerretSharp as the agent tools see it (WP-99): what the window already loaded – the schema, the C#
/// model, the code use – and, for rows, the narrow read path of the agents' session. The tools never ask for a password.
/// </summary>
/// <param name="Schema">The loaded schema; null while connecting or after a failed connect.</param>
/// <param name="Mapping">The C# model mapped onto the schema; null without a linked project or model file, or while loading.</param>
/// <param name="CodeUsage">Builds or returns the code use of the linked project; null without one.</param>
/// <param name="ReportExceptions">The tables the model report leaves out for this connection (WP-27).</param>
/// <param name="Rows">
/// The rows of the connection on the agents' own session (WP-99 M2); null while not connected. The tools use it only where
/// the connection is released for <see cref="AgentAccess.Data"/>.
/// </param>
/// <param name="Diagnostics">The server's load on the agents' session (WP-99 M4); null while not connected.</param>
public sealed record AgentConnection(
    ConnectionProfile Profile,
    SchemaCache? Schema,
    string? ServerVersion,
    ClrModelMapping? Mapping,
    Func<CancellationToken, Task<CodeUsageResult?>>? CodeUsage,
    Func<ReportExceptions>? ReportExceptions,
    IAgentRows? Rows = null,
    IAgentDiagnostics? Diagnostics = null);

/// <summary>The connections open in the window, for the agent tools; read from any thread.</summary>
public interface IAgentConnections
{
    IReadOnlyList<AgentConnection> Open { get; }

    /// <summary>A connection was opened, closed or saved: what <see cref="Open"/> answers may be another. Raised on any thread.</summary>
    event Action? Changed;
}

/// <summary>A tool call that cannot be answered as asked; the message goes to the agent (English, like the tool descriptions).</summary>
public sealed class AgentException(string message) : Exception(message);
