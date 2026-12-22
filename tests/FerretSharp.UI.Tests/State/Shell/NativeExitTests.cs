using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Closing with open work while no page can ask (review 3.70.0, A2; review 3.83.0 windows, A9, A11).</summary>
public sealed class NativeExitTests
{
    private readonly CountingTimeProvider _time = new();
    private readonly List<string> _asked = [];

    private Task<bool> FinishAsync(ExitGuard guard, bool? answer, bool anyway = false, Func<bool>? giveUp = null) => NativeExit.FinishAsync(
        guard,
        (work, again) => { _asked.Add(string.Join("|", work) + (again ? " again" : "")); return answer; },
        () => { _asked.Add("anyway"); return anyway; },
        () => { _asked.Add("silent"); return giveUp?.Invoke() ?? false; },
        _time);

    private static ExitGuard Guard(Func<Task<bool>> commit) => new() { OpenWork = () => ["Kasse", "Lager"], CommitAll = commit };

    [Theory]
    [InlineData(null, true, false, false, "Kasse|Lager")] // keep it open
    [InlineData(true, true, false, true, "Kasse|Lager")]
    [InlineData(true, false, false, false, "Kasse|Lager anyway")] // not everything could be committed
    [InlineData(true, false, true, true, "Kasse|Lager anyway")]
    public async Task The_work_is_named_and_the_answer_counts(bool? answer, bool committed, bool anyway, bool closes, string asked)
    {
        Assert.Equal(closes, await FinishAsync(Guard(() => Task.FromResult(committed)), answer, anyway));
        Assert.Equal(asked, string.Join(" ", _asked));
    }

    /// <summary>Code review R14, 3: another window goes on working behind the box – what came up there was dropped or committed unnamed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Work_that_came_up_behind_the_question_is_named_before_the_answer_counts(bool commit)
    {
        List<string> open = ["Kasse", "Lager"];
        var committed = 0;
        var guard = new ExitGuard { OpenWork = () => [.. open], CommitAll = () => { committed++; return Task.FromResult(true); } };

        Assert.True(await NativeExit.FinishAsync(
            guard,
            (work, _) =>
            {
                _asked.Add(string.Join("|", work));
                open = _asked.Count == 1 ? ["Lager", "Prod"] : ["Prod"]; // one more; then only less than was named
                return commit;
            },
            () => false, () => false, _time));

        Assert.Equal(["Kasse|Lager", "Lager|Prod"], _asked);
        Assert.Equal(commit ? 1 : 0, committed);
    }

    /// <summary>Code review R14, N1: the lines only count; another change behind the same number is named again too.</summary>
    [Fact]
    public async Task Another_change_behind_the_same_line_is_named_again()
    {
        var rounds = 0;
        var guard = Guard(() => Task.FromResult(true));
        guard.WatchWork = () => () => ++rounds == 1;

        Assert.True(await FinishAsync(guard, answer: true));
        Assert.Equal(["Kasse|Lager", "Kasse|Lager again"], _asked); // the same text otherwise: it says why
    }

    /// <summary>Code review R14, 7: the time was up and the commit back before anyone looked – the window stayed open with an error in the log.</summary>
    [Fact]
    public async Task A_commit_that_ends_just_at_the_limit_counts()
    {
        using var ui = new UiThread();
        var commit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? finishing = null;
        await ui.RunAsync(() =>
        {
            finishing = FinishAsync(Guard(() => commit.Task), answer: true);
            // From another thread: what waits for the limit is posted to this one, which is still busy here.
            Assert.True(Task.Run(() => _time.Advance(NativeExit.AnswerLimit)).Wait(Wait.Limit));
            commit.SetResult(true);
            return Task.CompletedTask;
        });

        Assert.True(await finishing!.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("silent", _asked);
    }

    /// <summary>A11: not over the wire, which may be silent – closing the sessions rolls back.</summary>
    [Fact]
    public async Task Closing_without_a_commit_calls_nothing()
    {
        Assert.True(await FinishAsync(Guard(() => throw new InvalidOperationException("called")), answer: false));
    }

    /// <summary>A11, decision of the user: a commit that never returned kept the app from closing for good.</summary>
    [Fact]
    public async Task A_commit_that_does_not_return_can_be_given_up()
    {
        var silent = 0;
        var finishing = FinishAsync(Guard(() => new TaskCompletionSource<bool>().Task), answer: true, giveUp: () => ++silent == 2);

        await Wait.UntilAsync(() => _time.Timers == 1, "waiting for the commit");
        _time.Advance(NativeExit.AnswerLimit);
        await Wait.UntilAsync(() => _time.Timers == 2, "waiting on, as the user chose");
        Assert.Equal(1, silent);
        _time.Advance(NativeExit.AnswerLimit);

        Assert.True(await finishing.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken));
        Assert.Equal(2, silent);
    }
}
