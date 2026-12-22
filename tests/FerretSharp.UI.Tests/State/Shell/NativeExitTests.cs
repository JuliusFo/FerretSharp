using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Closing with open work while no page can ask (review 3.70.0, A2; review 3.83.0 windows, A9, A11).</summary>
public sealed class NativeExitTests
{
    private readonly CountingTimeProvider _time = new();
    private readonly List<string> _asked = [];

    private Task<bool> FinishAsync(ExitGuard guard, bool? answer, bool anyway = false, Func<bool>? giveUp = null) => NativeExit.FinishAsync(
        guard,
        work => { _asked.Add(string.Join("|", work)); return answer; },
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
