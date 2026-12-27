namespace FerretSharp.UI.State;

/// <summary>How long the link pipe waits before listening again after failures (review 3.40.0, A27).</summary>
public static class LinkPipeRetry
{
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);

    /// <summary>2 s after the first failure, doubling with each further one, at most <see cref="MaxDelay"/>.</summary>
    public static TimeSpan Delay(int failures)
    {
        var delay = TimeSpan.FromSeconds(2 * Math.Pow(2, Math.Clamp(failures - 1, 0, 10)));
        return delay < MaxDelay ? delay : MaxDelay;
    }
}

/// <summary>
/// A start whose data folder cannot be reached or written – a share before the VPN is up. It went on without the instance lock
/// and without a word: no connections, default settings, and the first save replaced the files once the share answered (review
/// 3.84.0 saved-state, GS1).
/// </summary>
public static class DataFolderStart
{
    /// <summary>The lock file of an instance ending right now refuses for a moment: tried once more before asking.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);

    /// <param name="acquire">Takes the folder's lock; false if a running instance holds it.</param>
    /// <param name="again">Says why the folder cannot be used and asks whether to try again.</param>
    /// <returns>What <paramref name="acquire"/> said; null if the user gave up: the app must not start.</returns>
    public static bool? Acquire(Func<bool> acquire, Func<Exception, bool> again, Action<TimeSpan> sleep)
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(again);
        ArgumentNullException.ThrowIfNull(sleep);
        for (var paused = false; ;)
        {
            try
            {
                return acquire();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!paused)
                {
                    paused = true;
                    sleep(Pause);
                }
                else if (!again(ex))
                {
                    return null;
                }
            }
        }
    }
}

/// <summary>
/// How long each step of the app's end may take, in its order. A second start waits longer than all of them together
/// (<see cref="SecondStart.Limit"/>): with one step more, it would give up on an instance that is just ending.
/// </summary>
public static class ExitLimits
{
    public static readonly TimeSpan WindowLayout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan LinkPipe = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Connections = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Files = TimeSpan.FromSeconds(2);

    /// <summary>Stopping the services, before they are disposed within <see cref="Services"/>.</summary>
    public static readonly TimeSpan StopServices = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Services = TimeSpan.FromSeconds(8);

    public static TimeSpan Together => WindowLayout + LinkPipe + Connections + Files + Services;
}

/// <summary>Which addresses a page may open outside the app.</summary>
public static class OutsideLinks
{
    /// <summary>Only web links (release notes, GitHub): anything else would go to the program Windows starts for it (review 3.31.0, A39).</summary>
    public static bool MayOpen(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.Scheme == Uri.UriSchemeHttps;
    }
}

/// <summary>What became of the instance a second start met (<see cref="SecondStart.Await"/>).</summary>
public enum SecondStartOutcome
{
    /// <summary>It has ended: this start goes on as the only one.</summary>
    Ended,

    /// <summary>Its window is in front.</summary>
    Forward,

    /// <summary>Neither within the limit.</summary>
    StillThere,
}

/// <summary>
/// A second start whose running instance took no message: it is just ending – over a silent VPN its sessions take seconds to
/// close, all windows gone – or just starting. Started again right after quitting, nothing came up, without a word: the ending
/// instance had still taken "bring your window forward" (review 3.83.0, A13).
/// </summary>
public static class SecondStart
{
    /// <summary>Longer than quitting takes at most (<see cref="ExitLimits.Together"/>).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    /// <param name="ended">The running instance is gone: this start takes its place (the lock).</param>
    /// <param name="bringForward">Brings its window forward; false if it has none (yet).</param>
    public static SecondStartOutcome Await(Func<bool> ended, Func<bool> bringForward, Action<TimeSpan> sleep)
    {
        ArgumentNullException.ThrowIfNull(ended);
        ArgumentNullException.ThrowIfNull(bringForward);
        ArgumentNullException.ThrowIfNull(sleep);
        for (var waited = TimeSpan.Zero; ; waited += Step)
        {
            if (ended())
            {
                return SecondStartOutcome.Ended;
            }

            if (bringForward())
            {
                return SecondStartOutcome.Forward;
            }

            if (waited >= Limit)
            {
                return SecondStartOutcome.StillThere;
            }

            sleep(Step);
        }
    }
}

/// <param name="Path">The program file the process runs; null if it could not be read.</param>
/// <param name="HasWindow">It shows a main window – the <c>--mcp</c> relays of agents show none.</param>
public sealed record RunningProcess(int Id, string? Path, bool HasWindow);

/// <summary>
/// The other windows of this installation an update would end (review 3.75.0, A5): Velopack's updater ends every process
/// below the installation folder. Relays of agents (<c>--mcp</c>, no window) are left out – ending them only says
/// "disconnected" to the agent.
/// </summary>
public static class OtherInstances
{
    public static int Count(int ownId, string ownPath, IEnumerable<RunningProcess> processes) =>
        processes.Count(p => p.Id != ownId && p.HasWindow && p.Path is not null && string.Equals(p.Path, ownPath, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Which running Visual Studio gets a file (WP-40; review 3.44.0, C8: out of the app, with tests).</summary>
public static class VisualStudioMatch
{
    /// <summary>
    /// Higher is better: the solution itself beats a solution whose folder holds the file (the deeper, the better); -1 = no.
    /// The folder must hold the file, not only start with the same characters (<c>C:\repo</c> is no folder of <c>C:\repo2</c>).
    /// </summary>
    /// <param name="open">The solution the instance has open.</param>
    /// <param name="solution">The solution the file belongs to, if known.</param>
    public static int Score(string open, string file, string? solution)
    {
        if (solution is not null && string.Equals(Path.GetFullPath(open), Path.GetFullPath(solution), StringComparison.OrdinalIgnoreCase))
        {
            return int.MaxValue;
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(open));
        return folder is not null && Path.GetFullPath(file).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? folder.Length
            : -1;
    }
}
