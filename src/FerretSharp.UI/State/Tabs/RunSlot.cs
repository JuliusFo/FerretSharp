namespace FerretSharp.UI.State;

/// <summary>
/// The one run of a SQL or LINQ tab (review 3.83.0 SQL run, B2): from the click to the last statement, with the waits and the question in
/// between. The tab holds it, not its view – closing the tab during the rollback before DDL let the DDL run all the same (A13), and a
/// script started from a cell gave a running tab its values and then did not start (A11). UI thread only.
/// </summary>
public sealed class RunSlot
{
    private TabRun? _current;

    /// <summary>A run prepares, asks, rolls back or runs; a second start is ignored.</summary>
    public bool IsBusy => _current is not null;

    /// <summary>Takes the slot at once, before the first <c>await</c> of the start; null while another run has it.</summary>
    public TabRun? TryStart() => _current is null ? _current = new TabRun(this) : null;

    /// <summary>The tab or its view goes away: the run stops, nothing of it starts any more, and the slot is free.</summary>
    public void Abandon()
    {
        if (_current is { } run)
        {
            run.Cancel();
            run.Dispose();
        }
    }

    internal void Release(TabRun run)
    {
        if (ReferenceEquals(_current, run))
        {
            _current = null;
        }
    }
}

/// <summary>A run of a tab (<see cref="RunSlot"/>), with one token for all of it. Disposed when its last statement ended.</summary>
public sealed class TabRun : IDisposable
{
    private readonly RunSlot _slot;
    private readonly CancellationTokenSource _cts = new();
    private bool _ended;

    internal TabRun(RunSlot slot)
    {
        _slot = slot;
        Token = _cts.Token;
    }

    /// <summary>Of every wait and statement of the run; still readable after its end.</summary>
    public CancellationToken Token { get; }

    /// <summary>"Cancel", or the tab went away: what runs ends, nothing else of the run starts.</summary>
    public bool IsCancelled => Token.IsCancellationRequested;

    public void Cancel()
    {
        if (!_ended)
        {
            _cts.Cancel();
        }
    }

    /// <summary>The tab takes the next start.</summary>
    public void Dispose()
    {
        if (!_ended)
        {
            _ended = true;
            _slot.Release(this);
            _cts.Dispose();
        }
    }
}
