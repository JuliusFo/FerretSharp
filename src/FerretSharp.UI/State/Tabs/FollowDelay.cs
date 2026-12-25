namespace FerretSharp.UI.State;

/// <summary>
/// The wait before a detail pane reads (WP-114): its source and the pane are seen at once, so following every row the focus
/// passes (arrow keys, Page Down) would read each – over the VPN a roundtrip per row. Each move restarts the wait; the pane
/// reads once the focus rests for <see cref="Delay"/>. Used from the UI thread only.
/// </summary>
public sealed class FollowDelay(TimeProvider? time = null) : IDisposable
{
    /// <summary>300 ms after the last move (decision of the user, 2026-12-09).</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private CancellationTokenSource? _wait;

    /// <summary>A wait runs: who started it reads after it.</summary>
    public bool IsWaiting { get; private set; }

    /// <summary>Waits <see cref="Delay"/>; true if no other wait started meanwhile and the delay was not cancelled.</summary>
    public async Task<bool> SettledAsync()
    {
        Cancel();
        var wait = _wait = new CancellationTokenSource();
        IsWaiting = true;
        try
        {
            await Task.Delay(Delay, _time, wait.Token);
            return ReferenceEquals(wait, _wait);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(wait, _wait))
            {
                IsWaiting = false;
            }
        }
    }

    /// <summary>A wait running ends without reading (the pane closed, its tab went out of view).</summary>
    public void Cancel()
    {
        if (_wait is { } wait)
        {
            _wait = null;
            IsWaiting = false;
            wait.Cancel();
            wait.Dispose();
        }
    }

    public void Dispose() => Cancel();
}
