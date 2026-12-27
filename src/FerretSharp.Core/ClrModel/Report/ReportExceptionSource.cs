using System.Globalization;
using System.Text.Json;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;

namespace FerretSharp.Core.ClrModel;

/// <summary>The exceptions of the report in use and where they come from.</summary>
/// <param name="Path">The file; it need not exist yet (the first exception creates it).</param>
/// <param name="Error">Why the file cannot be used (unreadable, no valid JSON); the exceptions are then empty.</param>
/// <param name="ReadOnly">Why the file is not written although it was read (a newer FerretSharp wrote it); null if it can be.</param>
public sealed record ReportExceptionLoad(ReportExceptions Exceptions, string Path, string? Error, string? ReadOnly = null)
{
    public bool Exists { get; init; }

    /// <summary>The group whose file it is (<see cref="AppSettings.ReportExceptionsGroups"/>); null for the global one.</summary>
    public string? Group { get; init; }

    /// <summary>The path is the one in the data folder (no file set).</summary>
    public bool IsDefault { get; init; }
}

/// <summary>
/// The exceptions file of the report (WP-72, ADR 0042) for a connection: its group's file, else the one of the settings,
/// else <c>report-exceptions.json</c> in the data folder – set like the audit template, so each group of systems can share
/// its own through a repository. Read again when it changed on disk (the report asks while it renders,
/// <see cref="CachedFileRead{T}"/>); adding or removing an exception reads the file again first and changes only that entry,
/// so changes of others are kept. Same rules as the display columns file (ADR 0022): invalid JSON is reported and never
/// overwritten, a file of a newer version only read.
/// </summary>
public sealed class ReportExceptionSource(AppSettingsService settings, string defaultPath, TimeProvider? clock = null)
{
    private readonly CachedFileRead<ReportExceptionLoad> _file = new(Read, Unreadable, clock);
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <inheritdoc cref="CachedFileRead{T}.Looking"/>
    internal Action? Looking
    {
        set => _file.Looking = value;
    }

    /// <summary>A file answered late (<see cref="CachedFileRead{T}.Changed"/>): ask again. Raised on a pool thread.</summary>
    public event Action? Changed
    {
        add => _file.Changed += value;
        remove => _file.Changed -= value;
    }

    /// <summary>The exceptions for <paramref name="profile"/>; null for no connection (the global or default file).</summary>
    public ReportExceptionLoad For(ConnectionProfile? profile)
    {
        var current = settings.Current;
        if (ConnectionSearch.GroupEntry(current.ReportExceptionsGroups, profile?.Group) is { } entry)
        {
            return Load(entry.Value) with { Group = entry.Key };
        }

        return Load(current.ReportExceptionsPath);
    }

    /// <summary>The file at <paramref name="path"/> (the settings page checks a path before it is saved); empty = data folder.</summary>
    public ReportExceptionLoad Load(string? path) =>
        string.IsNullOrWhiteSpace(path) ? _file.Get(defaultPath) with { IsDefault = true } : _file.Get(path.Trim());

    /// <summary>Adds or replaces the exception for a table name or pattern in the file of <paramref name="profile"/>.</summary>
    /// <exception cref="RefusedException">The file cannot be read, is no valid JSON, comes from a newer FerretSharp or cannot be written.</exception>
    public Task SetAsync(ConnectionProfile? profile, string tableOrPattern, string? reason, CancellationToken cancellationToken) =>
        ChangeAsync(profile, document => document.Set(tableOrPattern, reason), cancellationToken);

    /// <summary>Removes the exception written exactly so (case ignored); as <see cref="SetAsync"/>.</summary>
    /// <exception cref="RefusedException">As for <see cref="SetAsync"/>.</exception>
    public Task RemoveAsync(ConnectionProfile? profile, string tableOrPattern, CancellationToken cancellationToken) =>
        ChangeAsync(profile, document => document.Remove(tableOrPattern), cancellationToken);

    private async Task ChangeAsync(ConnectionProfile? profile, Action<ReportExceptionDocument> change, CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(cancellationToken);
        try
        {
            var path = For(profile).Path;
            ReportExceptionDocument? found;
            try
            {
                // One read: the document written back is the one the change is based on.
                found = await Task.Run(() => ReadDocument(path), cancellationToken);
            }
            catch (JsonException ex)
            {
                throw new RefusedException(TextFormat.Format(ClrModelText.ReportExceptionsInvalid, path, ex.Message), ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new RefusedException(TextFormat.Format(ClrModelText.ReportExceptionsUnreadable, path, ex.Message), ex);
            }

            var document = found ?? new ReportExceptionDocument();
            if (NewerVersion(path, document) is { } readOnly)
            {
                throw new RefusedException(readOnly);
            }

            change(document);
            try
            {
                // The file may lie in the company's repository: never through a file of a fixed temporary name (review WP-77).
                await (found is null
                    ? AtomicJsonFile.CreateInUserFolderAsync(path, document, ReportExceptionDocument.Options, cancellationToken)
                    : AtomicJsonFile.WriteInUserFolderAsync(path, document, ReportExceptionDocument.Options, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new RefusedException(TextFormat.Format(ClrModelText.ReportExceptionsNotWritten, path, ex.Message), ex);
            }
        }
        finally
        {
            _writing.Release();
        }

        _file.Forget();
        await Task.Run(() => For(profile), CancellationToken.None); // the page asks while it renders, and does not wait for a slow share
    }

    /// <summary>The file, parsed; only a successful read is reused while the file is unchanged.</summary>
    private static FileRead<ReportExceptionLoad> Read(string path, FileInfo file)
    {
        try
        {
            if (ReadDocument(path) is not { } document)
            {
                return new(new ReportExceptionLoad(ReportExceptions.Empty, path, null));
            }
            return new(new ReportExceptionLoad(document.Exceptions(), path, null, NewerVersion(path, document)) { Exists = true });
        }
        catch (JsonException ex)
        {
            return new(new ReportExceptionLoad(ReportExceptions.Empty, path, TextFormat.Format(ClrModelText.ReportExceptionsInvalid, path, ex.Message)) { Exists = true }, Reuse: false);
        }
    }

    private static ReportExceptionLoad Unreadable(string path, Exception ex) =>
        new(ReportExceptions.Empty, path, TextFormat.Format(ClrModelText.ReportExceptionsUnreadable, path, ex.Message));

    private static string? NewerVersion(string path, ReportExceptionDocument document) =>
        document.Version > ReportExceptionDocument.CurrentVersion
            ? TextFormat.Format(ClrModelText.ReportExceptionsNewerVersion, path, document.Version.ToString(CultureInfo.InvariantCulture))
            : null;

    /// <summary>The document; null only if opening the file says that there is none (review 3.84.0 saved-state, GS1).</summary>
    /// <exception cref="JsonException">No valid JSON (or not the expected shape).</exception>
    /// <exception cref="IOException">Also for a file larger than <see cref="CachedFileRead{T}.MaxBytes"/>.</exception>
    private static ReportExceptionDocument? ReadDocument(string path)
    {
        PathInput.RequireFull(path);
        string text;
        try
        {
            using var stream = SharedFile.OpenRead(path);
            if (stream.Length > CachedFileRead<ReportExceptionLoad>.MaxBytes)
            {
                throw CachedFileRead<ReportExceptionLoad>.TooLarge();
            }

            using var reader = new StreamReader(stream);
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return (string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<ReportExceptionDocument>(text, ReportExceptionDocument.Options)) ?? new ReportExceptionDocument();
    }
}
