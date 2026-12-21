using FerretSharp.Core.Data;

namespace FerretSharp.UI.State;

/// <summary>
/// A watched table tab (WP-109): every few seconds the rows around the visible ones are read again on the connection's watch
/// session (<c>ActiveConnection.WatchReads</c>, committed state only) and what changed shows in the grid. Meanwhile the tab
/// reads everything on that session and is read only. Not saved; ends by itself after <see cref="MaxDuration"/>. Used from the
/// UI thread only.
/// </summary>
public sealed class TabWatch : IDisposable
{
    /// <summary>The intervals to choose from; at least five seconds (decision of the user 2026-12-13, proposal of the roadmap).</summary>
    public static readonly IReadOnlyList<TimeSpan> Intervals = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    /// <summary>The interval a watch starts with.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(10);

    /// <summary>A watch ends by itself after this long: nobody watches for hours, and every round reads.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(15);

    private readonly IDisposable _hold;
    private readonly Dictionary<RowKey, IReadOnlyList<int>> _flash = [];

    internal TabWatch(TimeSpan interval, DateTimeOffset started, IDisposable hold)
    {
        Interval = interval;
        Started = started;
        _hold = hold;
    }

    public TimeSpan Interval { get; private set; }

    /// <summary>When the watch began, or was continued after it ended.</summary>
    public DateTimeOffset Started { get; }

    /// <summary>What changed since the watch began.</summary>
    public RowWatch Rows { get; } = new();

    /// <summary>The interval changed: the next round waits that long.</summary>
    public event Action? IntervalChanged;

    public void SetInterval(TimeSpan interval)
    {
        if (interval == Interval || !Intervals.Contains(interval))
        {
            return;
        }

        Interval = interval;
        IntervalChanged?.Invoke();
    }

    /// <summary>
    /// The cells of a round that reloads the grid (rows moved): they light up when their row arrives again, by key – their
    /// position may have changed.
    /// </summary>
    internal void FlashAfterReload(IEnumerable<WatchedRow> rows)
    {
        foreach (var row in rows)
        {
            _flash[row.Row.Key] = row.Columns;
        }
    }

    /// <summary>Forgets the cells still to light up: the reload they waited for was superseded.</summary>
    internal void DropFlash() => _flash.Clear();

    /// <summary>The columns to light up in this row once (see <see cref="FlashAfterReload"/>); null if none.</summary>
    internal IReadOnlyList<int>? TakeFlash(RowKey key) => _flash.Remove(key, out var columns) ? columns : null;

    /// <summary>The watch ends: the watch session closes with the last watched tab of the connection.</summary>
    public void Dispose() => _hold.Dispose();
}

/// <summary>Why a watch ended by itself (not by the user): the footer says so and offers to go on.</summary>
/// <param name="Interval">The interval it ran with, to go on with.</param>
/// <param name="Error">Why reading failed; null if the time ran out.</param>
public sealed record TabWatchEnd(TimeSpan Interval, string? Error);

/// <summary>A tab whose watch ended when its connection went away, for the tab restored in its place (<see cref="ShellState.ClearWorkspaces"/>).</summary>
/// <param name="SavedAt">The tab's index in its workspace's saved list.</param>
internal sealed record EndedWatch(int SavedAt, Core.Schema.TableRef Table, TabWatchEnd End);
