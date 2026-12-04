using System.Collections.Concurrent;
using FerretSharp.Core.Agent;

namespace FerretSharp.UI.State;

/// <summary>
/// The window's side of the agents' bridge (WP-99 M3, <see cref="IAgentUi"/>): the tools post a request from a pool thread,
/// the shell takes it on the UI thread (<see cref="Received"/>, like the <see cref="LinkInbox"/>) and answers it. A request
/// the window does not take within <see cref="AnswerTime"/> is given up – and then not carried out later either.
/// </summary>
public sealed class AgentUiInbox(TimeProvider? time = null) : IAgentUi
{
    /// <summary>How long a tool waits for the window to take its request (it only opens a tab or a dialog).</summary>
    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(10);

    private readonly ConcurrentQueue<AgentUiRequest> _requests = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A request was posted; may fire on a background thread.</summary>
    public event Action? Received;

    public Task<string> OpenTableAsync(AgentTableRequest request, CancellationToken cancellationToken) => PostAsync(request, cancellationToken);

    public Task<string> OpenSqlAsync(AgentSqlRequest request, CancellationToken cancellationToken) => PostAsync(request, cancellationToken);

    public Task<string> ProposeChangesAsync(AgentProposal proposal, CancellationToken cancellationToken) => PostAsync(proposal, cancellationToken);

    /// <summary>The next request still waiting for its answer; those given up are skipped.</summary>
    public bool TryTake(out AgentUiRequest request)
    {
        while (_requests.TryDequeue(out request!))
        {
            if (!request.GivenUp)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<string> PostAsync(object payload, CancellationToken cancellationToken)
    {
        var request = new AgentUiRequest(payload);
        _requests.Enqueue(request);
        Received?.Invoke();
        try
        {
            return await request.Answer.WaitAsync(AnswerTime, _time, cancellationToken);
        }
        catch (TimeoutException) when (request.GiveUp())
        {
            // Not taken in time: the window must not act on it later, unseen by the agent.
            throw new AgentException("FerretSharp's window did not take the request in time (it may be busy); nothing was done.");
        }
        catch (TimeoutException)
        {
            return await request.Answer.WaitAsync(cancellationToken); // taken meanwhile: the window is at it
        }
        catch (OperationCanceledException)
        {
            request.GiveUp();
            throw;
        }
    }
}

/// <summary>A request of an agent for the window, answered once: a message for the agent, or a refusal.</summary>
public sealed class AgentUiRequest(object payload)
{
    private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _state; // 0 open, 1 answered, 2 given up

    /// <summary><see cref="AgentTableRequest"/>, <see cref="AgentSqlRequest"/> or <see cref="AgentProposal"/>.</summary>
    public object Payload { get; } = payload;

    public Task<string> Answer => _answer.Task;

    /// <summary>The tool stopped waiting: the window leaves it alone.</summary>
    public bool GivenUp => Volatile.Read(ref _state) == 2;

    /// <summary>Claims the request for the window; false if the tool gave up meanwhile (then nothing may happen).</summary>
    public bool Take() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;

    public void Done(string message) => _answer.TrySetResult(message);

    public void Refuse(string message) => _answer.TrySetException(new AgentException(message));

    internal bool GiveUp() => Interlocked.CompareExchange(ref _state, 2, 0) == 0;
}
