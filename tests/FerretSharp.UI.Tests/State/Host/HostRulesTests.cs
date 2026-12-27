using System.Text.RegularExpressions;
using FerretSharp.Testing;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Rules of the app's services, out of the app project so they have tests (review 3.44.0, C8).</summary>
public sealed partial class HostRulesTests
{
    /// <summary>Review 3.40.0, A27: a pipe name taken for good tried every 2 s.</summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(5, 32)]
    [InlineData(8, 256)]
    [InlineData(9, 300)] // 512 s: at most five minutes
    [InlineData(1000, 300)]
    public void The_link_pipe_waits_longer_after_each_failure(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), LinkPipeRetry.Delay(failures));

    /// <summary>Deep review 3.84.0 app-host, AH10: one step more at the end, and a second start gives up on an instance that is just ending.</summary>
    [Fact]
    public void A_second_start_waits_longer_than_quitting_takes()
    {
        Assert.True(ExitLimits.Together < SecondStart.Limit, $"{ExitLimits.Together} < {SecondStart.Limit}");
        Assert.True(ExitLimits.StopServices < ExitLimits.Services);
    }

    /// <summary>Review 3.31.0, A39: every other address would start the program Windows has for it.</summary>
    [Theory]
    [InlineData("https://github.com/x", true)]
    [InlineData("http://example.org", false)]
    [InlineData("file:///C:/temp/a.bat", false)]
    [InlineData("ferretsharp://open?x", false)]
    [InlineData("ms-settings:display", false)]
    public void Only_web_links_leave_the_app(string url, bool allowed) => Assert.Equal(allowed, OutsideLinks.MayOpen(new Uri(url)));

    /// <summary>
    /// The page's new windows go past that filter (deep review 3.84.0 app-host, AH1). A link here needs an address checked before: the
    /// releases page is fixed, an image of the release notes comes only from the project's own repository.
    /// </summary>
    [Fact]
    public void Links_into_a_new_window_are_known_ones()
    {
        var tags = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "FerretSharp.UI"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Where(line => line.Contains("_blank", StringComparison.Ordinal)))
            .Select(line => Address().Match(line).Groups[1].Value);

        Assert.Equal(["@ReleasesUrl", "@image.AbsoluteUri"], tags.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex("href=\"([^\"]*)\"")]
    private static partial Regex Address();

    [Fact]
    public void The_solution_itself_wins_then_the_deepest_folder_holding_the_file()
    {
        var file = At("repo", "src", "Shop.Data", "Customer.cs");

        Assert.Equal(int.MaxValue, VisualStudioMatch.Score(At("repo", "Shop.slnx"), file, At("REPO", "Shop.slnx")));
        Assert.True(VisualStudioMatch.Score(At("repo", "src", "Shop.slnx"), file, null) > VisualStudioMatch.Score(At("repo", "All.slnx"), file, null));
        Assert.Equal(-1, VisualStudioMatch.Score(At("other", "Other.slnx"), file, null));
        Assert.Equal(-1, VisualStudioMatch.Score(At("re", "Re.slnx"), At("repo", "x.cs"), null)); // re is no folder of repo
    }

    /// <summary>
    /// Review 3.75.0, A5: the updater ends every process below the installation folder – asked about are the other windows of
    /// this installation, not this one, not an agent's relay (no window), not a FerretSharp installed elsewhere.
    /// </summary>
    [Theory]
    [InlineData("this one", 0)]
    [InlineData("another window", 1)]
    [InlineData("another window, path in other case", 1)]
    [InlineData("an agent's relay", 0)]
    [InlineData("installed elsewhere", 0)]
    [InlineData("path not readable", 0)]
    public void An_update_asks_about_the_other_windows_of_this_installation(string process, int expected)
    {
        var path = At("Users", "me", "AppData", "Local", "FerretSharp", "current", "FerretSharp.exe");
        var running = process switch
        {
            "this one" => new RunningProcess(1, path, true),
            "another window" => new RunningProcess(2, path, true),
            "another window, path in other case" => new RunningProcess(2, path.ToUpperInvariant(), true),
            "an agent's relay" => new RunningProcess(3, path, false),
            "installed elsewhere" => new RunningProcess(4, At("Tools", "FerretSharp", "FerretSharp.exe"), true),
            _ => new RunningProcess(5, null, true),
        };

        Assert.Equal(expected, OtherInstances.Count(1, path, [running]));
    }

    /// <summary>An absolute path on this platform (C:\… on Windows, /… elsewhere – the CI runs the UI tests on Linux).</summary>
    private static string At(params string[] parts) => Path.Combine([OperatingSystem.IsWindows() ? @"C:\" : "/", .. parts]);

    /// <summary>
    /// Review 3.83.0, A13: started again right after quitting, nothing came up – the ending instance had taken the message. Its end is
    /// waited for now; one that is only starting gets a window and comes forward.
    /// </summary>
    [Theory]
    [InlineData(3, 99, SecondStartOutcome.Ended, 3)]
    [InlineData(99, 2, SecondStartOutcome.Forward, 2)]
    [InlineData(0, 0, SecondStartOutcome.Ended, 0)]
    [InlineData(99, 99, SecondStartOutcome.StillThere, 80)] // 20 s in steps of a quarter
    public void A_second_start_waits_for_the_running_instance_to_end_or_to_show_a_window(int endsAfter, int windowAfter, SecondStartOutcome expected, int waits)
    {
        var waited = 0;

        var outcome = SecondStart.Await(() => waited >= endsAfter, () => waited >= windowAfter, _ => waited++);

        Assert.Equal((expected, waits), (outcome, waited));
    }

    /// <summary>
    /// Review 3.84.0 saved-state, GS1: a start that could not reach its data folder went on without the lock and showed an empty
    /// app. It asks, tries again, and ends if the user gives up; the moment an ending instance's lock file goes is not asked about.
    /// </summary>
    [Theory]
    [InlineData(0, true, true, 0)]
    [InlineData(1, true, true, 0)]
    [InlineData(4, true, true, 3)]
    [InlineData(99, false, null, 1)]
    public void A_start_without_its_data_folder_asks_and_never_goes_on_without_it(int failures, bool again, bool? expected, int asked)
    {
        var (tries, questions) = (0, 0);

        var first = DataFolderStart.Acquire(
            () => tries++ < failures ? throw new IOException("Der Netzwerkpfad wurde nicht gefunden.") : true,
            _ =>
            {
                questions++;
                return again;
            },
            _ => { });

        Assert.Equal((expected, asked), (first, questions));
    }
}
