using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using FerretSharp.App.Services;
using FerretSharp.Core;
using FerretSharp.Core.IO;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Velopack;

namespace FerretSharp.App;

/// <summary>Own entry point (WP-32): Velopack first, then one instance per data folder, then the WPF app.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack's hooks (install, update, uninstall) start the app with arguments of their own and end it here, so this
        // comes before anything else (ADR 0024). A download is installed only on the user's click, never at a start.
        // WP-37: the installer registers ferretsharp:// for the current user and removes it again (ADR 0026). An update keeps
        // the program path (current\FerretSharp.exe); it registers only if nothing is and the user did not remove it: a choice stays.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => RegisterLinks())
            .OnAfterUpdateFastCallback(_ => RegisterLinks(update: true))
            .OnBeforeUninstallFastCallback(_ => UnregisterLinks())
            .Run();

        args = CommandLine.Effective(args); // a link's own options are ignored (WP-37, review)
        var paths = DataFolder(args);
        if (CommandLine.Has(args, CommandLine.Mcp)) // the case of its name ignored, as every option (review 3.75.0, A20)
        {
            // An agent's MCP server (WP-99): no window, no instance lock – it talks to the running instance.
            return McpPipe.Relay(paths);
        }

        WaitForPreviousInstance(args);
        InstanceLock? instance = null;
        int? running = null;
        bool Ended()
        {
            try
            {
                return InstanceLock.TryAcquire(paths, Environment.ProcessId, out instance, out running);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false; // asked in the moment the lock file goes: once more in the next step
            }
        }

        // Never without the lock: a folder that cannot be reached looks empty (review 3.84.0 saved-state, GS1).
        var first = DataFolderStart.Acquire(
            () => InstanceLock.TryAcquire(paths, Environment.ProcessId, out instance, out running),
            ex => MessageBox.Show(TextFormat.Format(CommonText.DataFolderUnavailable, paths.Root, ex.Message), "FerretSharp",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes,
            Thread.Sleep);
        if (first is null)
        {
            return 1;
        }

        if (first is false)
        {
            // A clicked link goes to the running instance (WP-37), which asks before opening it – in its main window, which it
            // brings forward; without a link that is all it is asked for.
            var link = CommandLine.LinkOf(args);
            RunningInstance.LetComeForward(running);
            if (LinkPipe.TrySend(paths, link ?? LinkInbox.ShowWindow))
            {
                return 0;
            }

            // It takes nothing: ending (then this start goes on, with its link), or starting (then it has a window soon).
            var outcome = SecondStart.Await(
                Ended, () => RunningInstance.BringForward(running), Thread.Sleep);
            if (outcome != SecondStartOutcome.Ended)
            {
                if (outcome != SecondStartOutcome.Forward)
                {
                    MessageBox.Show(TextFormat.Format(CommonText.AlreadyRunning, paths.Root), "FerretSharp", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else if (link is not null && !LinkPipe.TrySend(paths, link))
                {
                    MessageBox.Show(CommonText.LinkNotHandedOver, "FerretSharp", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                return 0;
            }
        }

        using (instance)
        {
            // ADR 0041: only in the instance that runs (a link's hand-over needs no driver), before any connection opens –
            // ODP.NET refuses it afterwards (ORA-50099).
            if (!CommandLine.BreaksOutOfBand(args))
            {
                OracleSession.SendBreaksInBand();
            }

            // ADR 0043: WPF renders in software in a remote session on its own – since the page draws into a window of its own
            // (ADR 0054) only the window's background and frame. Read once when WPF's media system starts, so before the app exists.
            if (CommandLine.GpuInRemoteSession(args))
            {
                AppContext.SetSwitch(DisplayWatch.HardwareAccelerationInRdp, true);
            }

            var app = new App(paths, args);
            app.InitializeComponent();
            return app.Run();
        }
    }

    /// <summary>
    /// Never throws (review 3.40.0, A34): a policy that locks <c>HKCU\Software\Classes</c> would fail the install, update
    /// or uninstall hook. Links can be registered later in the settings.
    /// </summary>
    private static void RegisterLinks(bool update = false) => Quietly(() =>
    {
        if (Environment.ProcessPath is not { } program)
        {
            return;
        }

        if (update)
        {
            ProtocolRegistration.RegisterAfterUpdate(program);
        }
        else
        {
            ProtocolRegistration.Register(program);
        }
    });

    private static void UnregisterLinks() => Quietly(() =>
    {
        if (Environment.ProcessPath is { } program)
        {
            ProtocolRegistration.Unregister(program);
        }
    });

    private static void Quietly(Action registryWork)
    {
        try
        {
            registryWork();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // the hook goes on; the settings offer the registration again
        }
    }

    /// <summary>
    /// A restart after the graphics output failed (<see cref="CommandLine.WaitFor"/>) starts while the old instance still
    /// closes its connections and holds the instance lock: wait for it, at most 30 s (then the lock decides as usual).
    /// </summary>
    private static void WaitForPreviousInstance(string[] args)
    {
        if (!int.TryParse(CommandLine.ValueOf(args, CommandLine.WaitFor), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return;
        }

        try
        {
            using var previous = Process.GetProcessById(id);
            previous.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // ended already, or not ours to wait for
        }
    }

    /// <summary>"--data-dir=&lt;path&gt;" redirects connections, workspaces and logs (tests, screenshots, separate profiles).</summary>
    private static AppPaths DataFolder(string[] args)
    {
        var dataDir = CommandLine.ValueOf(args, CommandLine.DataDir);
        return string.IsNullOrWhiteSpace(dataDir) ? AppPaths.Default : new AppPaths(Path.GetFullPath(dataDir));
    }
}
