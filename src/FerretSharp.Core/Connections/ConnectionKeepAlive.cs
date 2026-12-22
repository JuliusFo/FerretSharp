using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Connections;

/// <summary>
/// Pings idle sessions of every open connection (WP-24: also those in the background) every <see cref="Interval"/> (if <see cref="AppSettings.KeepAlive"/>
/// is on), so a lost connection is reported at once instead of on the next click, and firewalls do not drop idle
/// connections. Sessions that ran a statement within the last <see cref="IdleFor"/> are not pinged.
/// </summary>
public sealed class ConnectionKeepAlive(IOpenConnections connections, AppSettingsService settings, TimeProvider? timeProvider = null) : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    /// <summary>Shorter than <see cref="Interval"/>: a session pinged on the last tick counts as idle again on the next.</summary>
    public static readonly TimeSpan IdleFor = TimeSpan.FromMinutes(1);

    /// <summary>A ping on a dead network can hang; it is cancelled after this and left to the next statement.</summary>
    public static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(30);

    /// <summary>After waking from sleep, the network (and the VPN) needs a moment before a ping can tell anything.</summary>
    public static readonly TimeSpan ResumeDelay = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private ITimer? _timer;
    private ITimer? _soon;
    private int _running;

    /// <summary>A ping found a session of this connection gone; may fire on a background thread.</summary>
    public event Action<ActiveConnection, DatabaseException>? ConnectionLost;

    public void Start() => _timer ??= _time.CreateTimer(_ => _ = TickAsync(), null, Interval, Interval);

    private int _again;

    /// <summary>
    /// The computer woke from sleep: one round after <see cref="ResumeDelay"/> instead of up to <see cref="Interval"/> later, so
    /// connections that died meanwhile are reported (and reconnected, <see cref="AppSettings.AutoReconnect"/>) before the next
    /// click. Every session has been idle that long; a ping that hangs on a network still coming up ends after <see cref="PingTimeout"/>.
    /// </summary>
    public void CheckSoon()
    {
        // A round may run already: the regular timer is overdue after sleep and fires at once, before the network is back. This
        // one then follows it instead of being skipped (review 3.83.0, A8).
        var soon = _time.CreateTimer(_ =>
        {
            Interlocked.Exchange(ref _again, 1);
            _ = TickAsync();
        }, null, ResumeDelay, Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _soon, soon)?.Dispose();
    }

    /// <summary>One round of pings (the timer calls it; public for tests). Skipped if the previous one still runs.</summary>
    public async Task TickAsync()
    {
        if (!settings.Current.KeepAlive || Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _again, 0);
                // Side by side (decision of the user, 2026-12-22): one after another, twelve connections gone silent took six
                // minutes until the last was looked at. Within a connection still one session after the other.
                await Task.WhenAll(connections.All.Where(c => c.IsConnected).Select(PingAsync));
            }
            while (Volatile.Read(ref _again) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0); // a full fence: the look at _again below must not come before it
        }

        if (Volatile.Read(ref _again) == 1)
        {
            await TickAsync(); // asked for between the last look at it and the end of this round (code review R13, 8)
        }
    }

    private async Task PingAsync(ActiveConnection connection)
    {
        using var timeout = new CancellationTokenSource(PingTimeout, _time);
        var token = timeout.Token;
        var schema = connection.Schema; // one per connect: tells a loss of this connect from one of the sessions before
        var ping = Task.Run(() => connection.PingIdleSessionsAsync(IdleFor, token), CancellationToken.None);
        try
        {
            // The timeout bounds the wait, not only the ping (review 3.40.0, A4): a cancel the VPN swallows left the ping –
            // and with it the round – hanging. The ping left behind keeps its session busy; the next round skips it.
            Report(await ping.WaitAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // It still tells when TCP gives up, minutes later: nobody listened, and the loss came with the next click
            // (review 3.83.0, A8).
            _ = ping.ContinueWith(late => Report(late.IsCompletedSuccessfully ? late.Result : null), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }

        void Report(DatabaseException? lost)
        {
            if (lost is not null && ReferenceEquals(connection.Schema, schema))
            {
                ConnectionLost?.Invoke(connection, lost);
            }
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _soon?.Dispose();
    }
}
