using System.Windows;
using FerretSharp.App.Services;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace FerretSharp.App.Views;

/// <summary>
/// A native window with the shell in its WebView (WP-112): the main window or another one. Each has its own renderer on the
/// shared WebView2 environment, its own <see cref="ShellWindow"/> (handed to the shell as its root parameter) and its own
/// theme and crash handling. Closing the main window ends the app and asks about uncommitted work in every window;
/// closing another window gives its connections back to the main window, without a question.
/// </summary>
public partial class ShellHostWindow : Window
{
    private readonly ShellWindow _window;
    private CoreWebView2? _core;
    private bool _exitApproved;
    private bool _askingToClose;
    private bool _closeApproved;

    public ShellHostWindow(IServiceProvider services, ShellWindow window, ConnectionHub hub, WindowTheme theme, ExitGuard exitGuard,
        WebViewCrashGuard crashes, ILogger<ShellHostWindow> logger)
    {
        _window = window;
        theme.PrepareWebViewBackground();
        InitializeComponent();

        WebView.Services = services;
        WebView.RootComponents[0].Parameters = new Dictionary<string, object?> { [nameof(UI.Shell.WindowId)] = window.Id };
        theme.Attach(this);
        WebView.BlazorWebViewInitialized += (_, e) =>
        {
            theme.AttachWebView(this, e.WebView);
            MinimizedPage.Follow(this, e.WebView);
            _core = e.WebView.CoreWebView2;
            crashes.Attach(_core);
        };
        // Only web links leave the app (release notes, GitHub): BlazorWebView opens every other URL with the system's default
        // handler – a file dropped on the window would be opened or run (review 3.31.0, A39).
        WebView.UrlLoading += (_, e) =>
        {
            if (e.UrlLoadingStrategy == Microsoft.AspNetCore.Components.WebView.UrlLoadingStrategy.OpenExternally
                && e.Url.Scheme != Uri.UriSchemeHttps)
            {
                e.UrlLoadingStrategy = Microsoft.AspNetCore.Components.WebView.UrlLoadingStrategy.CancelLoad;
            }
        };
        Closed += (_, _) =>
        {
            if (_core is { } core)
            {
                crashes.Detach(core);
            }
        };

        if (!window.IsMain)
        {
            // Its connections go back to the main window; nothing ends, so nothing is asked (WP-112, decision of the user) –
            // unless work runs on them or a value typed into a form is not valid: then it stays open and says so, as a move
            // would (review WP-112, decision of the user 2026-12-10). When the app ends, the main window has asked already.
            Closing += (_, e) =>
            {
                if (!_closeApproved && !exitGuard.IsExiting && !exitGuard.SessionEnds && !crashes.IsPageDead(_core) && window.Controller is { } shell)
                {
                    // Its page is asked first whether a value is being typed in a cell (review 2026-12-21, M3); asking is
                    // asynchronous, so this close waits and the window closes again once nothing speaks against it.
                    e.Cancel = true;
                    if (_askingToClose)
                    {
                        return;
                    }

                    _askingToClose = true;
                    _ = crashes.Logged(async () =>
                    {
                        try
                        {
                            // Out of the running Closing first: a shell still starting answers without waiting, and WPF refuses
                            // a Close while the window closes (code review 2026-12-21). Before the question, so that nothing
                            // starts between its answer and the Close.
                            await System.Windows.Threading.Dispatcher.Yield();
                            if (await shell.Lifecycle.CloseRefusedAsync())
                            {
                                logger.LogInformation("Window not closing: a value is typed, work runs on its connections, or a form value is not valid");
                                return;
                            }
                        }
                        finally
                        {
                            _askingToClose = false;
                        }

                        _closeApproved = true;
                        try
                        {
                            Close();
                        }
                        finally
                        {
                            _closeApproved = false; // for this one Close: a window that stayed open asks again
                        }
                    });
                    return;
                }

                logger.LogInformation("Window closing, its connections go back to the main window");
                hub.CloseWindow(window);
            };
            // Its page ends with it: the shell unsubscribes from the app's services and stops (BlazorWebView does not on its
            // own; a page left behind could be loaded again after a crash, review WP-112).
            Closed += (_, _) => _ = crashes.Logged(async () => await WebView.DisposeAsync());
            return;
        }

        // The shell is asked first – open work, a value being typed – and approves the exit (ExitGuard.Decide).
        // Who closes is logged: after a render thread failure (2026-10-21) the log could not tell the user's close from the app's.
        Closing += (_, e) =>
        {
            var by = _exitApproved ? "after the question about uncommitted changes" : _closeFromApp ? "by the app" : "by the user";
            if (!_closeFromApp && !_exitApproved)
            {
                exitGuard.UserClosing(); // the user's own close never installs an update whose restart they cancelled
            }

            var answer = exitGuard.Decide(crashes.IsPageDead(_core), _exitApproved);
            if (answer == CloseAnswer.Close)
            {
                logger.LogInformation("Main window closing {By}", by);
                exitGuard.Exiting();
                return;
            }

            e.Cancel = true;
            if (answer == CloseAnswer.AskNatively)
            {
                // The shell would ask in the dead page (review 3.70.0, A2) or has not started again yet: the host asks itself, after
                // this event. While changes are committed the guard says so and this close waits (code review of R9).
                logger.LogInformation("Main window closing {By}: no page to ask in, asking natively", by);
                Dispatcher.BeginInvoke(() => crashes.Logged(async () =>
                {
                    if (await crashes.FinishNativelyAsync())
                    {
                        _exitApproved = true;
                        Close();
                    }
                }));
                return;
            }

            // Also with nothing open: only the page knows of a value being typed (review 3.83.0 windows, A7).
            logger.LogInformation("Main window closing {By}: asking the shell first", by);
            exitGuard.RequestExit?.Invoke();
        };
        exitGuard.ExitApproved += () => Dispatcher.BeginInvoke(() =>
        {
            _exitApproved = true;
            Close();
        });
        // The app closes itself (the restart into an update, WP-32) – with the same question as the close button.
        exitGuard.CloseRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _closeFromApp = true;
            try
            {
                Close();
            }
            finally
            {
                _closeFromApp = false;
            }
        });
    }

    /// <summary>The window of the shell shown here.</summary>
    public ShellWindow Shell => _window;

    /// <summary>Set while <see cref="ExitGuard.RequestClose"/> closes the window, to tell it from the user's close.</summary>
    private bool _closeFromApp;

    /// <summary>Brings the window to the front, out of the taskbar if it was minimized (WP-112: "in window ‹title›").</summary>
    public void BringForward()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }
}
