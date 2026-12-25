using FerretSharp.Core.ClrModel;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// The watcher on the build output (ADR 0016) reports a build once, after it has finished writing. The file events are
/// real; the quiet period runs on a fake clock (R5b), so a slow machine cannot end it between two files.
/// </summary>
public sealed class BuildOutputWatcherTests : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    private readonly TestFolder _folder = new();
    private readonly FakeTimeProvider _time = new();
    private int _reports;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private int Reports => Volatile.Read(ref _reports);

    private BuildOutputWatcher Watch(bool depsOnly = false) =>
        new(_folder.Path, depsOnly, Quiet, () => Interlocked.Increment(ref _reports), _time);

    /// <summary>Writes the file and waits until the watcher has handled an event for it (counted or not).</summary>
    private static Task WriteAsync(BuildOutputWatcher watcher, string path) =>
        HandledAsync(watcher, path, () => File.WriteAllTextAsync(path, Path.GetFileName(path), Ct));

    /// <summary>
    /// Creates the folder below the watched one a level at a time and waits until the watcher has handled each: on Linux
    /// (inotify) a new subfolder is watched only once its creation was handled, a file written into it before that is never
    /// reported (so <see cref="WriteAsync"/> right after <see cref="Directory.CreateDirectory(string)"/> flickered).
    /// </summary>
    private async Task<string> CreateDirectoryAsync(BuildOutputWatcher watcher, params string[] names)
    {
        var path = _folder.Path;
        foreach (var name in names)
        {
            path = Path.Combine(path, name);
            var level = path;
            await HandledAsync(watcher, level, () => Task.FromResult(Directory.CreateDirectory(level)));
        }

        return path;
    }

    private static async Task HandledAsync(BuildOutputWatcher watcher, string path, Func<Task> change)
    {
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnHandled(string file)
        {
            if (string.Equals(file, path, StringComparison.OrdinalIgnoreCase))
            {
                handled.TrySetResult();
            }
        }

        watcher.Handled += OnHandled;
        try
        {
            await change();
            await handled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally
        {
            watcher.Handled -= OnHandled;
        }
    }

    /// <summary>
    /// Moves the clock on until the watcher reported: a later event of the same write may move the end of the quiet period
    /// while the clock moves on (as a slow write would with the system clock).
    /// </summary>
    private async Task ReportedAsync()
    {
        for (var waited = 0; Reports == 0; waited += 20)
        {
            Assert.True(waited < 10_000, "The watcher did not report.");
            _time.Advance(Quiet);
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Waits until no file event came for a while: what one write reports has arrived.</summary>
    private static async Task SettledAsync(BuildOutputWatcher watcher)
    {
        for (var (seen, still) = (watcher.Seen, 0); still < 5; await Task.Delay(20, Ct))
        {
            (seen, still) = watcher.Seen == seen ? (seen, still + 1) : (watcher.Seen, 0);
        }
    }

    [Fact]
    public async Task A_build_writing_many_files_is_reported_once_after_it_finished()
    {
        using var watcher = Watch();

        foreach (var name in new[] { "Shop.Entities.dll", "Shop.Data.dll", "Shop.Data.pdb", "Shop.Data.deps.json" })
        {
            await WriteAsync(watcher, Path.Combine(_folder.Path, name));
            _time.Advance(Quiet / 2); // the next file comes before the quiet period ends
        }

        Assert.Equal(0, Reports);
        await SettledAsync(watcher);
        await ReportedAsync();
        _time.Advance(Quiet * 3);
        Assert.Equal(1, Reports);
    }

    [Fact]
    public async Task Without_an_output_only_a_deps_json_counts()
    {
        using var watcher = Watch(depsOnly: true);

        var obj = await CreateDirectoryAsync(watcher, "obj");
        await WriteAsync(watcher, Path.Combine(obj, "Shop.Data.AssemblyInfo.cs"));
        _time.Advance(Quiet * 3);
        Assert.Equal(0, Reports);

        var bin = await CreateDirectoryAsync(watcher, "bin", "Debug", "net8.0");
        await WriteAsync(watcher, Path.Combine(bin, "Shop.Data.deps.json"));
        await ReportedAsync();
        Assert.Equal(1, Reports);
    }

    [Fact]
    public async Task Nothing_is_reported_after_dispose()
    {
        var watcher = Watch();
        await WriteAsync(watcher, Path.Combine(_folder.Path, "Shop.Data.dll"));
        watcher.Dispose();

        _time.Advance(Quiet * 3);

        Assert.Equal(0, Reports);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS1: a watcher that failed is replaced at the next load – but not one that failed at once, on a
    /// share that refuses to watch: every new one would fail too, and the model be read again every few seconds.
    /// </summary>
    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, true)]
    [InlineData(false, 60, true)]
    public async Task A_watcher_that_worked_before_it_failed_needs_replacing(bool afterAnEvent, int afterSeconds, bool replace)
    {
        using var watcher = Watch();
        if (afterAnEvent)
        {
            await WriteAsync(watcher, Path.Combine(_folder.Path, "Shop.Data.dll"));
        }

        _time.Advance(TimeSpan.FromSeconds(afterSeconds));
        Assert.False(watcher.NeedsReplacing);

        watcher.OnBroken();

        Assert.Equal(replace, watcher.NeedsReplacing);
        await ReportedAsync(); // something changed in any case
    }
}
