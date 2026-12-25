using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Writing a plan into the work clone: whole or not at all, never outside it, never over a changed file (WP-41).</summary>
public sealed class CodeChangeWriterTests
{
    private static FileChange Changed(TestFolder clone, string name, string newText)
    {
        var path = clone.Combine(name);
        var file = CodeFile.Read(path)!;
        return new FileChange(path, name, file, newText, file.Format);
    }

    private static FileChange Created(TestFolder clone, string name, string text) =>
        new(clone.Combine(name), name, null, text, new CodeFileFormat(CodeFileBom.None, "\n", "    "));

    [Fact]
    public async Task A_changed_file_keeps_its_byte_order_mark_and_a_new_one_is_created()
    {
        using var clone = new TestFolder();
        File.WriteAllBytes(clone.Combine("Kunde.cs"), [0xEF, 0xBB, 0xBF, .. "class Kunde {}\r\n"u8]);
        var plan = new CodeChangePlan(clone.Path, [Changed(clone, "Kunde.cs", "class Kunde { int Größe; }\r\n"), Created(clone, "Neu.cs", "class Neu {}\n")], [], []);

        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Equal([FileWriteOutcome.Written, FileWriteOutcome.Created], results.Select(r => r.Outcome));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("class Kunde { int Größe; }\r\n")], File.ReadAllBytes(clone.Combine("Kunde.cs")));
        Assert.Equal("class Neu {}\n", File.ReadAllText(clone.Combine("Neu.cs")));
        Assert.Equal(2, Directory.GetFiles(clone.Path).Length); // no temporary file left
    }

    [Fact]
    public async Task A_file_changed_since_the_analysis_or_a_new_one_that_came_up_keeps_every_file_as_it_is()
    {
        using var clone = new TestFolder();
        File.WriteAllText(clone.Combine("A.cs"), "class A {}");
        File.WriteAllText(clone.Combine("B.cs"), "class B {}");
        var plan = new CodeChangePlan(clone.Path, [Changed(clone, "A.cs", "class A { }"), Changed(clone, "B.cs", "class B { }"), Created(clone, "C.cs", "class C {}")], [], []);
        File.WriteAllText(clone.Combine("B.cs"), "class B { int typed; }"); // the user typed meanwhile
        File.WriteAllText(clone.Combine("C.cs"), "// mine");

        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Equal([FileWriteOutcome.Skipped, FileWriteOutcome.Changed, FileWriteOutcome.Changed], results.Select(r => r.Outcome));
        Assert.Equal("class A {}", File.ReadAllText(clone.Combine("A.cs")));
        Assert.Equal("class B { int typed; }", File.ReadAllText(clone.Combine("B.cs")));
        Assert.Equal("// mine", File.ReadAllText(clone.Combine("C.cs")));
    }

    /// <summary>Review WP-41, K9: a read-only file showed only when it was its turn – the files before it were written.</summary>
    [Fact]
    public async Task A_read_only_file_keeps_every_file_of_the_plan_as_it_is()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Under Linux root writes read-only files (the test container).");
        }

        using var clone = new TestFolder();
        File.WriteAllText(clone.Combine("A.cs"), "class A {}");
        File.WriteAllText(clone.Combine("B.cs"), "class B {}");
        var plan = new CodeChangePlan(clone.Path, [Changed(clone, "A.cs", "class A { }"), Changed(clone, "B.cs", "class B { }")], [], []);
        File.SetAttributes(clone.Combine("B.cs"), FileAttributes.ReadOnly);
        try
        {
            var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

            Assert.Equal([FileWriteOutcome.Skipped, FileWriteOutcome.Failed], results.Select(r => r.Outcome));
            Assert.Equal("class A {}", File.ReadAllText(clone.Combine("A.cs")));
        }
        finally
        {
            File.SetAttributes(clone.Combine("B.cs"), FileAttributes.Normal);
        }
    }

    /// <summary>Second review of WP-41, N3: open in a program without delete sharing – the move over it failed halfway.</summary>
    [Fact]
    public async Task A_file_held_open_without_delete_sharing_keeps_every_file_of_the_plan_as_it_is()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Sharing is only advisory under Linux.");
        }

        using var clone = new TestFolder();
        File.WriteAllText(clone.Combine("A.cs"), "class A {}");
        File.WriteAllText(clone.Combine("B.cs"), "class B {}");
        var plan = new CodeChangePlan(clone.Path, [Changed(clone, "A.cs", "class A { }"), Changed(clone, "B.cs", "class B { }")], [], []);

        IReadOnlyList<FileWriteResult> results;
        using (new FileStream(clone.Combine("B.cs"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);
        }

        Assert.Equal([FileWriteOutcome.Skipped, FileWriteOutcome.Failed], results.Select(r => r.Outcome));
        Assert.Equal("class A {}", File.ReadAllText(clone.Combine("A.cs")));
    }

    /// <summary>Review WP-41, M2: a junction in the work clone is neither read nor written through; a junction needs no rights.</summary>
    [Fact]
    public async Task A_junction_in_the_work_clone_is_not_scanned_and_not_written_through()
    {
        using var folder = new TestFolder();
        var outside = folder.Combine("outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Kunde.cs"), "class Kunde {}");
        var clone = folder.Combine("clone");
        Directory.CreateDirectory(clone);
        TestFolder.Junction(Path.Combine(clone, "joined"), outside);

        var scan = CodeScan.Read(clone, ["Kunde"], TestContext.Current.CancellationToken);
        var plan = new CodeChangePlan(clone, [new FileChange(Path.Combine(clone, "joined", "Neu.cs"), Path.Combine("joined", "Neu.cs"), null, "class Neu {}", CodeFileFormat.Default)], [], []);
        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Empty(scan.Files);
        Assert.Equal(FileWriteOutcome.Failed, Assert.Single(results).Outcome);
        Assert.False(File.Exists(Path.Combine(outside, "Neu.cs")));
    }

    /// <summary>Review WP-41, M2: a drive (S:\) keeps its separator – every path below it was "outside".</summary>
    [Fact]
    public void A_drive_as_work_clone_has_its_files_below_it()
    {
        var drive = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.True(CodeChangeWriter.Below(drive, Path.Combine(drive, "no-such-folder-wp41", "A.cs")));
        Assert.False(CodeChangeWriter.Below(drive, drive));
    }

    [Theory]
    [InlineData("..")] // beside the work clone
    [InlineData("")] // the work clone itself
    public async Task Nothing_is_written_outside_the_work_clone(string up)
    {
        using var outer = new TestFolder();
        var clone = Path.Combine(outer.Path, "clone");
        Directory.CreateDirectory(clone);
        var target = Path.GetFullPath(Path.Combine(clone, up, "Evil.cs"));
        var plan = new CodeChangePlan(up.Length == 0 ? Path.Combine(clone, "Evil.cs") : clone,
            [new FileChange(target, "Evil.cs", null, "class Evil {}", CodeFileFormat.Default)], [], []);

        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Equal(FileWriteOutcome.Failed, Assert.Single(results).Outcome);
        Assert.False(File.Exists(target));
    }

    /// <summary>
    /// Review 3.70.0, A8 (review 3.75.0, C5): cancelling counts until the first file is written, then the plan is written whole
    /// – closing the view stopped it between two files. The plan's list cancels when the loop moves past a written first file.
    /// </summary>
    [Fact]
    public async Task Cancelled_after_the_first_file_the_plan_is_still_written_whole()
    {
        using var clone = new TestFolder();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = Created(clone, "Kunde.cs", "class Kunde {}");
        var files = new CancelPastWritten([first, Created(clone, "KundeConfiguration.cs", "class KundeConfiguration {}")], first.Path, cancel);
        var plan = new CodeChangePlan(clone.Path, files, [], []);

        var results = await CodeChangeWriter.WriteAsync(plan, cancel.Token);

        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal([FileWriteOutcome.Created, FileWriteOutcome.Created], results.Select(r => r.Outcome));
        Assert.True(File.Exists(clone.Combine("KundeConfiguration.cs")));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GW-3: a file that failed after others were written left those changed – a property without
    /// its configuration, which a second plan did not add. Now they are put back, a new one is removed.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("changed")] // a file changed by someone else right after it was written stays, and is named
    [InlineData("gone")] // so is one that cannot be put back
    public async Task A_file_that_fails_after_others_were_written_puts_those_back(string? meanwhile)
    {
        using var clone = new TestFolder();
        byte[] original = [0xEF, 0xBB, 0xBF, .. "class Kunde {}\r\n"u8];
        File.WriteAllBytes(clone.Combine("Kunde.cs"), original);
        IReadOnlyList<FileChange> files = [Changed(clone, "Kunde.cs", "class Kunde { int Id; }\r\n"), Created(clone, "Neu.cs", "class Neu {}\n"), Created(clone, "Ctx.cs", "class Ctx {}\n"), Created(clone, "Last.cs", "class Last {}\n")];
        var plan = new CodeChangePlan(clone.Path, new PastWritten(files, 2, () =>
        {
            File.WriteAllText(clone.Combine("Ctx.cs"), "// came up meanwhile");
            switch (meanwhile)
            {
                case "changed":
                    File.WriteAllText(clone.Combine("Kunde.cs"), "class Kunde { int typed; }");
                    break;
                case "gone":
                    File.Delete(clone.Combine("Kunde.cs"));
                    break;
            }
        }), [], []);

        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Equal([meanwhile is null ? FileWriteOutcome.Skipped : FileWriteOutcome.NotRestored, FileWriteOutcome.Skipped, FileWriteOutcome.Failed, FileWriteOutcome.Skipped],
            results.Select(r => r.Outcome));
        Assert.DoesNotContain(results, r => r.Succeeded || r.Message is null);
        byte[]? left = meanwhile switch { null => original, "changed" => [.. "class Kunde { int typed; }"u8], _ => null };
        Assert.Equal(left, File.Exists(clone.Combine("Kunde.cs")) ? File.ReadAllBytes(clone.Combine("Kunde.cs")) : null);

        Assert.Equal("// came up meanwhile", File.ReadAllText(clone.Combine("Ctx.cs")));
        Assert.Equal(left is null ? ["Ctx.cs"] : ["Ctx.cs", "Kunde.cs"], Directory.GetFiles(clone.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal)); // no temporary file either
    }

    /// <summary>GW-3: a file changed between the check of all and its own turn is not written over.</summary>
    [Fact]
    public async Task A_file_changed_while_the_ones_before_it_are_written_is_not_written_over()
    {
        using var clone = new TestFolder();
        File.WriteAllText(clone.Combine("A.cs"), "class A {}");
        File.WriteAllText(clone.Combine("B.cs"), "class B {}");
        var plan = new CodeChangePlan(clone.Path,
            new PastWritten([Changed(clone, "A.cs", "class A { }"), Changed(clone, "B.cs", "class B { }")], 1, () => File.WriteAllText(clone.Combine("B.cs"), "class B { int typed; }")), [], []);

        var results = await CodeChangeWriter.WriteAsync(plan, TestContext.Current.CancellationToken);

        Assert.Equal([FileWriteOutcome.Skipped, FileWriteOutcome.Changed], results.Select(r => r.Outcome));
        Assert.Equal("class A {}", File.ReadAllText(clone.Combine("A.cs")));
        Assert.Equal("class B { int typed; }", File.ReadAllText(clone.Combine("B.cs")));
    }

    /// <summary>The plan's files; something happens once when the loop moves on to file <paramref name="at"/> and the first one is written.</summary>
    private sealed class PastWritten(IReadOnlyList<FileChange> files, int at, Action happens) : IReadOnlyList<FileChange>
    {
        private readonly byte[]? _first = File.Exists(files[0].Path) ? File.ReadAllBytes(files[0].Path) : null;
        private bool _happened;

        public int Count => files.Count;

        public FileChange this[int index] => files[index];

        public IEnumerator<FileChange> GetEnumerator()
        {
            for (var i = 0; i < files.Count; i++)
            {
                if (i == at && !_happened && !File.ReadAllBytes(files[0].Path).AsSpan().SequenceEqual(_first))
                {
                    _happened = true;
                    happens();
                }

                yield return files[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The plan's files; moving on from the first one after it is on disk cancels – as if the view closed right then.</summary>
    private sealed class CancelPastWritten(IReadOnlyList<FileChange> files, string firstPath, CancellationTokenSource cancel) : IReadOnlyList<FileChange>
    {
        public int Count => files.Count;

        public FileChange this[int index] => files[index];

        public IEnumerator<FileChange> GetEnumerator()
        {
            for (var i = 0; i < files.Count; i++)
            {
                if (i == 1 && File.Exists(firstPath))
                {
                    cancel.Cancel();
                }

                yield return files[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
