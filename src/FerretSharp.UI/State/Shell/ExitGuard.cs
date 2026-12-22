namespace FerretSharp.UI.State;

/// <summary>What the host does as its main window is about to close (<see cref="ExitGuard.Decide"/>).</summary>
public enum CloseAnswer
{
    /// <summary>Close now.</summary>
    Close,

    /// <summary>Stay open; the shell asks and closes the window once nothing speaks against it.</summary>
    Ask,

    /// <summary>Stay open; no page can ask, so the host does (<see cref="NativeExit"/>).</summary>
    AskNatively,
}

/// <summary>
/// Lets the shell veto closing the window while there are uncommitted changes (v2). The host asks <see cref="Decide"/> when
/// the window is about to close; with <see cref="CloseAnswer.Ask"/> it cancels the close and calls <see cref="RequestExit"/>, the
/// shell asks the user and raises <see cref="ExitApproved"/> once it may close.
/// The app can close itself the same way (<see cref="RequestClose"/>, the restart into an update, WP-32).
/// </summary>
public sealed class ExitGuard
{
    private readonly Lock _lock = new();
    private Action? _onExit;

    /// <summary>
    /// The shell that can ask now; null while its page loads anew. What it set below stays until the next one replaces it: the
    /// open work is the app's, not the page's – without an answer the window closed unasked meanwhile (review 3.83.0 windows, A9).
    /// </summary>
    public object? Shell { get; set; }

    /// <summary>Set by the shell: true if nothing is left to decide. Null before the first shell: nothing can be open.</summary>
    public Func<bool>? CanExit { get; set; }

    /// <summary>Set by the shell: asks about what is open and approves the exit (<see cref="ApproveExit"/>), at once if nothing is.</summary>
    public Action? RequestExit { get; set; }

    /// <summary>
    /// Set by the shell: commits every workspace with uncommitted work without asking; true if nothing is left. For the
    /// host's own question when the page cannot ask (review 3.70.0, A2).
    /// </summary>
    public Func<Task<bool>>? CommitAll { get; set; }

    /// <summary>Set by the shell: what is open, one line each – for the host's own question and for a session Windows ends.</summary>
    public Func<IReadOnlyList<string>>? OpenWork { get; set; }

    /// <summary>
    /// Set by the shell: remembers the open work as it is named; what it returns says whether other or more has come up since. The
    /// lines only count – one change taken back and another one made read the same (second pass of the code review R14, N1).
    /// </summary>
    public Func<Func<bool>>? WatchWork { get; set; }

    /// <summary>Windows ends the session and nothing is open: the windows close without a question (WPF ignores their "no" then).</summary>
    public bool SessionEnds { get; set; }

    /// <param name="pageDead">The main window's page has crashed.</param>
    /// <param name="approved">The question was answered: it may close.</param>
    public CloseAnswer Decide(bool pageDead, bool approved)
    {
        if (approved || SessionEnds || CanExit is not { } canExit)
        {
            return CloseAnswer.Close;
        }

        if (pageDead || Shell is null)
        {
            return canExit() ? CloseAnswer.Close : CloseAnswer.AskNatively;
        }

        // Also with nothing open: only the page knows whether a value is being typed in a cell (review 3.83.0 windows, A7).
        return CloseAnswer.Ask;
    }

    /// <summary>Raised by the shell after commit or rollback; the host then closes the window for real.</summary>
    public event Action? ExitApproved;

    /// <summary>Raised by <see cref="RequestClose"/>: the host closes the window as its close button would.</summary>
    public event Action? CloseRequested;

    public void ApproveExit() => ExitApproved?.Invoke();

    /// <summary>
    /// Closes the app with the same question as the window's close button. <paramref name="onExit"/> runs once the app
    /// really ends from this request; if the user cancels the question and closes later themselves, it does not.
    /// </summary>
    public void RequestClose(Action onExit)
    {
        ArgumentNullException.ThrowIfNull(onExit);
        lock (_lock)
        {
            _onExit = onExit;
        }

        CloseRequested?.Invoke();
    }

    /// <summary>Host: the user closes the window (not <see cref="RequestClose"/>) – what a cancelled request left behind is dropped.</summary>
    public void UserClosing()
    {
        lock (_lock)
        {
            _onExit = null;
        }
    }

    /// <summary>The main window closes for real: the app ends (the other windows close without asking).</summary>
    public bool IsExiting { get; private set; }

    /// <summary>Host: the window closes for real; runs what <see cref="RequestClose"/> asked for.</summary>
    public void Exiting()
    {
        IsExiting = true;
        Action? onExit;
        lock (_lock)
        {
            (onExit, _onExit) = (_onExit, null);
        }

        onExit?.Invoke();
    }
}
