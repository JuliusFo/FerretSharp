using System.Diagnostics;
using FerretSharp.Core.IO;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests;

/// <summary>
/// The tests of the pure JavaScript modules (<c>tests/js</c>, ADR 0031; review 3.44.0, C5: the keyboard selection of the
/// grid had none) and of the cell editors of the real <c>grid.js</c> on a stand-in page run with <c>node --test</c>. Without Node they are
/// skipped – in the CI, where Node is on every runner, that fails the run.
/// </summary>
public sealed class JsTests
{
    [Fact]
    public async Task The_javascript_modules_pass_their_tests()
    {
        var (code, output) = await RunNodeAsync(
            ["--test", .. Directory.GetFiles(Path.Combine(Repository.Root, "tests", "js"), "*.test.mjs").Order(StringComparer.Ordinal)]);

        Assert.True(code == 0, output);
    }

    /// <summary>
    /// Runs Node in the repository with the arguments (and <paramref name="input"/> on stdin): exit code and stdout, stderr
    /// after it. Without Node the test is skipped – a failure in the CI.
    /// </summary>
    internal static async Task<(int Code, string Output)> RunNodeAsync(IEnumerable<string> arguments, string? input = null)
    {
        var node = ExecutableSearch.FindOnPath(OperatingSystem.IsWindows() ? "node.exe" : "node");
        if (node is null)
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase), "Node is missing on the CI runner.");
            Assert.Skip("Node is not on the PATH.");
        }

        var start = new ProcessStartInfo(node)
        {
            WorkingDirectory = Repository.Root, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardInputEncoding = input is null ? null : new System.Text.UTF8Encoding(false),
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }

        await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        return (process.ExitCode, await output + await errors);
    }
}
