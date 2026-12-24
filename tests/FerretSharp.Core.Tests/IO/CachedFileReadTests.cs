using FerretSharp.Core.IO;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.IO;

/// <summary>R5b (review 3.31.0, B7): a file read again only when it changed – the audit template and the display columns file.</summary>
public sealed class CachedFileReadTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly FakeTimeProvider _clock = new();
    private int _reads;

    public void Dispose() => _folder.Dispose();

    private string File1 => _folder.Combine("file.txt");

    /// <summary>Reads the text; a text "locked" plays a file that cannot be read for a moment.</summary>
    private CachedFileRead<string> Cache() => new((_, file) =>
    {
        _reads++;
        if (!file.Exists)
        {
            return new FileRead<string>("missing");
        }

        var text = File.ReadAllText(file.FullName);
        return text == "locked" ? new FileRead<string>("unreadable", Reuse: false) : new FileRead<string>(text);
    }, (_, ex) => "error: " + ex.GetType().Name, _clock);

    private void Write(string text, DateTime written)
    {
        File.WriteAllText(File1, text);
        File.SetLastWriteTimeUtc(File1, written);
    }

    [Fact]
    public void Within_fresh_the_last_result_comes_back_without_looking()
    {
        var cache = Cache();
        Write("eins", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));
        Assert.Equal("eins", cache.Get(File1));

        Write("zwei", new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc));

        Assert.Equal("eins", cache.Get(File1));
        Assert.Equal(1, _reads);
    }

    [Fact]
    public void After_fresh_an_unchanged_file_is_not_read_again_a_changed_one_is()
    {
        var cache = Cache();
        Write("eins", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));
        cache.Get(File1);

        _clock.Advance(CachedFileRead<string>.Fresh);
        Assert.Equal("eins", cache.Get(File1));
        Assert.Equal(1, _reads);

        _clock.Advance(CachedFileRead<string>.Fresh);
        Write("zwei!", new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc));
        Assert.Equal("zwei!", cache.Get(File1));
        Assert.Equal(2, _reads);
    }

    /// <summary>C3: another text of the same length is another file (AUDIT_ → HISTO_).</summary>
    [Fact]
    public void A_change_of_the_same_length_is_read()
    {
        var cache = Cache();
        Write("eins", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));
        cache.Get(File1);
        _clock.Advance(CachedFileRead<string>.Fresh);
        Write("zwei", new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc));

        Assert.Equal("zwei", cache.Get(File1));
    }

    /// <summary>
    /// A36: a share behind a silent VPN. The UI thread waits a moment once, then takes what is known, and hears when the answer came.
    /// </summary>
    [Fact]
    public async Task The_ui_thread_does_not_wait_for_a_file_that_does_not_answer()
    {
        using var answers = new ManualResetEventSlim(true);
        var text = "eins";
        var cache = new CachedFileRead<string>((_, _) =>
        {
            answers.Wait(TestContext.Current.CancellationToken);
            return new FileRead<string>(text, Reuse: false);
        }, (_, ex) => "error: " + ex.Message, _clock);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cache.Changed += () => changed.TrySetResult();
        Assert.Equal("eins", cache.Get(File1)); // no UI thread: read here

        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            answers.Reset();
            text = "zwei";
            _clock.Advance(CachedFileRead<string>.Fresh);
            Assert.Equal("eins", cache.Get(File1)); // the last result
            Assert.Contains("antwortet noch nicht", cache.Get(_folder.Combine("other.txt")), StringComparison.Ordinal);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 20; i++)
            {
                Assert.Equal("eins", cache.Get(File1)); // renders meanwhile do not wait again
            }

            Assert.True(watch.Elapsed < 10 * CachedFileRead<string>.Patience, watch.Elapsed.ToString());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        answers.Set();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Task.Run(async () =>
        {
            for (var i = 0; i < 100 && cache.Get(File1) != "zwei"; i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }, TestContext.Current.CancellationToken);
        Assert.Equal("zwei", cache.Get(File1));
    }

    /// <summary>
    /// Code review of R19, 2: after writing the file nothing was known any more, and a slow share left the UI thread without display
    /// columns until the next poll. And a look begun before the write does not bring back the old text.
    /// </summary>
    [Fact]
    public async Task What_was_known_stays_after_a_write_until_the_file_answers()
    {
        using var answers = new ManualResetEventSlim(true);
        using var asked = new SemaphoreSlim(0);
        var text = "eins";
        var cache = new CachedFileRead<string>((_, _) =>
        {
            var now = text;
            asked.Release();
            answers.Wait(TestContext.Current.CancellationToken);
            return new FileRead<string>(now);
        }, (_, ex) => "error: " + ex.Message, _clock);
        Assert.Equal("eins", cache.Get(File1));
        await asked.WaitAsync(TestContext.Current.CancellationToken);

        answers.Reset();
        cache.Forget();
        var old = Task.Run(() => cache.Get(File1), TestContext.Current.CancellationToken); // reads "eins" and hangs
        await asked.WaitAsync(TestContext.Current.CancellationToken);
        text = "zwei";
        cache.Forget(); // written meanwhile
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            Assert.Equal("eins", cache.Get(File1)); // not "does not answer"
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        answers.Set();
        await old;
        Assert.Equal("zwei", await Task.Run(() => cache.Get(File1), TestContext.Current.CancellationToken));
    }

    /// <summary>The audit template kept a failed read until the file changed: a file locked for a moment stayed "unreadable".</summary>
    [Fact]
    public void A_failed_read_is_tried_again_at_the_next_look()
    {
        var cache = Cache();
        var written = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        Write("locked", written);
        Assert.Equal("unreadable", cache.Get(File1));

        Write("frei!!", written); // same time; the length is not what decides here
        _clock.Advance(CachedFileRead<string>.Fresh);

        Assert.Equal("frei!!", cache.Get(File1));
    }

    [Fact]
    public void A_missing_file_is_read_too_and_forget_reads_again()
    {
        var cache = Cache();
        Assert.Equal("missing", cache.Get(File1));

        Write("da", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));
        cache.Forget();

        Assert.Equal("da", cache.Get(File1));
    }

    /// <summary>WP-51: the audit templates of several groups are asked for in turn – each path keeps its own result.</summary>
    [Fact]
    public void Each_path_is_kept_on_its_own()
    {
        var cache = Cache();
        var other = _folder.Combine("other.txt");
        Write("eins", new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(other, "anders");

        Assert.Equal("eins", cache.Get(File1));
        Assert.Equal("anders", cache.Get(other));
        Assert.Equal("eins", cache.Get(File1));
        Assert.Equal("anders", cache.Get(other));
        Assert.Equal(2, _reads);
    }

    [Fact]
    public void The_path_looked_at_longest_ago_goes_first()
    {
        var cache = Cache();
        for (var i = 0; i <= CachedFileRead<string>.MaxPaths; i++)
        {
            cache.Get(_folder.Combine($"f{i}.txt"));
            _clock.Advance(TimeSpan.FromMilliseconds(1));
        }

        cache.Get(_folder.Combine($"f{CachedFileRead<string>.MaxPaths}.txt"));
        Assert.Equal(CachedFileRead<string>.MaxPaths + 1, _reads);
        cache.Get(_folder.Combine("f0.txt"));
        Assert.Equal(CachedFileRead<string>.MaxPaths + 2, _reads);
    }

    [Fact]
    public void A_path_that_cannot_be_looked_at_is_unreadable()
    {
        Assert.Equal("error: ArgumentException", Cache().Get("bad\0path"));
    }

    /// <summary>
    /// Review 3.54.0, A12: a huge file in the shared repository (an export saved under the wrong name) was read whole on
    /// every change; it is not read, and says why, until it changes.
    /// </summary>
    [Fact]
    public void A_file_beyond_the_limit_is_not_read()
    {
        var cache = Cache();
        using (var file = File.Create(File1))
        {
            file.SetLength(CachedFileRead<string>.MaxBytes + 1);
        }

        Assert.Equal("error: IOException", cache.Get(File1));
        _clock.Advance(CachedFileRead<string>.Fresh);
        Assert.Equal("error: IOException", cache.Get(File1));
        Assert.Equal(0, _reads);
    }}
