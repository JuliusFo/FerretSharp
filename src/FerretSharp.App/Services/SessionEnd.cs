using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FerretSharp.App.Views;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.Logging;

namespace FerretSharp.App.Services;

/// <summary>
/// Windows wants to end the session – sign-out, shutdown, a restart for updates (review 3.83.0 windows, A3, decision of the user
/// 2026-12-22): with open work FerretSharp refuses and asks as its close button does; Windows names it as what holds up the
/// shutdown. Here and nowhere later: once <see cref="Application.SessionEnding"/> lets it pass, WPF closes every window and ignores the
/// "no" of their <c>Closing</c> (measured). If the user ends it by force all the same, the next start says what is gone.
/// </summary>
internal sealed class SessionEnd(ExitGuard exitGuard, UnfinishedExit unfinished, ILogger<SessionEnd> logger)
{
    private const int WmEndSession = 0x0016;

    /// <summary>Windows gives a program about five seconds to answer; the note is only a help.</summary>
    private static readonly TimeSpan NoteLimit = TimeSpan.FromSeconds(1);

    private ShellHostWindow? _main;

    public void Attach(Application app, ShellHostWindow main)
    {
        _main = main;
        app.SessionEnding += OnSessionEnding;
        HwndSource.FromHwnd(new WindowInteropHelper(main).EnsureHandle())?.AddHook(OnMessage);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        logger.LogInformation("Windows session ending ({Reason})", e.ReasonSessionEnding);
        if (_main is not { } main)
        {
            return;
        }

        if (exitGuard.CanExit?.Invoke() != false)
        {
            exitGuard.SessionEnds = true; // the windows close without asking their pages first: WPF would not wait for the answer
            ShutdownBlockReasonDestroy(HandleOf(main));
            return;
        }

        e.Cancel = true;
        logger.LogWarning("Windows session not ending: work is open, asking first");
        ShutdownBlockReasonCreate(HandleOf(main), CommonText.SessionEnd_Reason);
        var work = new UnfinishedWork(DateTimeOffset.Now, exitGuard.OpenWork?.Invoke() ?? []);
        if (!Task.Run(() => unfinished.NoteAsync(work, CancellationToken.None)).Wait(NoteLimit))
        {
            logger.LogWarning("The open work was not noted in time");
        }

        // After the message: Windows waits for the answer to it.
        main.Dispatcher.BeginInvoke(() =>
        {
            main.BringForward();
            main.Close();
        });
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmEndSession && wParam == 0)
        {
            unfinished.Forget(); // the session goes on
        }

        return 0;
    }

    private static nint HandleOf(Window window) => new WindowInteropHelper(window).Handle;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonCreate(nint hwnd, string reason);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonDestroy(nint hwnd);
}
