using System.Windows.Threading;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace FerretSharp.App.Services;

/// <summary>
/// What happens when the WebView's renderer crashes (review 3.70.0, A2, decision of the user): the page is reloaded once –
/// workspaces, tabs with their changes, sessions and transactions live in the app (<see cref="AppWork"/>, <see cref="ConnectionHub"/>), not
/// in the page – and if it crashes again shortly after, a native question offers to restart FerretSharp. Without this the page
/// stayed empty, and with an open transaction the window could not be closed: the shell asked in the dead page. One guard
/// for all windows (WP-112): each window's renderer crashes and reloads on its own, the browser process is shared. What
/// to do is decided in <see cref="CrashedPages{TPage}"/> and <see cref="NativeExit"/>, which have tests.
/// </summary>
public sealed class WebViewCrashGuard(IDialogService dialogs, ExitGuard exitGuard, ILogger<WebViewCrashGuard> logger, TimeProvider? time = null)
{
    /// <summary>More lines of open work than this do not fit a message box.</summary>
    private const int MaxLines = 12;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly CrashedPages<CoreWebView2> _pages = new(time);

    /// <summary>The page of this WebView has crashed and not loaded again: closing asks natively (<see cref="Views.ShellHostWindow"/>).</summary>
    public bool IsPageDead(CoreWebView2? core) => core is not null && _pages.IsDead(core);

    /// <summary>
    /// The browser process has ended: the control throws from now on, and the app swallows those errors instead of opening a
    /// dialog for each (<see cref="DeadWebViewErrors"/>, code review of WP-95). Only a restart brings the WebView back.
    /// </summary>
    public bool BrowserGone => _pages.BrowserGone;

    /// <summary>
    /// A native question is open or changes are being committed before closing: a close meanwhile waits instead of asking
    /// again and closing in the middle (code review of R9, finding 2 and its second pass).
    /// </summary>
    public bool Busy { get; private set; }

    /// <summary>Set by the app: starts FerretSharp again once this one has ended.</summary>
    public Action? StartAgain { get; set; }

    public void Attach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _pages.Opened(core);
        core.ProcessFailed += (_, e) => OnProcessFailed(core, e);
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess)
            {
                _pages.Loaded(core);
            }
        };
    }

    /// <summary>The window of this WebView closed: nothing of it is kept.</summary>
    public void Detach(CoreWebView2 core) => _pages.Closed(core);

    private void OnProcessFailed(CoreWebView2 core, CoreWebView2ProcessFailedEventArgs e)
    {
        logger.LogError("WebView process failed: {Kind}, reason {Reason}, exit code {ExitCode}, {Process}",
            e.ProcessFailedKind, e.Reason, e.ExitCode, e.ProcessDescription);
        var browserGone = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;

        // A renderer that does not answer may come back (code review of R9, finding 1); the GPU and helper processes come
        // back by themselves.
        if (!browserGone && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited)
        {
            return;
        }

        switch (_pages.Crashed(core, browserGone, Busy))
        {
            case CrashStep.Reload:
                // After the event: WebView2 is still reporting.
                Dispatcher.CurrentDispatcher.BeginInvoke(() => Reload(core, "once after a crash"));
                break;
            case CrashStep.Wait:
                logger.LogInformation("The page loads anew once the open question is answered");
                break;
            case CrashStep.AskRestart:
                // After the event: a dialog inside it would run while WebView2 is still reporting.
                Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                {
                    if (dialogs.Ask(CommonText.WebViewCrash_Title, browserGone ? CommonText.WebViewCrash_BrowserGone : CommonText.WebViewCrash_Again))
                    {
                        logger.LogInformation("Restarting after the WebView crashed");
                        exitGuard.RequestClose(StartAgain ?? (() => { }));
                    }
                    else if (!browserGone && _pages.Reloading(core, Busy) == CrashStep.Reload)
                    {
                        Reload(core, "again, as the user chose");
                    }
                });
                break;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> after the event, an exception in the log: a task returned to <c>BeginInvoke</c> is never
    /// observed, the page would stay dead without a word (second pass of the code review of R9).
    /// </summary>
    internal async Task Logged(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Handling the WebView crash failed");
        }
    }

    private void Reload(CoreWebView2 core, string why)
    {
        if (!_pages.IsOpen(core))
        {
            return; // its window closed meanwhile
        }

        logger.LogWarning("Reloading the page {Why}", why);
        try
        {
            core.Reload();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            logger.LogError(ex, "Reloading the page failed");
        }
    }

    /// <summary>
    /// The window closes with open work while no page can ask: asks natively (commit, close without, keep open) and commits
    /// through the shell (<see cref="NativeExit"/>). True if the window may close now.
    /// </summary>
    public async Task<bool> FinishNativelyAsync()
    {
        if (Busy)
        {
            logger.LogInformation("Closing waits: a question is open, or the changes are being committed");
            return false;
        }

        Busy = true;
        try
        {
            return await NativeExit.FinishAsync(
                exitGuard,
                (work, again) => dialogs.AskYesNoCancel(
                    "FerretSharp",
                    (again ? ShellText.Leave_Again + Environment.NewLine + Environment.NewLine : "") + TextFormat.Format(CommonText.NativeExit_Close, ListOf(work))),
                () =>
                {
                    logger.LogWarning("Closing without a page: not everything was committed");
                    return dialogs.Ask("FerretSharp", CommonText.NativeExit_Unfinished);
                },
                () =>
                {
                    logger.LogWarning("Closing without a page: the commit has not returned for {Seconds} s", NativeExit.AnswerLimit.TotalSeconds);
                    return dialogs.Ask("FerretSharp", TextFormat.Format(CommonText.NativeExit_Silent, NativeExit.AnswerLimit.TotalSeconds));
                },
                _time);
        }
        finally
        {
            Busy = false;
            foreach (var core in _pages.TakeWaiting())
            {
                if (_pages.Reloading(core, busy: false) == CrashStep.Reload)
                {
                    Reload(core, "after the question, as it crashed meanwhile");
                }
            }
        }
    }

    private static string ListOf(IReadOnlyList<string> work) => string.Join(
        Environment.NewLine,
        work.Take(MaxLines).Select(line => "• " + line).Concat(work.Count > MaxLines ? [TextFormat.Format(CommonText.NativeExit_More, work.Count - MaxLines)] : Array.Empty<string>()));
}
