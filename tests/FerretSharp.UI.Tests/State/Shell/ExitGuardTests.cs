using FerretSharp.Core.Connections;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Whether the main window closes, and who asks before (review 3.70.0, A2; review 3.83.0 windows, B2).
/// </summary>
public sealed class ExitGuardTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var controller in _own)
        {
            controller.Dispose();
        }

        await _app.DisposeAsync();
        _folder.Dispose();
    }

    private readonly TestFolder _folder = new();
    private readonly ExitGuard _guard = new();
    private readonly QueuedShellHost _host = new();
    private readonly List<ShellController> _own = [];

    /// <summary>A shell with a guard of its own, as Shell.razor builds one.</summary>
    private ShellController Guarded(ShellWindow window)
    {
        var controller = new ShellController(
            new ShellState(_app.Shell.Work), _app.Hub, window, _app.Connections, _app.Settings, _app.History,
            new ConditionHistoryStore(_folder.Combine("conditions")), new RecentObjectStore(_folder.Combine("recent")), _host,
            NullLoggerFactory.Instance, _app.Time, exitGuard: _guard);
        controller.Start();
        _own.Add(controller);
        return controller;
    }

    private void RequestExit()
    {
        _guard.RequestExit!();
        _host.Pump();
    }

    /// <summary>What the main window does as it is about to close.</summary>
    [Theory]
    [InlineData(false, false, true, CloseAnswer.Ask)] // also with nothing open: a value may be being typed (A7)
    [InlineData(false, false, false, CloseAnswer.Ask)]
    [InlineData(false, true, false, CloseAnswer.Close)] // answered
    [InlineData(true, false, true, CloseAnswer.Close)]
    [InlineData(true, false, false, CloseAnswer.AskNatively)]
    public void The_shell_is_asked_a_crashed_page_is_not(bool pageDead, bool approved, bool canExit, CloseAnswer expected)
    {
        (_guard.Shell, _guard.CanExit) = (this, () => canExit);

        Assert.Equal(expected, _guard.Decide(pageDead, approved));
        _guard.SessionEnds = true;
        Assert.Equal(CloseAnswer.Close, _guard.Decide(pageDead, approved)); // Windows ends the session, nothing was open: WPF waits for no answer
    }

    [Fact]
    public void Before_the_first_shell_the_window_just_closes() => Assert.Equal(CloseAnswer.Close, _guard.Decide(pageDead: false, approved: false));

    /// <summary>A9: while the page loaded anew, "may close" was the answer of nobody.</summary>
    [Fact]
    public async Task Between_the_old_page_and_the_new_one_the_app_does_not_close_unasked()
    {
        var main = Guarded(_app.Hub.MainWindow);
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        await _app.WriteAsync(scope);
        Assert.False(_guard.CanExit!());

        main.Dispose(); // the page loads anew; the new shell starts once the old one is gone

        Assert.Equal(CloseAnswer.AskNatively, _guard.Decide(pageDead: false, approved: false));
        Assert.Contains("Test", Assert.Single(_guard.OpenWork!()));
    }

    /// <summary>A9: as the window's controller and typing.</summary>
    [Fact]
    public async Task The_old_main_shell_ending_after_the_new_one_started_leaves_the_exit_guard_to_the_new_one()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));
        var old = Guarded(_app.Window);
        var anew = Guarded(_app.Window);

        old.Dispose();

        Assert.Same(anew, _guard.Shell);
    }

    /// <summary>A17: "Restart now" in another window seemed to do nothing.</summary>
    [Fact]
    public async Task The_question_before_quitting_brings_its_window_forward()
    {
        var other = _app.OpenWindow();
        var test = await _app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        var main = Guarded(_app.Hub.MainWindow);
        _host.Pump();
        ShellWindow? focused = null;
        _app.Hub.FocusRequested += w => focused = w;

        RequestExit();

        Assert.NotNull(main.Lifecycle.PendingLeave);
        Assert.Same(_app.Hub.MainWindow, focused);
    }

    /// <summary>Review 3.83.0 windows, C1.</summary>
    [Fact]
    public async Task The_exit_guard_asks_the_main_windows_shell_also_after_another_window_opened_and_closed()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var main = Guarded(_app.Window);
        Assert.True(_guard.CanExit!());
        _app.AddPendingWork(scope);
        var approved = 0;
        _guard.ExitApproved += () => approved++;

        var other = Guarded(_app.Hub.OpenWindow());
        RequestExit();
        Assert.NotNull(main.Lifecycle.PendingLeave);
        Assert.Null(other.Lifecycle.PendingLeave);
        main.Lifecycle.CancelLeave();

        other.Dispose();

        Assert.NotNull(_guard.CanExit);
        Assert.False(_guard.CanExit!());
        RequestExit();
        Assert.Equal(0, approved);
        await main.Lifecycle.LeaveAsync(commit: false);
        Assert.Equal(1, approved);
    }

    /// <summary>Review 3.83.0 windows, C1, C2: a commit that fails, and work nobody can commit, are not reported as done.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Committing_all_without_a_page_says_when_something_is_left(bool lost)
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        await _app.OpenAsync(TestApp.Profile("Dev")); // shown
        Guarded(_app.Window);
        _host.Pump();
        if (lost)
        {
            test.Active.ReportLost(TestApp.LostError());
        }
        else
        {
            _app.OnCommit = () => throw new DatabaseException("deadlock", "ORA-00060");
        }

        var isNew = _guard.WatchWork!();
        Assert.False(isNew());
        Assert.False(await _guard.CommitAll!());
        Assert.Single(_app.Editing.WithWork());
        _app.AddPendingWork(test);
        Assert.True(isNew()); // the native question asks again (N1)
    }

    /// <summary>Code review R14, 3: another window writes on while one commit takes its time – that is not committed with it.</summary>
    [Fact]
    public async Task Committing_all_leaves_what_came_up_meanwhile()
    {
        var a = await _app.OpenAsync(TestApp.Profile("A"));
        _app.AddPendingWork(a);
        var b = await _app.OpenAsync(TestApp.Profile("B"));
        _app.AddPendingWork(b);
        var commits = 0;
        _app.OnCommit = () =>
        {
            if (++commits == 1)
            {
                _app.AddPendingWork(b);
            }

            return Task.CompletedTask;
        };

        Assert.False(await _app.Lifecycle.CommitAllAsync());

        Assert.Equal((1, 2), (commits, _app.Editing.SummaryOf(_app.WorkspaceOf(b)).Pending));
    }

    /// <summary>
    /// A17: a second start brings the main window forward, not whichever is in front; so does a link. Without any page (code
    /// review R14, 4): it has crashed or is loading.
    /// </summary>
    [Theory]
    [InlineData(LinkInbox.ShowWindow)]
    [InlineData("ferretsharp://open?v=1&s=APP&t=A")]
    public void A_second_start_brings_the_main_window_forward(string message)
    {
        var inbox = new LinkInbox();
        _app.Hub.OpenWindow();
        ShellWindow? forward = null;
        _app.Hub.FocusRequested += w => forward = w;
        inbox.BringForward(_app.Hub, call => call());

        inbox.Post(message);

        Assert.Same(_app.Hub.MainWindow, forward);
    }

    /// <summary>A16: the native question names connection, production and counts.</summary>
    [Fact]
    public async Task Open_work_is_described_with_its_connection()
    {
        var prod = await _app.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        await _app.Lifecycle.UnlockAsync(prod.Workspaces.Active!.Id);
        await _app.WriteAsync(prod);
        _app.Shell.BackgroundReads.Start("KUNDEN.xlsx", null, workspaceId: null);
        _app.SchemaRunRunning = true;

        var lines = _app.Lifecycle.DescribeOpenWork();

        Assert.Equal(3, lines.Count);
        Assert.StartsWith("Kasse › Workspace 1 [", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("]: 1 Statement ausgeführt", lines[0], StringComparison.Ordinal);
        Assert.Contains("KUNDEN.xlsx", lines[1], StringComparison.Ordinal);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Fact]
    public void The_exit_guard_says_that_the_app_ends()
    {
        Assert.False(_guard.IsExiting);
        _guard.Exiting();
        Assert.True(_guard.IsExiting); // the other windows close without asking then
    }
}
