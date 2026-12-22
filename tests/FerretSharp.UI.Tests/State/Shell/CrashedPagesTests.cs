using FerretSharp.UI.State;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// What follows when the page of a window crashes (review 3.70.0, A2): loaded anew once, asked about after a second crash.
/// Out of the host with review 3.83.0 windows, B2 – none of it had a test.
/// </summary>
public sealed class CrashedPagesTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly CrashedPages<string> _pages;

    public CrashedPagesTests()
    {
        _pages = new CrashedPages<string>(_time);
        _pages.Opened("main");
        _pages.Opened("other");
    }

    private CrashStep Crash(string page, bool browserGone = false, bool busy = false) => _pages.Crashed(page, browserGone, busy);

    [Fact]
    public void A_page_loads_anew_once_a_second_crash_shortly_after_asks()
    {
        Assert.Equal(CrashStep.Reload, Crash("main"));
        Assert.True(_pages.IsDead("main"));
        _pages.Loaded("main");
        Assert.False(_pages.IsDead("main"));

        _time.Advance(CrashedPages<string>.AgainWithin);
        Assert.Equal(CrashStep.AskRestart, Crash("main"));
        Assert.Equal(CrashStep.Reload, _pages.Reloading("main", busy: false)); // "No": once more
        Assert.Equal(CrashStep.Reload, Crash("other")); // each page on its own

        _time.Advance(CrashedPages<string>.AgainWithin + TimeSpan.FromSeconds(1));
        Assert.Equal(CrashStep.Reload, Crash("main"));
    }

    /// <summary>A12: skipped while a native question was open, it stayed white for good.</summary>
    [Fact]
    public void A_page_that_crashes_during_a_native_question_loads_anew_after_it()
    {
        Assert.Equal(CrashStep.Wait, Crash("other", busy: true));
        Assert.Equal(CrashStep.Wait, Crash("other", busy: true));

        Assert.Equal(["other"], _pages.TakeWaiting());
        Assert.Equal(CrashStep.Reload, _pages.Reloading("other", busy: false));
        Assert.Empty(_pages.TakeWaiting());
    }

    /// <summary>A28: every window reports the end of the one browser process, and each asked.</summary>
    [Fact]
    public void The_end_of_the_browser_is_asked_about_once()
    {
        Assert.Equal(CrashStep.AskRestart, Crash("main", browserGone: true));
        Assert.Equal(CrashStep.Nothing, Crash("other", browserGone: true));
        Assert.True(_pages.BrowserGone);
        Assert.Equal(CrashStep.Nothing, _pages.Reloading("main", busy: false));
    }

    [Fact]
    public void Nothing_is_done_for_the_page_of_a_closed_window()
    {
        Crash("other", busy: true);

        _pages.Closed("other");

        Assert.Empty(_pages.TakeWaiting());
        Assert.False(_pages.IsDead("other"));
        Assert.Equal(CrashStep.Nothing, Crash("other"));
    }
}
