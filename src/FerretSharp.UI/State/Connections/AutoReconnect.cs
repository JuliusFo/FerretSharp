using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

public enum ReconnectPhase
{
    /// <summary>
    /// A write, commit or export still holds a session of the connection, a value is being typed, or a workspace could not be saved: it
    /// starts once that has ended.
    /// </summary>
    Holding,

    Connecting,

    /// <summary>The last attempt failed while the network or the database was away; the next one starts at <see cref="ReconnectRun.NextAt"/>.</summary>
    Waiting,
}

/// <summary>A lost connection being connected again by itself (<see cref="AutoReconnect"/>).</summary>
public sealed class ReconnectRun
{
    internal ReconnectRun(DateTimeOffset lostAt, IReadOnlyList<string> unlocked) => (Since, DueBy, Unlocked) = (lostAt, lostAt, unlocked);

    /// <summary>From when on <see cref="ReconnectPolicy.GiveUpAfter"/> counts: the loss, or the computer waking up since.</summary>
    internal DateTimeOffset Since { get; set; }

    /// <summary>Attempts since <see cref="Since"/>: the pauses grow with them.</summary>
    internal int Tries { get; set; }

    /// <summary>When it should go on at the latest: long past it, the computer slept (<see cref="AutoReconnect.SleptAfter"/>).</summary>
    internal DateTimeOffset DueBy { get; set; }

    public ReconnectPhase Phase { get; internal set; }

    /// <summary>While <see cref="ReconnectPhase.Holding"/>: it waits for a value being typed in a cell, which only the user can finish.</summary>
    public bool WaitsForTyping { get; internal set; }

    /// <summary>
    /// While <see cref="ReconnectPhase.Holding"/>: a workspace could not be saved, and it tries again each time it looks (review 3.84.0
    /// saved-state, GS2). Its state survives connecting again, but not an end of the app meanwhile.
    /// </summary>
    public bool WaitsForSaving { get; internal set; }

    /// <summary>Attempts started so far.</summary>
    public int Attempts { get; internal set; }

    /// <summary>While <see cref="ReconnectPhase.Waiting"/>: when the next attempt starts.</summary>
    public DateTimeOffset? NextAt { get; internal set; }

    /// <summary>Workspaces that were unlocked for writing: connected again, they are locked (ADR 0008) – the notice says so.</summary>
    internal IReadOnlyList<string> Unlocked { get; }

    internal ITimer? Timer { get; set; }

    /// <summary>Its attempt was started by the shell of a page gone since (<see cref="AutoReconnect.TakeOver"/>).</summary>
    internal bool TakenOver { get; set; }
}

/// <summary>
/// Connects a lost connection again by itself, if switched on (<see cref="AppSettings.AutoReconnect"/>, decision of the user
/// 2026-10-21): only when none of its workspaces had uncommitted work, a table draft or a typed value – that loss is for the user to see, so the banner
/// stays as before –, where the user is (no switch, no jump), and while the network or the database is away again with
/// pauses (<see cref="ReconnectPolicy"/>). A connection in the background is connected again as well. Runs on the UI thread:
/// <paramref name="post"/> brings the timers' calls there (the shell's <c>Run</c>).
/// </summary>
/// <param name="reconnect">One attempt, ending when connecting has ended (<see cref="WorkspaceLifecycle.ReconnectByItselfAsync"/>).</param>
/// <param name="typing">
/// Whether a value is being typed in a page showing the connection (<see cref="WorkspaceLifecycle.IsTypingInAsync"/>): the first attempt
/// builds the tabs anew, so it waits (review 3.83.0 windows, A7). None: never.
/// </param>
public sealed class AutoReconnect(
    ShellState shell,
    ConnectionHub hub,
    WorkspaceEditing editing,
    AppSettingsService settings,
    Func<ConnectionScope, Task> reconnect,
    Action<Func<Task>> post,
    ILogger<AutoReconnect> logger,
    TimeProvider? time = null,
    Func<ConnectionScope, Task<bool>>? typing = null) : IDisposable
{
    /// <summary>While a write, commit or export holds a session, how often it looks again.</summary>
    public static readonly TimeSpan HoldRecheck = TimeSpan.FromSeconds(2);

    /// <summary>So much later than planned means that the computer slept; a timer is never that late otherwise.</summary>
    public static readonly TimeSpan SleptAfter = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Longer than opening takes: it gives up after 43 s, as does the login of another connection it may wait for. Reading a large schema without a
    /// cache can take longer; if the network goes then, it counts as sleep, too, which only means some more attempts.
    /// </summary>
    private static readonly TimeSpan LongestAttempt = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<ConnectionScope, ReconnectRun> _runs = [];

    public ReconnectRun? RunOf(ConnectionScope scope) => _runs.GetValueOrDefault(scope);

    /// <summary>
    /// The connection is lost and stays so although reconnecting by itself is on: uncommitted work was lost with it (the
    /// banner says why it did not reconnect).
    /// </summary>
    public bool KeptForWork(ConnectionScope scope) =>
        settings.Current.AutoReconnect && scope.Lost is not null && !_runs.ContainsKey(scope) && HasWork(scope);

    /// <summary>Something about the connection changed (the shell calls it for every open connection): a loss starts a run.</summary>
    public void Check(ConnectionScope scope)
    {
        if (!hub.Open.Contains(scope))
        {
            Stop(scope);
            return;
        }

        if (_runs.TryGetValue(scope, out var running))
        {
            if (running is { Phase: ReconnectPhase.Holding } && scope.Lost is null)
            {
                Stop(scope); // "Reconnect" in the banner meanwhile
            }
            else if (running is { Phase: ReconnectPhase.Connecting, TakenOver: true } && scope.Active.Status is not ConnectionStatus.Connecting)
            {
                running.TakenOver = false;
                Attempted(scope, running); // the attempt began before the page was loaded anew; who started it is gone
            }

            return;
        }

        if (!settings.Current.AutoReconnect || scope.Lost is not { } lost || !scope.Active.IsConnected || HasWork(scope))
        {
            return;
        }

        var unlocked = scope.Workspaces.Open.Where(w => scope.Workspaces.IsUnlocked(w.Id)).Select(w => w.Name).ToList();
        var run = new ReconnectRun(_time.GetUtcNow(), unlocked);
        _runs[scope] = run;
        logger.LogInformation("{Connection}: lost ({Error}), reconnecting by itself", NameOf(scope), lost.LogText(MasksValues(scope)));
        post(() => AttemptAsync(scope, run));
    }

    /// <summary>"Try now" while waiting for the next attempt.</summary>
    public void TryNow(ConnectionScope scope)
    {
        if (RunOf(scope) is { Phase: ReconnectPhase.Waiting } run)
        {
            run.Timer?.Dispose();
            post(() => AttemptAsync(scope, run));
        }
    }

    /// <summary>No more attempts ("Stop", or the connection was closed); a failed connection stays failed.</summary>
    public void Stop(ConnectionScope scope)
    {
        if (_runs.Remove(scope, out var run))
        {
            run.Timer?.Dispose();
            shell.NotifyChanged();
        }
    }

    private async Task AttemptAsync(ConnectionScope scope, ReconnectRun run)
    {
        if (!IsCurrent(scope, run) || run.Phase == ReconnectPhase.Connecting)
        {
            return; // "Try now" just as the pause ran: one attempt is enough
        }

        StartAnewAfterSleep(scope, run);

        // Before the first attempt the loss is still there; later ones follow a failed attempt. Anything else means the user
        // connected, reconnected or disconnected meanwhile – or switched it off. A failure must still be one of the network: the
        // user may have connected by hand during the pause and been refused (review 3.83.0, A10 – one more login for the account).
        var expected = run.Attempts == 0
            ? scope.Lost is not null && scope.Active.IsConnected
            : scope.Active.Status == ConnectionStatus.Failed && ReconnectPolicy.IsWorthRetrying(scope.Active.Error);
        if (!expected || !settings.Current.AutoReconnect)
        {
            Stop(scope);
            return;
        }

        // Both waits come before the checks below, so nothing changes between them and the attempt, and typing last: a value typed
        // while the files were waited for was dropped (code review 2).
        if (run.Attempts == 0 && scope.Workspaces.Unsaved.Count > 0)
        {
            await scope.Workspaces.SaveWithinAsync(HoldRecheck);
        }

        var isTyping = run.Attempts == 0 && typing is not null && await typing(scope);
        if (!IsCurrent(scope, run) || run.Phase == ReconnectPhase.Connecting)
        {
            return;
        }

        if (run.Attempts == 0 && scope.Lost is null)
        {
            Stop(scope); // "Reconnect" in the banner meanwhile
            return;
        }

        if (HasWork(scope))
        {
            // Typed while an export held the session or between attempts (R11 A14): reconnecting would drop it unasked. The
            // banner says why it stays lost (KeptForWork).
            logger.LogInformation("{Connection}: uncommitted work since the loss, not reconnecting by itself", NameOf(scope));
            Stop(scope);
            return;
        }

        var unsaved = scope.Workspaces.Unsaved.Count > 0;
        if (run.Attempts == 0 && (isTyping || unsaved || Busy(scope)))
        {
            // Rendered only on the way in: every recheck rendered the whole shell, every 2 s for as long as an export ran
            // (review 3.54.0, A17).
            var waitsForTyping = isTyping && !Busy(scope);
            var waitsForSaving = unsaved && !isTyping && !Busy(scope);
            var entering = run.Phase != ReconnectPhase.Holding || run.WaitsForTyping != waitsForTyping || run.WaitsForSaving != waitsForSaving;
            (run.Phase, run.WaitsForTyping, run.WaitsForSaving) = (ReconnectPhase.Holding, waitsForTyping, waitsForSaving);
            Schedule(scope, run, HoldRecheck);
            if (entering)
            {
                shell.NotifyChanged();
            }

            return;
        }

        run.Phase = ReconnectPhase.Connecting;
        run.NextAt = null;
        run.Attempts++;
        run.Tries++;
        run.DueBy = _time.GetUtcNow() + LongestAttempt;
        shell.NotifyChanged();
        logger.LogInformation("{Connection}: reconnect attempt {Attempt}", NameOf(scope), run.Attempts);
        await reconnect(scope);
        if (IsCurrent(scope, run))
        {
            Attempted(scope, run);
        }
    }

    /// <summary>
    /// The time asleep does not count (deep review 3.86.0 connection-sessions, A15; decision of the user, 2026-12-29): in the morning there was one
    /// attempt, often before the VPN was up. Told by the clock and not by the event of waking up, which can come after the first attempt has
    /// failed.
    /// </summary>
    private void StartAnewAfterSleep(ConnectionScope scope, ReconnectRun run)
    {
        var now = _time.GetUtcNow();
        if (now - run.DueBy < SleptAfter)
        {
            return;
        }

        logger.LogInformation("{Connection}: much later than planned, the computer probably slept; reconnecting for another {Minutes} min", NameOf(scope), (int)ReconnectPolicy.GiveUpAfter.TotalMinutes);
        (run.Since, run.Tries, run.DueBy) = (now, 0, now);
    }

    /// <summary>What comes after an attempt has ended: connected, another one after a pause, or no more.</summary>
    private void Attempted(ConnectionScope scope, ReconnectRun run)
    {
        StartAnewAfterSleep(scope, run);
        var now = _time.GetUtcNow();
        if (scope.Active is { Status: ConnectionStatus.Failed, Error: { } failed })
        {
            logger.LogInformation("{Connection}: attempt {Attempt} failed: {Error}", NameOf(scope), run.Attempts, failed.ToException().LogText(MasksValues(scope)));
        }

        if (scope.Active.IsConnected)
        {
            _runs.Remove(scope);
            logger.LogInformation("{Connection}: connected again after {Attempts} attempt(s)", NameOf(scope), run.Attempts);
            shell.Notify(
                TextFormat.Format(ShellText.AutoReconnect_Done, NameOf(scope)),
                run.Unlocked.Count > 0 ? [TextFormat.Format(ShellText.AutoReconnect_LockedAgain, string.Join(", ", run.Unlocked))] : null, on: new(scope.Id));
            return;
        }

        var error = scope.Active.Error;
        if (scope.Active.Status == ConnectionStatus.Failed && ReconnectPolicy.IsWorthRetrying(error)
            && ReconnectPolicy.PauseAfter(run.Tries, now - run.Since) is { } pause)
        {
            run.Phase = ReconnectPhase.Waiting;
            run.NextAt = now + pause;
            Schedule(scope, run, pause);
            shell.NotifyChanged();
            return;
        }

        // Refused (password, account), given up after a while, or cancelled: what the connection shows stays as it is.
        _runs.Remove(scope);
        if (scope.Active.Status == ConnectionStatus.Failed)
        {
            logger.LogWarning("{Connection}: not reconnected after {Attempts} attempt(s): {Error}", NameOf(scope), run.Attempts, error?.ToException().LogText(MasksValues(scope)));
            shell.Work.NotedFailures.Report(scope.Id, error, _ => { }); // this notice says it: no "connection failed" beside it
            var why = error?.ToException();
            shell.Notify(TextFormat.Format(ShellText.AutoReconnect_GaveUp, NameOf(scope)), why is null ? null : [why.Display], level: NoticeLevel.Error, on: new(scope.Id), error: why);
        }
        else
        {
            shell.NotifyChanged();
        }
    }

    private void Schedule(ConnectionScope scope, ReconnectRun run, TimeSpan after)
    {
        run.Timer?.Dispose();
        run.DueBy = _time.GetUtcNow() + after;
        run.Timer = _time.CreateTimer(_ => post(() => AttemptAsync(scope, run)), null, after, Timeout.InfiniteTimeSpan);
    }

    private bool IsCurrent(ConnectionScope scope, ReconnectRun run) =>
        _runs.TryGetValue(scope, out var current) && current == run && hub.Open.Contains(scope);

    private IEnumerable<WorkspaceTabs> WorkspacesOf(ConnectionScope scope) => shell.AllWorkspaces.Where(w => w.ConnectionId == scope.Id);

    private bool HasWork(ConnectionScope scope) => WorkspacesOf(scope).Any(w => editing.SummaryOf(w).HasWork || LostWork.DraftsIn(shell, w).Count > 0);

    /// <summary>Reconnecting closes every session of the connection: a write, commit or export on one that still works would end.</summary>
    private bool Busy(ConnectionScope scope) =>
        WorkspacesOf(scope).Any(w => editing.HoldsSession(w.WorkspaceId) || shell.BackgroundReads.ReadingFor(w.WorkspaceId) is not null);

    /// <summary>The log of a Prod connection names only the error's code (R11 A17).</summary>
    private static bool MasksValues(ConnectionScope scope) => scope.Profile?.MasksValues == true;

    private static string? NameOf(ConnectionScope scope) => scope.Profile?.Name;

    /// <summary>
    /// Goes on with the runs of the window's former page, loaded anew after a crash (<see cref="AppWork.ReconnectRuns"/>): they
    /// ended without a word, and the connection stayed failed (review 3.83.0 windows, A26).
    /// </summary>
    internal void TakeOver(IEnumerable<ConnectionScope> scopes)
    {
        foreach (var scope in scopes)
        {
            if (!shell.Work.ReconnectRuns.Remove(scope, out var run) || _runs.ContainsKey(scope))
            {
                continue;
            }

            _runs[scope] = run;
            if (run.Phase == ReconnectPhase.Connecting)
            {
                run.TakenOver = true;
                Check(scope);
            }
            else
            {
                var now = _time.GetUtcNow();
                Schedule(scope, run, run.NextAt is { } next && next > now ? next - now : TimeSpan.Zero);
            }
        }
    }

    public void Dispose()
    {
        foreach (var (scope, run) in _runs)
        {
            run.Timer?.Dispose();
            shell.Work.ReconnectRuns[scope] = run; // taken over if only the page went (TakeOver)
        }

        _runs.Clear();
    }
}
