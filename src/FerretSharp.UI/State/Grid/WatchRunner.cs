using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>What the rounds of a watched tab (WP-109) need of its grid; the table grid implements it.</summary>
public interface IWatchedGrid
{
    /// <summary>First and last visible row; null while the grid shows none or its page is hidden (window minimized).</summary>
    Task<(int First, int Last)?> VisibleRowsAsync();

    /// <summary>The tab is shown (its tab is the one in front, or in a window of its own) with its data view.</summary>
    bool IsShown { get; }

    /// <summary>
    /// The grid loads blocks (after a round reloaded them, or the user scrolled) or the watch session reads for someone else
    /// (an export, a count, another watched tab): a round now would compare with the rows of before and count them twice
    /// (review WP-109, 6), or wait behind that read until its limit gave up the session under it (N1).
    /// </summary>
    bool IsLoading { get; }

    /// <summary>Why the tab cannot be watched after all, once its structure is known (no row key, review WP-109, 10); null if it can.</summary>
    string? Refusal { get; }

    /// <summary>Counts the queries from the first row (filter, sort order, F5): a round read before one is stale.</summary>
    int QueryVersion { get; }

    /// <summary>The row the grid holds at this position; null if its block is not held.</summary>
    RowData? RowAt(int index);

    /// <summary>The number of rows the grid holds if it holds all of them; null otherwise.</summary>
    int? HeldEnd { get; }

    /// <summary>
    /// Reads the rows at <paramref name="page"/> with the tab's filter and sort order; <paramref name="newSnapshot"/>: in a new
    /// snapshot first on a read-only profile (a first page starts one itself).
    /// </summary>
    Task<RowPage> ReadAsync(PageSpec page, bool newSnapshot, CancellationToken cancellationToken);

    /// <summary>Shows the changed rows in place (positions from <paramref name="first"/>) and lights up their changed cells.</summary>
    Task RedrawAsync(int first, IReadOnlyList<WatchedRow> rows);

    /// <summary>Loads the held rows again where they are (rows were inserted, gone or moved).</summary>
    Task ReloadAsync();

    /// <summary>The footer shows the counts anew.</summary>
    void Changed();

    /// <summary>Gives up the watch session: a round that hangs (silent VPN) ends with it.</summary>
    void GiveUpSession();
}

/// <summary>
/// Runs the rounds of a watched tab (WP-109) while its grid lives: waits the interval, skips a round while the tab is not shown
/// or its window is minimized, ends the watch after <see cref="TabWatch.MaxDuration"/> or when reading fails (the footer says
/// why). One round at a time: a slow one delays the next instead of piling up, and one that takes longer than
/// <see cref="RoundLimit"/> gives up the session and ends the watch. Started and stopped from the UI thread.
/// </summary>
public sealed class WatchRunner(TableTab tab, IWatchedGrid grid, TimeProvider time, ILogger? logger = null) : IDisposable
{
    /// <summary>
    /// A round may take its interval and this much more; then it hangs (connections.md: a limit per pass). More than the 43 s
    /// opening a session may take over a VPN at worst (review WP-109, N2).
    /// </summary>
    public static readonly TimeSpan RoundGrace = TimeSpan.FromSeconds(60);

    /// <summary>Rows read above and below the visible ones: a row moved a little is found again, not counted as gone.</summary>
    public const int Margin = 50;

    /// <summary>At most this many rows per round (the visible ones of a tall window with both margins).</summary>
    public const int MaxRows = 400;

    private CancellationTokenSource? _cts;
    private TabWatch? _running;
    private bool _reloaded;

    /// <summary>The round running now (tests).</summary>
    internal Task Loop { get; private set; } = Task.CompletedTask;

    /// <summary>Starts the rounds if the tab is watched and they do not run for this watch yet; stops them if it is not.</summary>
    public void Follow()
    {
        if (ReferenceEquals(_running, tab.Watch))
        {
            return;
        }

        Stop();
        if (tab.Watch is not { } watch)
        {
            return;
        }

        _running = watch;
        _cts = new CancellationTokenSource();
        Loop = RunAsync(watch, _cts.Token);
    }

    public void Dispose() => Stop();

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _running = null;
    }

    private async Task RunAsync(TabWatch watch, CancellationToken cancellationToken)
    {
        using var wake = new SemaphoreSlim(0);
        void Wake() => wake.Release();
        watch.IntervalChanged += Wake;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    var interval = Task.Delay(watch.Interval, time, waiting.Token);
                    var woken = wake.WaitAsync(waiting.Token);
                    var first = await Task.WhenAny(interval, woken);
                    await waiting.CancelAsync();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (first == woken)
                    {
                        continue; // a new interval starts the wait anew
                    }
                }

                if (time.GetUtcNow() - watch.Started >= TabWatch.MaxDuration)
                {
                    End(watch, null);
                    return;
                }

                if (!grid.IsShown || grid.IsLoading)
                {
                    continue;
                }

                if (_reloaded)
                {
                    // The reload of the last round may be between two blocks (not loading for a moment): one interval for it
                    // to finish, or a round would compare with half reloaded rows (review WP-109, N4).
                    _reloaded = false;
                    continue;
                }

                if (grid.Refusal is { } refusal)
                {
                    End(watch, refusal);
                    return;
                }

                var round = RoundAsync(watch, cancellationToken);
                try
                {
                    _reloaded = await round.WaitAsync(RoundLimit(watch), time, cancellationToken);
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    return; // stopped (tab closed, watch ended, grid gone): nothing to say, whatever the round threw meanwhile
                }
                catch (TimeoutException)
                {
                    // Nobody awaits the round left behind: its failure once the session is gone is expected, not an
                    // unobserved task exception in the log (review WP-109, N3).
                    _ = round.ContinueWith(t => logger?.LogDebug(t.Exception, "Watch round given up ended"), CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    logger?.LogWarning("Watch round of {Table} took longer than {Limit}; session given up", tab.Table.Ref, RoundLimit(watch));
                    grid.GiveUpSession();
                    End(watch, GridText.Watch_NotResponding);
                    return;
                }
                catch (Exception ex)
                {
                    // Also a cancellation not of this runner: the session was given up ("Disconnect session", disconnect)
                    // under the round (review WP-109, 1) – the footer must not go on saying "watching".
                    logger?.LogWarning(ex, "Watch round of {Table} failed", tab.Table.Ref);
                    End(watch, ex switch
                    {
                        OperationCanceledException => GridText.Watch_SessionGone,
                        DatabaseException db => db.Display,
                        RefusedException refused => refused.Message, // written for the user (not connected, login refused before)
                        _ => GridText.Watch_Failed,
                    });
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            watch.IntervalChanged -= Wake;
        }
    }

    /// <summary>How long a round of <paramref name="watch"/> may take.</summary>
    public static TimeSpan RoundLimit(TabWatch watch) => watch.Interval + RoundGrace;

    private void End(TabWatch watch, string? error)
    {
        if (ReferenceEquals(tab.Watch, watch))
        {
            tab.StopWatch(new TabWatchEnd(watch.Interval, error));
            grid.Changed();
        }
    }

    /// <summary>One round: read the rows around the visible ones again, compare, show. True if it reloaded the grid.</summary>
    internal async Task<bool> RoundAsync(TabWatch watch, CancellationToken cancellationToken)
    {
        watch.DropFlash(); // what a reload superseded meanwhile (scrolling, filter) did not light up: not later either (review WP-109, 14)
        if (await grid.VisibleRowsAsync() is not var (first, last))
        {
            return false;
        }

        var from = Math.Max(0, first - Margin);
        var count = Math.Min(last + 1 + Margin - from, MaxRows);
        var version = grid.QueryVersion;
        // From row 0 the read starts a new snapshot itself (review WP-109, 11: not twice per round).
        var page = await grid.ReadAsync(new PageSpec(from, count), newSnapshot: from > 0, cancellationToken);
        if (grid.QueryVersion != version || !ReferenceEquals(tab.Watch, watch))
        {
            return false; // the grid read anew meanwhile (filter, sort order, F5) or the watch ended: positions no longer match
        }

        var before = Enumerable.Range(from, count).Select(grid.RowAt).ToList();
        var visible = (first - from)..Math.Min(last + 1 - from, count);
        var round = watch.Rows.Compare(before, page.Rows, visible, grid.HeldEnd - from);
        if (round.IsEmpty)
        {
            return false;
        }

        if (round.Moved)
        {
            watch.FlashAfterReload(round.Changed);
            await grid.ReloadAsync();
        }
        else
        {
            await grid.RedrawAsync(from, round.Changed);
        }

        grid.Changed();
        return round.Moved;
    }
}
