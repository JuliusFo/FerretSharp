using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// A connection open in FerretSharp as the agent tools see it (WP-99): what the window already loaded – the schema, the C#
/// model, the code use. The tools open no session of their own and never ask for a password.
/// </summary>
/// <param name="Schema">The loaded schema; null while connecting or after a failed connect.</param>
/// <param name="Mapping">The C# model mapped onto the schema; null without a linked project or model file, or while loading.</param>
/// <param name="CodeUsage">Builds or returns the code use of the linked project; null without one.</param>
/// <param name="ReportExceptions">The tables the model report leaves out for this connection (WP-27).</param>
public sealed record AgentConnection(
    ConnectionProfile Profile,
    SchemaCache? Schema,
    string? ServerVersion,
    ClrModelMapping? Mapping,
    Func<CancellationToken, Task<CodeUsageResult?>>? CodeUsage,
    Func<ReportExceptions>? ReportExceptions);

/// <summary>The connections open in the window, for the agent tools; read from any thread.</summary>
public interface IAgentConnections
{
    IReadOnlyList<AgentConnection> Open { get; }
}

/// <summary>A tool call that cannot be answered as asked; the message goes to the agent (English, like the tool descriptions).</summary>
public sealed class AgentException(string message) : Exception(message);
