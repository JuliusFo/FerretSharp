namespace FerretSharp.Core.Agent;

/// <summary>One tool call of an agent (WP-99): what was asked, on which connection, how long it took, whether it failed.</summary>
/// <param name="Subject">The object or search text the call was about; never a value of a row.</param>
/// <param name="Error">Why the call failed; null if it answered.</param>
public sealed record AgentCall(DateTimeOffset At, string Tool, string? Connection, string? Subject, TimeSpan Took, string? Error);

/// <summary>
/// What agents did in this run (WP-99, ADR 0058): the last <see cref="Capacity"/> calls and the agents connected now, for the
/// status bar and the dock. Only in memory – the log file gets tool and connection, nothing else. Thread-safe;
/// <see cref="Changed"/> fires on the thread that changed it.
/// </summary>
public sealed class AgentCallLog
{
    public const int Capacity = 200;

    private readonly Lock _lock = new();
    private readonly List<AgentCall> _calls = [];
    private int _total;
    private int _sessions;

    public event Action? Changed;

    /// <summary>The kept calls, newest first.</summary>
    public IReadOnlyList<AgentCall> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. Enumerable.Reverse(_calls)];
            }
        }
    }

    /// <summary>All calls of this run, also those no longer kept.</summary>
    public int Total
    {
        get
        {
            lock (_lock)
            {
                return _total;
            }
        }
    }

    /// <summary>Agents connected right now.</summary>
    public int Sessions
    {
        get
        {
            lock (_lock)
            {
                return _sessions;
            }
        }
    }

    public void Add(AgentCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        lock (_lock)
        {
            _calls.Add(call);
            if (_calls.Count > Capacity)
            {
                _calls.RemoveAt(0);
            }

            _total++;
        }

        Changed?.Invoke();
    }

    /// <summary>An agent connected; disposing the result says it went away.</summary>
    public IDisposable SessionStarted()
    {
        lock (_lock)
        {
            _sessions++;
        }

        Changed?.Invoke();
        return new Session(this);
    }

    private void SessionEnded()
    {
        lock (_lock)
        {
            _sessions--;
        }

        Changed?.Invoke();
    }

    private sealed class Session(AgentCallLog log) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                log.SessionEnded();
            }
        }
    }
}
