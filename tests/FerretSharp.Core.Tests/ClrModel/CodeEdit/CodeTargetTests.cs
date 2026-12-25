using System.Diagnostics;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.IO;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>The warnings before writing into a work clone (WP-41): the branch of a connection, uncommitted changes.</summary>
public sealed class CodeTargetTests
{
    private static string? Git => ExecutableSearch.FindOnPath(OperatingSystem.IsWindows() ? "git.exe" : "git");

    private static void Run(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Git!) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static string Repository(TestFolder folder, string name, string branch)
    {
        var path = folder.Combine(name);
        Directory.CreateDirectory(path);
        Run(path, "init", "-q", "-b", branch);
        File.WriteAllText(Path.Combine(path, "A.cs"), "class A {}");
        File.WriteAllText(Path.Combine(path, "B.cs"), "class B {}");
        File.WriteAllText(Path.Combine(path, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Run(path, "add", ".");
        Run(path, "commit", "-q", "-m", "start");
        return path;
    }

    private static FileChange Change(string root, string name) =>
        new(Path.Combine(root, name), name, CodeFile.Read(Path.Combine(root, name))!, "class X {}", CodeFileFormat.Default);

    [Fact]
    public async Task A_work_clone_on_a_connections_branch_and_a_file_with_uncommitted_changes_are_warned_about()
    {
        Assert.SkipWhen(Git is null, "git is not installed");
        using var folder = new TestFolder();
        var work = Repository(folder, "work", "dev");
        var linked = Repository(folder, "linked", "dev");
        File.WriteAllText(Path.Combine(work, "B.cs"), "class B { int typed; }");
        var plan = new CodeChangePlan(work, [Change(work, "A.cs"), Change(work, "B.cs")], [], []);

        var check = await CodeTarget.CheckAsync(plan, [Path.Combine(linked, "App.csproj")], TestContext.Current.CancellationToken);

        Assert.Equal("dev", check.Branch);
        Assert.Equal(
        [
            "Der Arbeits-Klon steht auf dev – dem Branch des verknüpften Klons einer Verbindung. Nur schreiben, wenn das gewollt ist.",
            "B.cs hat nicht committete Änderungen.",
        ], check.Warnings);
    }

    /// <summary>
    /// Review 3.70.0, A11 and A12: an untracked file (an entity an earlier change wrote) had no warning, and a path with an
    /// umlaut was read in the console's code page.
    /// </summary>
    [Fact]
    public async Task An_untracked_file_and_one_with_an_umlaut_in_its_name_are_warned_about()
    {
        Assert.SkipWhen(Git is null, "git is not installed");
        using var folder = new TestFolder();
        var work = Repository(folder, "work", "feature/x");
        File.WriteAllText(Path.Combine(work, "Neu.cs"), "class Neu {}");
        File.WriteAllText(Path.Combine(work, "Größe.cs"), "class Groesse {}");
        var plan = new CodeChangePlan(work, [Change(work, "A.cs"), Change(work, "Neu.cs"), Change(work, "Größe.cs")], [], []);

        var check = await CodeTarget.CheckAsync(plan, [], TestContext.Current.CancellationToken);

        Assert.Equal(["Neu.cs hat nicht committete Änderungen.", "Größe.cs hat nicht committete Änderungen."], check.Warnings);
    }

    /// <summary>Review 3.70.0, A11: the old path of a rename is a field of its own, no entry.</summary>
    [Fact]
    public void A_renamed_file_s_old_path_is_no_entry_of_its_own()
    {
        Assert.Equal(["Neu.cs", "src/B.cs", "C.cs"], CodeTarget.StatusPaths("R  Neu.cs\0src/Kunde.cs\0 M src/B.cs\0?? C.cs\0"));
    }

    /// <summary>Review WP-41, K10: git refusing (no repository, safe.directory) was reported as "git not found".</summary>
    [Fact]
    public async Task Git_that_does_not_answer_for_the_folder_is_not_reported_as_missing()
    {
        Assert.SkipWhen(Git is null, "git is not installed");
        using var folder = new TestFolder();
        File.WriteAllText(folder.Combine("A.cs"), "class A {}");
        var plan = new CodeChangePlan(folder.Path, [Change(folder.Path, "A.cs")], [], []);

        var check = await CodeTarget.CheckAsync(plan, [], TestContext.Current.CancellationToken);

        Assert.Equal(["Git hat für den Arbeits-Klon nicht geantwortet: Nicht committete Änderungen der Dateien werden nicht geprüft."], check.Warnings);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GG6: GitFolder does not follow a .git file to a share the clone is not on (signing in there),
    /// git asked for its status did. The path given for git does not exist: started, it would be reported as not found.
    /// </summary>
    [Theory]
    [InlineData("gitdir: //host.invalid/share/x", false)]
    [InlineData("gitdir: data", false)] // the folder names a share as its common folder
    [InlineData("gitdir: worktree", true)]
    public async Task Git_is_not_started_in_a_clone_that_leads_to_a_foreign_share(string gitFile, bool started)
    {
        Assert.SkipUnless(started || OperatingSystem.IsWindows(), "//host/share is a share only on Windows.");
        using var folder = new TestFolder();
        File.WriteAllText(folder.Combine(".git"), gitFile);
        Directory.CreateDirectory(folder.Combine("data"));
        File.WriteAllText(folder.Combine("data", "commondir"), "\\\\host.invalid\\share\\x");
        Directory.CreateDirectory(folder.Combine("worktree"));
        File.WriteAllText(folder.Combine("worktree", "commondir"), "../data");

        var status = await CodeTarget.DirtyAsync(folder.Combine("no-git"), folder.Path, ["A.cs"], TestContext.Current.CancellationToken);

        Assert.Equal(started, !status.Found);
        Assert.Null(status.Dirty);
    }

    /// <summary>
    /// The git found on the path is a starter for the real one (Git for Windows, cmd\git.exe): ended alone, the real one went on
    /// after the time limit (measured; deep review 3.84.0 code-write). Here the child writes into a file until it ends.
    /// </summary>
    [Fact]
    public async Task Ending_git_ends_the_process_it_started()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A batch file as git");
        using var folder = new TestFolder();
        Directory.CreateDirectory(folder.Combine(".git"));
        var output = folder.Combine("out.txt");
        File.WriteAllText(folder.Combine("git.cmd"), "@ping -n 60 127.0.0.1 > \"%~dp0out.txt\"\r\n");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var status = CodeTarget.DirtyAsync(folder.Combine("git.cmd"), folder.Path, ["A.cs"], cancel.Token);
        await Wait.UntilAsync(() => new FileInfo(output) is { Exists: true, Length: > 0 }, "the child runs");
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => status);
        await Wait.UntilAsync(() =>
        {
            try
            {
                using (new FileStream(output, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }, "the child let go of its file");
    }

    /// <summary>GG5: the same folder under another name (a junction) is the linked clone itself, no other clone on the same branch.</summary>
    [Fact]
    public async Task The_linked_clone_reached_through_a_junction_is_no_other_clone()
    {
        Assert.SkipWhen(Git is null, "git is not installed");
        using var folder = new TestFolder();
        var work = Repository(folder, "work", "dev");
        TestFolder.Junction(folder.Combine("joined"), work);
        var plan = new CodeChangePlan(work, [Change(work, "A.cs")], [], []);

        var check = await CodeTarget.CheckAsync(plan, [folder.Combine("joined", "App.csproj")], TestContext.Current.CancellationToken);

        Assert.Empty(check.Warnings);
    }

    [Fact]
    public async Task The_linked_clone_itself_and_another_branch_are_no_warning()
    {
        Assert.SkipWhen(Git is null, "git is not installed");
        using var folder = new TestFolder();
        var work = Repository(folder, "work", "feature/x");
        var linked = Repository(folder, "linked", "dev");
        var plan = new CodeChangePlan(work, [Change(work, "A.cs")], [], []);

        var check = await CodeTarget.CheckAsync(plan, [Path.Combine(linked, "App.csproj"), Path.Combine(work, "App.csproj")], TestContext.Current.CancellationToken);

        Assert.Empty(check.Warnings);
    }
}
