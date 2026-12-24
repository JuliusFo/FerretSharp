namespace FerretSharp.UI.State;

/// <summary>
/// How far a DDL run is, and the way to cancel it. The panel that started it has one of its own; one whose view may be built
/// anew while statements run (the schema comparison) hands in one that outlives the panel – with the panel went "Cancel" and
/// "Disconnect session", and the dialog could not be closed either (review 3.83.0 schema-compare-audit, A23).
/// </summary>
public sealed class DdlRunState
{
    /// <summary>The statement at hand, or that the open transaction is rolled back; null while none runs.</summary>
    public string? Running { get; private set; }

    public DateTimeOffset Started { get; private set; }

    /// <summary>The open write transaction is rolled back before the DDL; <see cref="Running"/> holds the text shown.</summary>
    public bool RollingBack { get; private set; }

    /// <summary>The statements are through, the schema is being read again: nothing to cancel any more.</summary>
    public bool Reading { get; private set; }

    /// <summary>
    /// From the confirmation until the caller has followed the run – also while the open write transaction is rolled back first,
    /// before any statement (review WP-83: Close was free during the rollback), and while the caller works out what is left:
    /// "Run" was free with the whole old plan (review 3.83.0 table-design, A2).
    /// </summary>
    public bool Busy { get; private set; }

    private CancellationTokenSource? _cts;

    /// <summary>Raised on every step, for a view other than the panel that runs.</summary>
    public event Action? Changed;

    /// <summary>The run starts; the token is cancelled by <see cref="Cancel"/>.</summary>
    public CancellationToken Begin()
    {
        _cts = new CancellationTokenSource();
        (Busy, Running, RollingBack, Reading) = (true, null, false, false);
        Changed?.Invoke();
        return _cts.Token;
    }

    public void Show(string text, bool rollingBack = false)
    {
        (Running, Started, RollingBack) = (text, DateTimeOffset.Now, rollingBack);
        Changed?.Invoke();
    }

    public void StatementsOver()
    {
        (Running, RollingBack, Reading) = (null, false, true);
        Changed?.Invoke();
    }

    /// <summary>The run of <see cref="Begin"/> is over, unless another one began since: false, and that one goes on.</summary>
    public bool End(CancellationToken run)
    {
        if (_cts is null || _cts.Token != run)
        {
            return false;
        }

        End();
        return true;
    }

    public void End()
    {
        (Running, RollingBack, Reading, Busy) = (null, false, false, false);
        _cts?.Dispose();
        _cts = null;
        Changed?.Invoke();
    }

    /// <summary>Cancels the statement at hand and starts none after it.</summary>
    public void Cancel() => _cts?.Cancel();
}
