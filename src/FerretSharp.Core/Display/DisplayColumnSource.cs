using System.Globalization;
using System.Text.Json;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Display;

/// <summary>The display columns in use and where they come from.</summary>
/// <param name="Path">The file; it need not exist yet (the first marked column creates it).</param>
/// <param name="Error">Why the file cannot be used (unreadable, no valid JSON); the columns are then empty.</param>
/// <param name="ReadOnly">
/// Why the file is not written although it was read (a newer FerretSharp wrote it); null if it can be written.
/// </param>
public sealed record DisplayColumnLoad(DisplayColumns Columns, string Path, string? Error, string? ReadOnly = null)
{
    public bool Exists { get; init; }

    /// <summary>The same columns and problems (to skip a reload that changed nothing).</summary>
    public bool SameAs(DisplayColumnLoad other) =>
        Path == other.Path && Error == other.Error && ReadOnly == other.ReadOnly && Columns.SameAs(other.Columns);
}

/// <summary>
/// The display columns of the settings (WP-31, ADR 0022): the file <see cref="AppSettings.DisplayColumnsPath"/> names –
/// e.g. in the company's repository, so colleagues share them – or one in the data folder. Views read the last load
/// (<see cref="Current"/>, no file access on the UI thread); the file is read again when it changes on disk (a
/// <c>git pull</c>, seen by a watcher, and by a regular look for folders that cannot be watched), and
/// <see cref="Changed"/> fires. Marking a column reads the file again first and changes only that entry, so changes of
/// others are kept.
/// </summary>
public sealed class DisplayColumnSource : IDisposable
{
    /// <summary>How long a read of a file is reused without looking at it again (the settings page asks while it renders).</summary>
    public static readonly TimeSpan Fresh = CachedFileRead<DisplayColumnLoad>.Fresh;

    /// <summary>Changes on disk come in bursts (write to a temporary file, move it): reported once after this pause.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    /// <summary>How often the file is looked at besides the watcher (shares that cannot be watched, a watcher that broke).</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    private readonly AppSettingsService _settings;
    private readonly string _defaultPath;
    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();

    /// <summary>Looks at the file begun, and the latest of them that was reported (watcher, poll, settings, writes): never an older read last.</summary>
    private int _asked;
    private int _taken;

    /// <summary>1 while the poll waits for the file: behind a silent VPN each poll would take a pool thread more.</summary>
    private int _polling;

    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly QuietTimer _quiet;
    private readonly Timer? _poll;
    private readonly CachedFileRead<DisplayColumnLoad> _file;
    private (string Path, bool Enabled, DisplayColumnLoad Load) _reported;
    private FileSystemWatcher? _watcher;
    private bool _disposed;

    /// <param name="defaultPath">The file in the data folder (<see cref="AppPaths.DisplayColumnsFile"/>).</param>
    /// <param name="watch">Watch and poll the file for changes on disk (off in tests that call <see cref="Reload"/>).</param>
    public DisplayColumnSource(AppSettingsService settings, string defaultPath, TimeProvider? clock = null, bool watch = true)
    {
        _settings = settings;
        _defaultPath = defaultPath;
        _clock = clock ?? TimeProvider.System;
        _file = new(Read, Unreadable, _clock);
        _quiet = new QuietTimer(Quiet, Reload, _clock);
        _file.Changed += Report; // a file on a share answered late
        var first = (PathOf(settings.Current), settings.Current.ShowDisplayNames, Load(PathOf(settings.Current)));
        lock (_lock)
        {
            _reported = _taken == 0 ? first : _reported;
        }

        Watching = watch;
        if (watch)
        {
            StartWatching(_reported.Path);
            _poll = new Timer(_ => Poll(), null, PollInterval, PollInterval);
        }

        _settings.Changed += OnSettingsChanged;
    }

    /// <inheritdoc cref="CachedFileRead{T}.Looking"/>
    internal Action? Looking
    {
        set => _file.Looking = value;
    }

    /// <summary>Called on the watching thread before a folder is looked at, with its path: tests play a silent share.</summary>
    internal Action<string>? LookingAtFolder { get; set; }

    /// <summary>The folder watched now; null if none (tests).</summary>
    internal string? WatchedFolder
    {
        get
        {
            lock (_lock)
            {
                return _watcher?.Path;
            }
        }
    }

    private bool Watching { get; }

    /// <summary>
    /// The file, the setting to show names or the path changed (not for a look at the file that found nothing new). May
    /// fire on a background thread.
    /// </summary>
    public event Action? Changed;

    /// <summary>Changes whenever <see cref="Changed"/> fires.</summary>
    public int Version { get; private set; }

    /// <summary>Names beside foreign key values are shown at all (the setting).</summary>
    public bool Enabled => _settings.Current.ShowDisplayNames;

    /// <summary>The display columns as last read – no file access (views ask while they render).</summary>
    public DisplayColumnLoad Current()
    {
        lock (_lock)
        {
            return _reported.Load;
        }
    }

    /// <summary>The columns shown beside foreign keys: none if the setting is off.</summary>
    public DisplayColumns Shown => Enabled ? Current().Columns : DisplayColumns.Empty;

    /// <summary>
    /// The file at <paramref name="path"/>, read now unless read within <see cref="Fresh"/> (the settings page checks a path
    /// before it is saved); empty = data folder.
    /// </summary>
    public DisplayColumnLoad Load(string? path) => _file.Get(Resolve(path));

    /// <summary>
    /// Makes <paramref name="column"/> the only display column of a table (by name, without owner), or removes the table's
    /// display columns with <paramref name="column"/> null. Reads the file again first, so entries others changed meanwhile
    /// are kept.
    /// </summary>
    /// <exception cref="RefusedException">The file cannot be read, is no valid JSON, comes from a newer FerretSharp or cannot be written.</exception>
    public Task SetAsync(string table, string? column, CancellationToken cancellationToken) =>
        ChangeAsync(columns => columns.With(table, column is null ? [] : [column]), cancellationToken);

    /// <summary>Appends <paramref name="column"/> to the display columns of a table (WP-65); as <see cref="SetAsync"/>.</summary>
    /// <exception cref="RefusedException">As for <see cref="SetAsync"/>.</exception>
    public Task AddAsync(string table, string column, CancellationToken cancellationToken) =>
        ChangeAsync(columns => columns.Adding(table, column), cancellationToken);

    /// <summary>Removes <paramref name="column"/> from the display columns of a table (WP-65); as <see cref="SetAsync"/>.</summary>
    /// <exception cref="RefusedException">As for <see cref="SetAsync"/>.</exception>
    public Task RemoveAsync(string table, string column, CancellationToken cancellationToken) =>
        ChangeAsync(columns => columns.Removing(table, column), cancellationToken);

    /// <summary>Changes the columns as read from the file just now and writes them back.</summary>
    private async Task ChangeAsync(Func<DisplayColumns, DisplayColumns> change, CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(cancellationToken);
        try
        {
            var path = PathOf(_settings.Current);
            DisplayColumnDocument? found;
            try
            {
                // One read: the document written back is the one the change is based on.
                found = await Task.Run(() => ReadDocument(path), cancellationToken);
            }
            catch (JsonException ex)
            {
                throw new RefusedException(TextFormat.Format(DisplayText.FileInvalid, path, ex.Message), ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new RefusedException(TextFormat.Format(DisplayText.FileUnreadable, path, ex.Message), ex);
            }

            var document = found ?? new DisplayColumnDocument();
            if (NewerVersion(path, document) is { } readOnly)
            {
                throw new RefusedException(readOnly);
            }

            document.Set(change(document.Columns()));
            try
            {
                // The file may lie in the company's repository: never through a file of a fixed temporary name (review WP-77).
                await (found is null
                    ? AtomicJsonFile.CreateInUserFolderAsync(path, document, DisplayColumnDocument.Options, cancellationToken)
                    : AtomicJsonFile.WriteInUserFolderAsync(path, document, DisplayColumnDocument.Options, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new RefusedException(TextFormat.Format(DisplayText.FileNotWritten, path, ex.Message), ex);
            }

            if (Watching && WatchedFolder is null)
            {
                StartWatching(path); // the folder may have been created just now
            }
        }
        finally
        {
            _writing.Release();
        }

        await Task.Run(Reload, CancellationToken.None); // waits for the file, which the UI thread would not
    }

    /// <summary>Reads the file again and reports a change (the watcher calls it; tests too).</summary>
    public void Reload()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _file.Forget();
        }

        Report();
    }

    private void OnSettingsChanged()
    {
        var path = PathOf(_settings.Current);
        bool moved;
        lock (_lock)
        {
            moved = path != _reported.Path;
            if (!moved && _settings.Current.ShowDisplayNames == _reported.Enabled)
            {
                return; // another setting
            }
        }

        if (moved && Watching)
        {
            StartWatching(path);
        }

        Report();
    }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) == 1)
        {
            return;
        }

        try
        {
            Report();
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    /// <summary>
    /// Looks at the file and raises <see cref="Changed"/> if what views show differs from what was last reported. A slower, older
    /// read never replaces a newer one. The file is read outside any lock: the poll, stuck behind a silent VPN, held up the UI
    /// thread at the next change of any setting (second code review of R19, 4).
    /// </summary>
    private void Report()
    {
        var asked = Interlocked.Increment(ref _asked);
        var path = PathOf(_settings.Current);
        var enabled = _settings.Current.ShowDisplayNames;
        var load = Load(path);
        bool changed;
        lock (_lock)
        {
            changed = !_disposed && asked > _taken && !(_reported.Path == path && _reported.Enabled == enabled && _reported.Load.SameAs(load));
            _taken = Math.Max(_taken, asked);
            if (changed)
            {
                _reported = (path, enabled, load);
                Version++;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private string PathOf(AppSettings settings) => Resolve(settings.DisplayColumnsPath);

    private string Resolve(string? path) => string.IsNullOrWhiteSpace(path) ? _defaultPath : path.Trim();

    /// <summary>The file, parsed; only a successful read is reused while the file is unchanged.</summary>
    private FileRead<DisplayColumnLoad> Read(string path, FileInfo file)
    {
        try
        {
            if (ReadDocument(path) is not { } document)
            {
                return new(new DisplayColumnLoad(DisplayColumns.Empty, path, null));
            }
            return new(new DisplayColumnLoad(document.Columns(), path, null, NewerVersion(path, document)) { Exists = true });
        }
        catch (JsonException ex)
        {
            return new(new DisplayColumnLoad(DisplayColumns.Empty, path, TextFormat.Format(DisplayText.FileInvalid, path, ex.Message)) { Exists = true }, Reuse: false);
        }
    }

    private DisplayColumnLoad Unreadable(string path, Exception ex) =>
        new(DisplayColumns.Empty, path, TextFormat.Format(DisplayText.FileUnreadable, path, ex.Message));

    private static string? NewerVersion(string path, DisplayColumnDocument document) =>
        document.Version > DisplayColumnDocument.CurrentVersion
            ? TextFormat.Format(DisplayText.FileNewerVersion, path, document.Version.ToString(CultureInfo.InvariantCulture))
            : null;

    /// <summary>The document; null only if opening the file says that there is none (review 3.84.0 saved-state, GS1).</summary>
    /// <exception cref="JsonException">No valid JSON (or not the expected shape).</exception>
    /// <exception cref="IOException">Also for a file larger than <see cref="CachedFileRead{T}.MaxBytes"/>.</exception>
    private static DisplayColumnDocument? ReadDocument(string path)
    {
        PathInput.RequireFull(path);
        string text;
        try
        {
            using var stream = SharedFile.OpenRead(path);
            if (stream.Length > CachedFileRead<DisplayColumnLoad>.MaxBytes)
            {
                throw CachedFileRead<DisplayColumnLoad>.TooLarge(); // also when a change reads it (review of R8)
            }

            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return (string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<DisplayColumnDocument>(text, DisplayColumnDocument.Options)) ?? new DisplayColumnDocument();
    }

    /// <summary>
    /// <see cref="Watch"/> on the pool: whether the folder exists, a share behind a silent VPN answers after its timeout, and the UI
    /// thread stood still that long when the setting was saved (code review of R19).
    /// </summary>
    private void StartWatching(string path) => _ = Task.Run(() => Watch(path));

    /// <summary>
    /// Watches the folder of <paramref name="path"/> for changes of the file; a folder that is missing is not watched. Waits for the
    /// share: never on the UI thread.
    /// </summary>
    internal void Watch(string path)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            var directory = System.IO.Path.GetDirectoryName(full);
            if (directory is not null)
            {
                LookingAtFolder?.Invoke(directory);
            }

            if (directory is not null && Directory.Exists(directory))
            {
                // Broken (a share that went away, a buffer overflow): watch anew (the poll covers the time until then).
                watcher = FileWatch.Create(directory, System.IO.Path.GetFileName(full), subdirectories: false, _ => _quiet.Touch(), () =>
                {
                    _quiet.Touch();
                    Watch(PathOf(_settings.Current));
                });
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            watcher = null; // a share that cannot be watched: the poll still sees changes
        }

        FileSystemWatcher? old;
        lock (_lock)
        {
            if (_disposed || PathOf(_settings.Current) != path)
            {
                old = watcher; // the setting names another file by now, whose own look may have ended first
                watcher = null;
            }
            else
            {
                (old, _watcher) = (_watcher, watcher);
            }
        }

        old?.Dispose();
        if (watcher is not null)
        {
            Reload(); // what changed between the last read and the first event
        }
    }

    public void Dispose()
    {
        FileSystemWatcher? watcher;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            (watcher, _watcher) = (_watcher, null);
        }

        _settings.Changed -= OnSettingsChanged;
        watcher?.Dispose();
        _quiet.Dispose();
        _poll?.Dispose();
        _writing.Dispose();
    }
}
