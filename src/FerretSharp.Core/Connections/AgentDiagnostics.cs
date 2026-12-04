using FerretSharp.Core.Agent;
using FerretSharp.Core.ServerLoad;

namespace FerretSharp.Core.Connections;

/// <summary>
/// <see cref="IAgentDiagnostics"/> over the agents' <see cref="ReadSession"/> (WP-99 M4), like <see cref="AgentRows"/>: the
/// tools see three reads, never the session or the reader. Sessions leave here as <see cref="AgentSession"/> – OS user, machine
/// and client info never reach <c>Core.Agent</c>. A read given up on leaves the session at once (<see cref="ReadSession.Reset"/>).
/// </summary>
internal sealed class AgentDiagnostics(ReadSession reads) : IAgentDiagnostics
{
    public Task<IReadOnlyList<StatementRow>> ReadTopStatementsAsync(TopStatementSort sort, StatementFilter filter, int count, CancellationToken cancellationToken) =>
        ReadAsync((load, ct) => load.ReadTopSinceLoadAsync(sort, filter, count, ct), cancellationToken);

    public async Task<IReadOnlyList<AgentSession>> ReadActiveSessionsAsync(CancellationToken cancellationToken) =>
        [.. (await ReadAsync((load, ct) => load.ReadActiveSessionsAsync(ct), cancellationToken)).Select(AgentSession.Of)];

    public async Task<IReadOnlyList<AgentSession>> ReadBlockingSessionsAsync(CancellationToken cancellationToken) =>
        [.. (await ReadAsync((load, ct) => load.ReadBlockingSessionsAsync(ct), cancellationToken)).Select(AgentSession.Of)];

    private async Task<T> ReadAsync<T>(Func<IServerLoadReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await reads.ReadServerLoadAsync(read, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reads.Reset();
            throw;
        }
    }
}
