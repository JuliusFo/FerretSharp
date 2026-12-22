namespace FerretSharp.UI.State;

/// <summary>What to do about a page whose renderer crashed (<see cref="CrashedPages{TPage}"/>).</summary>
public enum CrashStep
{
    /// <summary>Not a page of an open window, or already asked about.</summary>
    Nothing,

    /// <summary>Load it anew.</summary>
    Reload,

    /// <summary>A native question or commit runs: it loads anew after that (<see cref="CrashedPages{TPage}.TakeWaiting"/>).</summary>
    Wait,

    /// <summary>It crashed again shortly after loading anew, or the browser is gone: ask whether to restart FerretSharp.</summary>
    AskRestart,
}

/// <summary>
/// Which of the windows' pages have crashed and what follows (review 3.70.0, A2, decision of the user: loaded anew once, a second
/// crash shortly after asks). Out of the host so it can be tested (review 3.83.0 windows, B2). Nothing is asked before
/// loading anew: the tabs and their changes live in <see cref="AppWork"/>, not in the page (decision of the user 2026-12-22,
/// A10 – the question said they would be lost, and "discard" discarded nothing). Used on the UI thread.
/// </summary>
/// <typeparam name="TPage">The host's WebView.</typeparam>
public sealed class CrashedPages<TPage>(TimeProvider? time = null)
    where TPage : notnull
{
    /// <summary>A crash within this time after loading anew asks instead of loading again (no loop).</summary>
    public static readonly TimeSpan AgainWithin = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly HashSet<TPage> _open = [];
    private readonly HashSet<TPage> _dead = [];
    private readonly Dictionary<TPage, DateTimeOffset> _reloadedAt = [];
    private readonly List<TPage> _waiting = [];

    /// <summary>The browser process has ended: only a restart brings any page back.</summary>
    public bool BrowserGone { get; private set; }

    /// <summary>The page crashed and has not loaded again.</summary>
    public bool IsDead(TPage page) => _dead.Contains(page);

    public bool IsOpen(TPage page) => _open.Contains(page);

    /// <summary>A window opened its page.</summary>
    public void Opened(TPage page) => _open.Add(page);

    /// <summary>The page loaded.</summary>
    public void Loaded(TPage page) => _dead.Remove(page);

    /// <summary>The page's window closed: nothing of it is kept.</summary>
    public void Closed(TPage page)
    {
        _open.Remove(page);
        _dead.Remove(page);
        _reloadedAt.Remove(page);
        _waiting.Remove(page);
    }

    /// <param name="busy">A native question or commit runs: loading anew would clear its hold on closing.</param>
    public CrashStep Crashed(TPage page, bool browserGone, bool busy)
    {
        if (!IsOpen(page))
        {
            return CrashStep.Nothing;
        }

        _dead.Add(page);
        if (browserGone)
        {
            // Every window's WebView reports it; one question is enough (review 3.83.0 windows, A28).
            var first = !BrowserGone;
            BrowserGone = true;
            return first ? CrashStep.AskRestart : CrashStep.Nothing;
        }

        return _reloadedAt.TryGetValue(page, out var at) && _time.GetUtcNow() - at <= AgainWithin ? CrashStep.AskRestart : Reloading(page, busy);
    }

    /// <summary>The page is to load anew, by itself or because the user chose it.</summary>
    public CrashStep Reloading(TPage page, bool busy)
    {
        if (!IsOpen(page) || BrowserGone)
        {
            return CrashStep.Nothing;
        }

        if (busy)
        {
            if (!_waiting.Contains(page))
            {
                _waiting.Add(page); // before, it stayed white for good (review 3.83.0 windows, A12)
            }

            return CrashStep.Wait;
        }

        _waiting.Remove(page);
        _reloadedAt[page] = _time.GetUtcNow();
        return CrashStep.Reload;
    }

    /// <summary>The pages that waited for what was busy, once.</summary>
    public IReadOnlyList<TPage> TakeWaiting()
    {
        var waiting = _waiting.ToList();
        _waiting.Clear();
        return waiting;
    }
}
