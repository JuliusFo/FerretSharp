using FerretSharp.Core.Resources;

namespace FerretSharp.Core.IO;

/// <summary>What reading a file gave, and whether it may be reused while the file is unchanged.</summary>
/// <param name="Reuse">False for a read that failed (a file locked for a moment): tried again at the next look.</param>
public readonly record struct FileRead<T>(T Value, bool Reuse = true);

/// <summary>
/// A file that is read again only when it changed (the audit template, the display columns file): within
/// <see cref="Fresh"/> after a look the last result comes back without touching the disk – views ask while they render, and
/// a file on a share over VPN must not stall the UI thread each time; after that the file's time and length decide. R5b:
/// before, a copy each, and the audit template kept a failed read until the file changed. Each path is kept on its own
/// (WP-51: the audit templates of several groups are asked for in turn).
/// </summary>
/// <remarks>
/// On the UI thread a look goes to the pool and is waited for no longer than <see cref="Patience"/>: behind a silent VPN
/// <c>File.Exists</c> on a share answers after the SMB timeout, and every window stood still that long – again after each
/// <see cref="Fresh"/>, for the audit template at every filter and sort of any table (review 3.83.0 schema-compare-audit, A36).
/// Until the answer is there the last result counts, and <see cref="Changed"/> says when it came late.
/// </remarks>
/// <param name="read">Reads the file at the path as given, also when it does not exist (<see cref="FileInfo.Exists"/> false).</param>
/// <param name="unreadable">The result when the file cannot even be looked at or read (I/O, access, an invalid path).</param>
public sealed class CachedFileRead<T>(Func<string, FileInfo, FileRead<T>> read, Func<string, Exception, T> unreadable, TimeProvider? clock = null)
{
    /// <summary>How long a look is used without looking at the file again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);

    /// <summary>How long the UI thread waits for a look; a file on a disk answers in a millisecond.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(100);

    /// <summary>A look the UI thread did not wait for has ended: ask again. Raised on a pool thread.</summary>
    public event Action? Changed;

    internal void Answered() => Changed?.Invoke();

    /// <summary>Called on the reading thread before a file is looked at: tests play a slow share.</summary>
    internal Action? Looking { get; set; }

    /// <summary>Looks on the pool that have not ended, by path.</summary>
    private readonly Dictionary<string, Task<T>> _looking = new(StringComparer.Ordinal);

    /// <summary>Counted up by <see cref="Forget"/>: a look begun before does not count as the file of now.</summary>
    private int _written;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _lock = new();

    /// <summary>Paths kept at most; the one looked at longest ago goes first.</summary>
    internal const int MaxPaths = 32;

    /// <summary>A larger file is not read (a template or a list of names is a few kilobytes).</summary>
    public const long MaxBytes = 4L * 1024 * 1024;

    /// <summary>
    /// What a file larger than <see cref="MaxBytes"/> gives – also for a read that changes the file and writes it back
    /// (display columns, review of R8: that read was not limited).
    /// </summary>
    public static IOException TooLarge() => new(TextFormat.Format(CoreText.FileTooLarge, MaxBytes / (1024 * 1024)));

    private readonly Dictionary<string, (DateTime Written, long Length, T Value, bool Reuse, DateTimeOffset Checked)> _cached = new(StringComparer.Ordinal);

    /// <summary>The file at <paramref name="path"/>: the last result if looked at within <see cref="Fresh"/> or unchanged since.</summary>
    public T Get(string path)
    {
        lock (_lock)
        {
            if (_cached.TryGetValue(path, out var recent) && _clock.GetUtcNow() - recent.Checked < Fresh)
            {
                return recent.Value;
            }
        }

        return SynchronizationContext.Current is null ? Look(path) : LookFromUi(path);
    }

    private T LookFromUi(string path)
    {
        Task<T>? look;
        bool started;
        lock (_lock)
        {
            started = !_looking.TryGetValue(path, out look);
            look = _looking[path] = look ?? Task.Run(() => Look(path));
        }

        // Waited for once: while it hangs, the others take what is known.
        if (look.IsCompleted || started && look.Wait(Patience))
        {
            Ended(look);
            return look.Result;
        }

        if (started)
        {
            _ = look.ContinueWith(_ =>
            {
                Ended(look);
                Answered();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        lock (_lock)
        {
            return _cached.TryGetValue(path, out var last) ? last.Value : unreadable(path, new IOException(CoreText.FileNotAnswering));
        }

        void Ended(Task<T> ended)
        {
            lock (_lock)
            {
                if (_looking.TryGetValue(path, out var now) && ReferenceEquals(now, ended))
                {
                    _looking.Remove(path);
                }
            }
        }
    }

    private T Look(string path)
    {
        var (written, length) = (default(DateTime), -1L);
        var begun = Volatile.Read(ref _written);
        FileRead<T> result;
        try
        {
            PathInput.RequireFull(path);
            Looking?.Invoke();
            var file = new FileInfo(path);
            if (file.Exists)
            {
                (written, length) = (file.LastWriteTimeUtc, file.Length);
            }

            lock (_lock)
            {
                if (begun == _written && _cached.TryGetValue(path, out var cached) && cached.Reuse && (cached.Written, cached.Length) == (written, length))
                {
                    _cached[path] = cached with { Checked = _clock.GetUtcNow() };
                    return cached.Value;
                }
            }

            // Files others write into a shared repository: a huge one (an export saved under the wrong name) was read whole
            // on every change, by the watcher and the poll alike (review 3.54.0, A12). Kept while unchanged.
            result = length > MaxBytes
                ? new FileRead<T>(unreadable(path, TooLarge()))
                : read(path, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            result = new FileRead<T>(unreadable(path, ex), Reuse: false);
        }

        lock (_lock)
        {
            if (!_cached.ContainsKey(path) && _cached.Count >= MaxPaths)
            {
                _cached.Remove(_cached.MinBy(e => e.Value.Checked).Key);
            }

            // Read before the file was written: no answer for now, only something to show if nothing else is known.
            if (begun == _written)
            {
                _cached[path] = (written, length, result.Value, result.Reuse, _clock.GetUtcNow());
            }
            else
            {
                _cached.TryAdd(path, (written, length, result.Value, false, default));
            }
        }

        return result.Value;
    }

    /// <summary>
    /// The next <see cref="Get"/> reads the files (after writing one). What was known stays for the UI thread, should that take
    /// longer than <see cref="Patience"/>: with nothing left, the display columns of a file on a slow share were gone after each
    /// change (code review of R19, 2).
    /// </summary>
    public void Forget()
    {
        lock (_lock)
        {
            _written++;
            _looking.Clear();
            foreach (var path in _cached.Keys.ToList())
            {
                _cached[path] = _cached[path] with { Reuse = false, Checked = default };
            }
        }
    }
}
