using FerretSharp.Core.Data;
using FerretSharp.Core.Query;

namespace FerretSharp.UI.State;

/// <summary>What the rounds of a watched tab (WP-109) need of its grid; the table grid implements it.</summary>
public interface IWatchedGrid
{
    /// <summary>First and last visible row; null while the grid shows none or its page is hidden (window minimized).</summary>
    Task<(int First, int Last)?> VisibleRowsAsync();

    /// <summary>The tab is shown (its tab is the one in front, or in a window of its own) with its data view.</summary>
    bool IsShown { get; }

    /// <summary>Counts the queries from the first row (filter, sort order, F5): a round read before one is stale.</summary>
    int QueryVersion { get; }

    /// <summary>The row the grid holds at this position; null if its block is not held.</summary>
    RowData? RowAt(int index);

    /// <summary>The number of rows the grid holds if it holds all of them; null otherwise.</summary>
    int? HeldEnd { get; }

    /// <summary>Reads the rows at <paramref name="page"/> with the tab's filter and sort order, in a new snapshot.</summary>
    Task<RowPage> ReadAsync(PageSpec page, CancellationToken cancellationToken);

    /// <summary>Shows the changed rows in place (positions from <paramref name="first"/>) and lights up their changed cells.</summary>
    Task RedrawAsync(int first, IReadOnlyList<WatchedRow> rows);

    /// <summary>Loads the held rows again where they are (rows were inserted, gone or moved).</summary>
    Task ReloadAsync();

    /// <summary>The footer shows the counts anew.</summary>
    void Changed();
}

/// <summary>
/// Runs the rounds of a watched tab (WP-109) while its grid lives: waits the interval, skips a round while the tab is not shown
/// or its window is minimized, ends the watch after <see cref="TabWatch.MaxDuration"/> or when reading fails (the footer says
/// why). One round at a time: a slow one delays the next instead of piling up. Started and stopped from the UI thread.
/// </summary>
public sealed class WatchRunner(TableTab tab, IWatchedGrid grid, TimeProvider time) : IDisposable
{
    /// <summary>Rows read above and below the visible ones: a row moved a little is found again, not counted as gone.</summary>
    public const int Margin = 50;

    /// <summary>At most this many rows per round (the visible ones of a tall window with both margins).</summary>
    public const int MaxRows = 400;

    private CancellationTokenSource? _cts;
    private TabWatch? _running;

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

                if (!grid.IsShown)
                {
                    continue;
                }

                try
                {
                    await RoundAsync(watch, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    End(watch, ex is Core.Connections.DatabaseException db ? db.Display : ex.Message);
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

    private void End(TabWatch watch, string? error)
    {
        if (ReferenceEquals(tab.Watch, watch))
        {
            tab.StopWatch(new TabWatchEnd(watch.Interval, error));
            grid.Changed();
        }
    }

    /// <summary>One round: read the rows around the visible ones again, compare, show.</summary>
    internal async Task RoundAsync(TabWatch watch, CancellationToken cancellationToken)
    {
        if (await grid.VisibleRowsAsync() is not var (first, last))
        {
            return;
        }

        var from = Math.Max(0, first - Margin);
        var count = Math.Min(last + 1 + Margin - from, MaxRows);
        var version = grid.QueryVersion;
        var page = await grid.ReadAsync(new PageSpec(from, count), cancellationToken);
        if (grid.QueryVersion != version || !ReferenceEquals(tab.Watch, watch))
        {
            return; // the grid read anew meanwhile (filter, sort order, F5) or the watch ended: positions no longer match
        }

        var before = Enumerable.Range(from, count).Select(grid.RowAt).ToList();
        var visible = (first - from)..Math.Min(last + 1 - from, count);
        var round = watch.Rows.Compare(before, page.Rows, visible, grid.HeldEnd - from);
        if (round.IsEmpty)
        {
            return;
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
    }
}
