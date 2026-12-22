namespace FerretSharp.UI.State;

/// <summary>
/// The app closes with open work while no page can ask – the main window's has crashed or is loading anew (review 3.70.0, A2;
/// review 3.83.0 windows, A9): the host asks natively. Out of the host so it can be tested (B2).
/// </summary>
public static class NativeExit
{
    /// <summary>How long the commit may take before the user can give up the sessions (decision of the user 2026-12-22).</summary>
    public static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(15);

    /// <summary>True if the window may close now.</summary>
    /// <param name="ask">Names the open work, and whether it is asked once more because of other or more work since: true commit all and close, false close without a commit, null keep it open.</param>
    /// <param name="closeAnyway">Not everything could be committed: close all the same?</param>
    /// <param name="giveUp">The database does not answer: give up the sessions and close? No: it goes on waiting.</param>
    public static async Task<bool> FinishAsync(
        ExitGuard guard, Func<IReadOnlyList<string>, bool, bool?> ask, Func<bool> closeAnyway, Func<bool> giveUp, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(closeAnyway);
        ArgumentNullException.ThrowIfNull(giveUp);
        // The box locks only its own window: what comes up in another one meanwhile is named too, before it is dropped or
        // committed (code review R14, 3).
        bool commit;
        IReadOnlyList<string> named, now = guard.OpenWork?.Invoke() ?? [];
        Func<bool>? isNew;
        var again = false;
        do
        {
            named = now;
            isNew = guard.WatchWork?.Invoke();
            if (ask(named, again) is not { } answer)
            {
                return false;
            }

            commit = answer;
            again = true;
            now = guard.OpenWork?.Invoke() ?? [];
        }
        while (now.Except(named).Any() || isNew?.Invoke() == true);

        if (!commit)
        {
            return true; // not over the wire, which may be silent: closing the sessions rolls back (review 3.83.0 windows, A11)
        }

        if (guard.CommitAll is not { } commitAll)
        {
            return closeAnyway();
        }

        // Before, a commit that never returned kept the app from closing for good: every ✕ only waited for it (A11).
        var committing = commitAll();
        while (true)
        {
            // The commit's own state decides, not which came first: ending just at the limit, it counts (code review R14, 7).
            await Task.WhenAny(committing, Task.Delay(AnswerLimit, time));
            if (committing.IsCompleted)
            {
                return await committing || closeAnyway();
            }

            if (giveUp())
            {
                _ = committing.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                return true;
            }
        }
    }
}
