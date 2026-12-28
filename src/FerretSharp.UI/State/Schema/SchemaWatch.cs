using FerretSharp.Core.Settings;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>
/// Looks at the schema of every open connection again while it is open (WP-120, stage 2, ADR 0078): each about every <see cref="Every"/>,
/// at most one per <see cref="Tick"/> – so never all at once, also not after the computer woke. What a check does decides
/// <see cref="SinceLastVisitService.CheckAgainAsync"/>. The explorer and open tabs stay as they are; only the hint in the status bar
/// and the history follow.
/// </summary>
public sealed class SchemaWatch(ConnectionHub hub, SinceLastVisitService visits, AppSettingsService settings, ILogger<SchemaWatch> logger, TimeProvider? time = null) : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly CancellationTokenSource _lifetime = new();
    private ITimer? _timer;
    private long _lastTick;
    private int _running;

    /// <summary>Starts the timer; again (a second window, a page loaded anew) does nothing.</summary>
    public void Start()
    {
        if (_timer is null)
        {
            _lastTick = _time.GetTimestamp();
            _timer = _time.CreateTimer(_ => _ = TickAsync(), null, Tick, Tick);
        }
    }

    /// <summary>One look at the connection waiting longest (the timer calls it; public for tests). Skipped while the one before still runs.</summary>
    public async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            // Asleep in between: the sessions are probably gone, and the keep-alive looks at them first.
            var slept = _time.GetElapsedTime(_lastTick) > 2 * Tick;
            _lastTick = _time.GetTimestamp();
            if (slept || !settings.Current.WatchSchema || !visits.IsOn)
            {
                return;
            }

            if (NextDue() is { } next && next.Active.Schema is { } schema)
            {
                await visits.CheckAgainAsync(next, schema, _lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // the app closes
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Looking for schema changes failed"); // a hint, never a reason to fail
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>
    /// The connection whose last check is longest ago, if that is <see cref="Every"/> or more. Not one that is lost or whose explorer session works
    /// right now: a click there must not wait behind this; the next tick asks again.
    /// </summary>
    private ConnectionScope? NextDue() =>
        hub.Open
            .Where(s => s.Active is { IsConnected: true, Lost: null, ExplorerIsIdle: true, Schema: { IsFromCache: false } })
            .Select(s => (Scope: s, Since: visits.SinceAsked(s.Id, s.Active.Schema!)))
            .Where(s => s.Since >= Every)
            .OrderByDescending(s => s.Since)
            .Select(s => s.Scope)
            .FirstOrDefault();

    public void Dispose()
    {
        _timer?.Dispose();
        _lifetime.Cancel();
    }
}
