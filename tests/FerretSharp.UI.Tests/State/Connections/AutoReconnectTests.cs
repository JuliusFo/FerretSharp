using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Reconnecting by itself (decision of the user 2026-10-21): only without uncommitted work, where the user is, with pauses
/// while the network is away, never again after a refused login.
/// </summary>
public sealed class AutoReconnectTests : IAsyncDisposable
{
    private readonly TestApp _app = new();
    private readonly AutoReconnect _reconnect;
    private readonly Lock _lock = new();
    private readonly List<Task> _posted = [];

    public AutoReconnectTests() =>
        _reconnect = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, _app.Lifecycle.ReconnectByItselfAsync, Post,
            NullLogger<AutoReconnect>.Instance, _app.Time);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What the shell's <c>Run</c> does, without a dispatcher: starts the work, the test waits for it (<see cref="SettleAsync"/>).</summary>
    private void Post(Func<Task> work)
    {
        var task = work();
        lock (_lock)
        {
            _posted.Add(task);
        }
    }

    /// <summary>Waits for everything posted, also what that posted in turn.</summary>
    private async Task SettleAsync()
    {
        while (true)
        {
            Task[] tasks;
            lock (_lock)
            {
                tasks = [.. _posted];
                _posted.Clear();
            }

            if (tasks.Length == 0)
            {
                return;
            }

            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
    }

    private Task SwitchOnAsync() => _app.Settings.UpdateAsync(s => s with { AutoReconnect = true }, Ct);

    private async Task LoseAsync(ConnectionScope scope)
    {
        Assert.True(scope.Active.ReportLost(TestApp.LostError()));
        _reconnect.Check(scope); // the shell does on the connection's Changed
        await SettleAsync();
    }

    private async Task AdvanceAsync(TimeSpan by)
    {
        _app.Time.Advance(by);
        await SettleAsync();
    }

    private static DatabaseException NoListener() => new("TNS:no listener", "ORA-12541");

    [Fact]
    public async Task A_lost_connection_in_the_background_is_connected_again_where_the_user_is()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));
        _app.Shell.ShowSettings();

        await LoseAsync(test);

        Assert.True(test.Active.IsConnected);
        Assert.Null(test.Lost);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Same(dev, _app.Window.Current); // no switch …
        Assert.Equal(ShellPage.Settings, _app.Shell.Page); // … and no jump to the explorer
        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_Done, "Test"), _app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task Uncommitted_work_keeps_the_banner()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.AddPendingWork(test);
        var attempts = _app.OpenAttempts;

        await LoseAsync(test);

        Assert.NotNull(test.Lost);
        Assert.Null(_reconnect.RunOf(test));
        Assert.True(_reconnect.KeptForWork(test));
        Assert.Equal(attempts, _app.OpenAttempts);
    }

    /// <summary>Review 3.84.0 saved-state, GS2: it waits while a workspace cannot be saved, and tries to save it each time it looks.</summary>
    [Fact]
    public async Task An_unsaved_workspace_is_waited_for()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        _app.Shell.OpenSql("SELECT 1 FROM dual");
        _app.Shell.MarkDirty();
        await test.Workspaces.FlushAsync();

        await LoseAsync(test);

        Assert.NotNull(test.Lost);
        Assert.True(_reconnect.RunOf(test) is { Phase: ReconnectPhase.Holding, WaitsForSaving: true });
        _app.WorkspaceStore.FailSaves = null;
        await AdvanceAsync(AutoReconnect.HoldRecheck);

        Assert.Null(test.Lost);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Single(_app.WorkspaceStore.Saved[test.Workspaces.Active!.Id].Tabs);
    }

    /// <summary>Code review of R28, 2: a value typed while the workspace was being saved went with the tabs built anew.</summary>
    [Fact]
    public async Task A_value_typed_while_the_workspace_is_saved_is_waited_for()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.WorkspaceStore.FailSaves = new IOException("Datenträger voll");
        _app.Shell.OpenSql("SELECT 1 FROM dual");
        _app.Shell.MarkDirty();
        await test.Workspaces.FlushAsync();
        _app.WorkspaceStore.FailSaves = null;
        var typing = false;
        _app.WorkspaceStore.OnSave = _ =>
        {
            typing = true;
            return Task.CompletedTask;
        };
        using var reconnect = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, _app.Lifecycle.ReconnectByItselfAsync, Post,
            NullLogger<AutoReconnect>.Instance, _app.Time, _ => Task.FromResult(typing));
        Assert.True(test.Active.ReportLost(TestApp.LostError()));

        reconnect.Check(test);
        await SettleAsync();

        Assert.NotNull(test.Lost);
        Assert.True(reconnect.RunOf(test) is { Phase: ReconnectPhase.Holding, WaitsForTyping: true });
    }

    [Fact]
    public async Task Switched_off_nothing_happens()
    {
        var test = await _app.OpenAsync(TestApp.Profile("Test"));

        await LoseAsync(test);

        Assert.NotNull(test.Lost);
        Assert.Null(_reconnect.RunOf(test));
        Assert.False(_reconnect.KeptForWork(test));
    }

    [Fact]
    public async Task While_the_network_is_away_it_tries_again_after_a_pause()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;

        await LoseAsync(test);

        var run = _reconnect.RunOf(test);
        Assert.Equal(ReconnectPhase.Waiting, run?.Phase);
        Assert.Equal(1, run!.Attempts);
        Assert.Equal(_app.Time.GetUtcNow() + ReconnectPolicy.Pauses[0], run.NextAt);
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status);

        _app.FailOpen = null;
        await AdvanceAsync(ReconnectPolicy.Pauses[0] - TimeSpan.FromSeconds(1));
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status);

        await AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.True(test.Active.IsConnected);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_Done, "Test"), _app.Shell.Notice?.Text);
    }

    [Fact]
    public async Task Gives_up_ten_minutes_after_the_loss()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        var before = _app.OpenAttempts;

        await LoseAsync(test);
        while (_reconnect.RunOf(test) is { Phase: ReconnectPhase.Waiting, NextAt: { } next })
        {
            await AdvanceAsync(next - _app.Time.GetUtcNow());
        }

        // At 0, 5, 20 and 50 s, then every minute up to 9:50.
        Assert.Equal(13, _app.OpenAttempts - before);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status);
        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_GaveUp, "Test"), _app.Shell.Notice?.Text);
    }

    /// <summary>
    /// Deep review 3.86.0 connection-sessions, A15 (decision of the user, 2026-12-29): the time asleep does not count. In the morning there was one
    /// attempt, often before the VPN was up. Asleep between two attempts or during one, the ten minutes and the short pauses begin anew.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_the_computer_slept_the_ten_minutes_begin_anew(bool duringAnAttempt)
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);
        await AdvanceAsync(ReconnectPolicy.Pauses[0]);
        await AdvanceAsync(ReconnectPolicy.Pauses[1]);
        void Sleep() => _app.Time.AdjustTime(_app.Time.GetUtcNow() + TimeSpan.FromHours(8));
        var before = _app.OpenAttempts;
        if (duringAnAttempt)
        {
            _app.FailOpen = () =>
            {
                _app.FailOpen = NoListener;
                Sleep();
                return NoListener();
            };
        }
        else
        {
            Sleep();
        }

        await AdvanceAsync(ReconnectPolicy.Pauses[2]);

        Assert.Equal(1, _app.OpenAttempts - before);
        Assert.Equal((ReconnectPhase.Waiting, _app.Time.GetUtcNow() + ReconnectPolicy.Pauses[0]), (_reconnect.RunOf(test)!.Phase, _reconnect.RunOf(test)!.NextAt));
        var woke = _app.Time.GetUtcNow();
        while (_reconnect.RunOf(test) is { Phase: ReconnectPhase.Waiting, NextAt: { } next })
        {
            await AdvanceAsync(next - _app.Time.GetUtcNow());
        }

        Assert.InRange(_app.Time.GetUtcNow() - woke, ReconnectPolicy.GiveUpAfter - TimeSpan.FromMinutes(1), ReconnectPolicy.GiveUpAfter);
        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_GaveUp, "Test"), _app.Shell.Notice?.Text);
    }

    /// <summary>Another wrong password counts towards FAILED_LOGIN_ATTEMPTS and can lock the account.</summary>
    [Fact]
    public async Task A_refused_login_is_not_tried_again()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = () => new DatabaseException("invalid username/password; logon denied", ConnectionManager.WrongPasswordCode);
        var before = _app.OpenAttempts;

        await LoseAsync(test);
        await AdvanceAsync(ReconnectPolicy.GiveUpAfter);

        Assert.Equal(1, _app.OpenAttempts - before);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status);
        Assert.Equal(TextFormat.Format(ShellText.AutoReconnect_GaveUp, "Test"), _app.Shell.Notice?.Text);
        Assert.Equal(["ORA-01017: invalid username/password; logon denied"], _app.Shell.Notice!.Warnings);
    }

    /// <summary>Also an export, on the workspace's session or that of a time travel tab: both go with the connection (review 3.83.0 copy-export-restore, C8).</summary>
    [Theory]
    [InlineData("write")]
    [InlineData("export")]
    [InlineData("export of a time travel tab")]
    public async Task Waits_while_a_write_or_an_export_holds_a_session(string what)
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var id = test.Workspaces.Active!.Id;
        var reads = _app.Shell.BackgroundReads;
        var export = what == "write" ? null : reads.Start("KUNDEN.csv", null, workspaceId: id, resetSession: what == "export" ? null : () => { });
        Assert.Equal(what == "write", _app.Lifecycle.CanExit);
        using var running = export is null ? _app.Editing.TryBegin(id, WorkKind.Statement).Run! : (IDisposable)new Ending(() => reads.End(export));
        var before = _app.OpenAttempts;

        await LoseAsync(test);
        Assert.Equal(ReconnectPhase.Holding, _reconnect.RunOf(test)?.Phase);
        var renders = 0;
        _app.Shell.Changed += () => renders++;
        await AdvanceAsync(AutoReconnect.HoldRecheck);
        Assert.Equal(before, _app.OpenAttempts);
        Assert.Equal(0, renders); // review 3.54.0, A17: still holding is no change – the whole shell rendered every 2 s

        running.Dispose();
        await AdvanceAsync(AutoReconnect.HoldRecheck);

        Assert.True(test.Active.IsConnected);
        Assert.Null(_reconnect.RunOf(test));
    }

    private sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>R11 A14: changes typed while a write held the session were dropped by the reconnect after it, unasked.</summary>
    [Fact]
    public async Task Work_typed_while_holding_keeps_the_connection_lost()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var running = _app.Editing.TryBegin(test.Workspaces.Active!.Id, WorkKind.Statement).Run!;
        var before = _app.OpenAttempts;
        await LoseAsync(test);
        Assert.Equal(ReconnectPhase.Holding, _reconnect.RunOf(test)?.Phase);

        _app.AddPendingWork(test);
        running.Dispose();
        await AdvanceAsync(AutoReconnect.HoldRecheck);

        Assert.Equal(before, _app.OpenAttempts);
        Assert.Null(_reconnect.RunOf(test));
        Assert.True(_reconnect.KeptForWork(test));
    }

    [Fact]
    public async Task Reconnecting_by_hand_while_holding_ends_the_run()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        using var running = _app.Editing.TryBegin(test.Workspaces.Active!.Id, WorkKind.Statement).Run!;
        await LoseAsync(test);

        await _app.Lifecycle.ReconnectAsync(test.Profile!);
        _reconnect.Check(test);

        Assert.Null(_reconnect.RunOf(test));
    }

    [Fact]
    public async Task Stop_ends_the_attempts_and_the_connection_stays_failed()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);
        var attempts = _app.OpenAttempts;

        _reconnect.Stop(test);
        await AdvanceAsync(ReconnectPolicy.GiveUpAfter);

        Assert.Equal(attempts, _app.OpenAttempts);
        Assert.Null(_reconnect.RunOf(test));
        Assert.Equal(ConnectionStatus.Failed, test.Active.Status);
    }

    [Fact]
    public async Task Try_now_does_not_wait_for_the_pause()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);

        _app.FailOpen = null;
        _reconnect.TryNow(test);
        await SettleAsync();

        Assert.True(test.Active.IsConnected);
        Assert.Null(_reconnect.RunOf(test));
    }

    [Fact]
    public async Task A_connection_closed_while_waiting_is_not_tried_again()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);
        var attempts = _app.OpenAttempts;

        await _app.Lifecycle.DisconnectAsync(test);
        await AdvanceAsync(ReconnectPolicy.Pauses[0]);

        Assert.Equal(attempts, _app.OpenAttempts);
    }

    /// <summary>ADR 0008: unlocking is never kept – connected again, the workspace is locked, and the notice says so.</summary>
    [Fact]
    public async Task An_unlocked_workspace_is_read_only_again_and_the_notice_says_so()
    {
        await SwitchOnAsync();
        var prod = await _app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var workspace = prod.Workspaces.Active!;
        await _app.Lifecycle.UnlockAsync(workspace.Id);
        Assert.True(prod.Workspaces.IsUnlocked(workspace.Id));

        await LoseAsync(prod);

        Assert.True(prod.Active.IsConnected);
        Assert.False(prod.Workspaces.IsUnlocked(workspace.Id));
        Assert.Equal([TextFormat.Format(ShellText.AutoReconnect_LockedAgain, workspace.Name)], _app.Shell.Notice!.Warnings);
    }

    public async ValueTask DisposeAsync()
    {
        _reconnect.Dispose();
        await _app.DisposeAsync();
    }

    /// <summary>Review 3.83.0, A9: a draft or a typed value goes with the tabs – closing one would have asked.</summary>
    [Fact]
    public async Task A_table_draft_keeps_the_banner()
    {
        await SwitchOnAsync();
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var draft = _app.Shell.OpenNewTable("APP_USER")!;
        draft.Name = "LIEFERANT";
        draft.Designer.Columns[0].Name = "ID";
        draft.Designer.AddColumn().Name = "PLZ";
        Assert.NotNull(CloseTabQuestion.For(draft, false)); // closing the tab would ask

        await LoseAsync(scope);

        Assert.NotNull(scope.Lost);
    }

    /// <summary>
    /// Review 3.83.0, A10: during a pause the user connected by hand and was refused. The timer still logged in once more with the
    /// saved password – one more towards FAILED_LOGIN_ATTEMPTS.
    /// </summary>
    [Fact]
    public async Task A_login_refused_by_hand_during_the_pause_ends_it()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);
        Assert.Equal(ReconnectPhase.Waiting, _reconnect.RunOf(test)?.Phase);

        _app.FailOpen = () => new DatabaseException("invalid credential", "ORA-01017");
        await test.Active.ConnectAsync(test.Profile!, Ct);
        var attempts = _app.OpenAttempts;
        await AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(attempts, _app.OpenAttempts);
        Assert.Null(_reconnect.RunOf(test));
    }

    /// <summary>Review 3.83.0, A20: "Try now" just as the pause ran – the timer's call was on its way – made two attempts.</summary>
    [Fact]
    public async Task Try_now_as_the_pause_ends_makes_one_attempt()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var hold = new TaskCompletionSource();
        var calls = 0;
        var waiting = new List<Func<Task>>();
        var queue = false;
        using var reconnect = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, async scope =>
        {
            if (++calls == 1)
            {
                _app.FailOpen = NoListener;
                await _app.Lifecycle.ReconnectByItselfAsync(scope);
                return;
            }

            await hold.Task;
        }, work =>
        {
            if (queue)
            {
                waiting.Add(work);
            }
            else
            {
                Post(work);
            }
        }, NullLogger<AutoReconnect>.Instance, _app.Time);
        test.Active.ReportLost(TestApp.LostError());
        reconnect.Check(test);
        await SettleAsync();
        Assert.Equal(ReconnectPhase.Waiting, reconnect.RunOf(test)?.Phase);

        queue = true;
        _app.Time.Advance(ReconnectPolicy.Pauses[0]); // the timer's call waits for the UI thread
        reconnect.TryNow(test);
        var both = waiting.Select(w => w()).ToList();
        hold.SetResult();
        await Task.WhenAll(both);

        Assert.Equal(2, both.Count);
        Assert.Equal(2, calls);
    }

    /// <summary>Review 3.83.0, A17: on Prod the log names only the code of the loss.</summary>
    [Fact]
    public async Task On_prod_the_log_names_only_the_code()
    {
        await SwitchOnAsync();
        var prod = await _app.OpenAsync(TestApp.Profile("ERP", ConnectionKind.Prod));
        var log = new ListLogger();
        using var reconnect = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, _app.Lifecycle.ReconnectByItselfAsync, Post,
            new TypedLogger(log), _app.Time);
        prod.Active.ReportLost(new DatabaseException("session of SCOTT@db01 killed", "ORA-00028"));

        reconnect.Check(prod);
        await SettleAsync();

        Assert.Contains(log.Lines, l => l.Contains("ORA-00028", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, l => l.Contains("SCOTT", StringComparison.Ordinal));
    }

    private sealed class TypedLogger(ILogger log) : ILogger<AutoReconnect>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Log(logLevel, eventId, state, exception, formatter);
    }

    /// <summary>Review 3.83.0 windows, A7: the first attempt builds the tabs anew – a value being typed in a cell went with them.</summary>
    [Fact]
    public async Task Waits_while_a_value_is_being_typed()
    {
        await SwitchOnAsync();
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var typing = true;
        _app.Window.Typing = () => Task.FromResult(typing);
        using var reconnect = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, _app.Lifecycle.ReconnectByItselfAsync, Post,
            NullLogger<AutoReconnect>.Instance, _app.Time, _app.Lifecycle.IsTypingInAsync);
        scope.Active.ReportLost(TestApp.LostError());

        reconnect.Check(scope);
        await SettleAsync();
        Assert.Equal((ReconnectPhase.Holding, true), (reconnect.RunOf(scope)?.Phase, reconnect.RunOf(scope)?.WaitsForTyping)); // the banner says what it waits for
        Assert.NotNull(scope.Lost);

        typing = false;
        await AdvanceAsync(AutoReconnect.HoldRecheck);
        Assert.True(scope.Active is { IsConnected: true, Lost: null });
    }

    /// <summary>
    /// Review 3.83.0 windows, A26: the page loaded anew after a crash while the connection waited for its next attempt, or during
    /// one – the run ended without a word, and the connection stayed failed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_run_goes_on_in_the_page_loaded_anew(bool duringTheAttempt)
    {
        await SwitchOnAsync();
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var attempt = new TaskCompletionSource();
        var old = new AutoReconnect(_app.Shell, _app.Hub, _app.Editing, _app.Settings, async s =>
        {
            await _app.Lifecycle.ReconnectByItselfAsync(s);
            await (duringTheAttempt ? attempt.Task : Task.CompletedTask);
        }, Post, NullLogger<AutoReconnect>.Instance, _app.Time);
        _app.FailOpen = NoListener;
        scope.Active.ReportLost(TestApp.LostError());
        old.Check(scope);
        await Wait.UntilAsync(() => scope.Active.Status == ConnectionStatus.Failed && (duringTheAttempt || old.RunOf(scope)?.Phase == ReconnectPhase.Waiting), "the first attempt failed");

        old.Dispose();
        attempt.SetResult();
        await SettleAsync();
        _reconnect.TakeOver([scope]);
        await SettleAsync();

        Assert.Equal((ReconnectPhase.Waiting, 1), (_reconnect.RunOf(scope)?.Phase, _reconnect.RunOf(scope)?.Attempts));
        _app.FailOpen = null;
        await AdvanceAsync(_reconnect.RunOf(scope)!.NextAt!.Value - _app.Time.GetUtcNow());
        Assert.True(scope.Active.IsConnected);
        Assert.Null(_reconnect.RunOf(scope));
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C11.</summary>
    [Fact]
    public async Task Switched_off_during_the_pause_it_tries_no_more()
    {
        await SwitchOnAsync();
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.FailOpen = NoListener;
        await LoseAsync(test);
        await _app.Settings.UpdateAsync(s => s with { AutoReconnect = false }, Ct);
        var attempts = _app.OpenAttempts;
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(attempts, _app.OpenAttempts);
        Assert.Null(_reconnect.RunOf(test));
    }
}
