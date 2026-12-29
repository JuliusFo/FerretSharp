using FerretSharp.Core.IO;

namespace FerretSharp.Core.Workspaces;

/// <summary>
/// A history kept in one file per connection (<c>{directory}\{id}.json</c>), newest first: the SQL editor's statements
/// (<see cref="SqlHistoryStore"/>) and the conditions of table tabs (<see cref="ConditionHistoryStore"/>, WP-79). A file that
/// cannot be read for the moment (locked) or comes from a newer FerretSharp is not overwritten – a new entry is then only
/// returned, not stored. A broken one is kept as a copy (<c>….json.bad-…</c>) before a new history replaces it (R5b).
/// </summary>
public abstract class HistoryFileStore<TEntry>(string directory, int fileVersion)
    where TEntry : class
{
    private readonly FileGate _gate = new();

    /// <summary>Connections deleted in this run: an entry that comes after it must not bring their file back. Used inside the gate.</summary>
    private readonly HashSet<Guid> _deleted = [];

    public string Directory { get; } = directory;

    /// <summary>Called off the caller's thread before an entry is added: tests play a share that does not answer.</summary>
    internal Func<Task>? Adding { get; set; }

    /// <summary>Newest first; empty if there is none or the file cannot be read.</summary>
    public Task<IReadOnlyList<TEntry>> LoadAsync(Guid connectionId, CancellationToken cancellationToken) =>
        _gate.ReadAsync(async () => (await ReadAsync(connectionId, cancellationToken)).Entries, cancellationToken);

    /// <summary>As <see cref="LoadAsync"/>, for who tells "none" from "not known" (review WP-120, K8).</summary>
    /// <returns>Known is false if there is a file that cannot be read now, or a newer FerretSharp's.</returns>
    public Task<(IReadOnlyList<TEntry> Entries, bool Known)> TryLoadAsync(Guid connectionId, CancellationToken cancellationToken) =>
        _gate.ReadAsync(async () => await ReadAsync(connectionId, cancellationToken) is var (entries, write) ? (entries, write != Write.No) : default, cancellationToken);

    /// <param name="each">What every entry becomes before it is written, also those already there; null: they stay.</param>
    /// <returns>The history with the new entry, stored if the file allows it.</returns>
    public Task<IReadOnlyList<TEntry>> AddAsync(Guid connectionId, TEntry entry, CancellationToken cancellationToken, Func<TEntry, TEntry>? each = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _gate.SaveAsync(async () => (await AddToFileAsync(connectionId, entry, each, cancellationToken)).Entries, cancellationToken);
    }

    /// <summary>As <see cref="AddAsync"/>, for who has to know whether the file holds the entry now (WP-120).</summary>
    /// <returns>
    /// False if it does not: locked for the moment, or a newer FerretSharp's. True for a connection deleted meanwhile: there is nothing to keep
    /// it for (deep review 3.86.0 schema-objects, A13).
    /// </returns>
    public Task<bool> TryAddAsync(Guid connectionId, TEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _gate.SaveAsync(async () => _deleted.Contains(connectionId) || (await AddToFileAsync(connectionId, entry, null, cancellationToken)).Stored, cancellationToken);
    }

    private async Task<(IReadOnlyList<TEntry> Entries, bool Stored)> AddToFileAsync(Guid connectionId, TEntry entry, Func<TEntry, TEntry>? each, CancellationToken cancellationToken)
    {
        if (Adding is { } hold)
        {
            await hold();
        }

        var (stored, write) = await ReadAsync(connectionId, cancellationToken);
        var canWrite = !_deleted.Contains(connectionId) && write switch
        {
            Write.Create or Write.Replace => true,
            Write.AfterCopy => TryKeepCopy(FileOf(connectionId)),
            _ => false,
        };
        var entries = stored.ToList();
        Add(entries, entry);
        if (each is not null)
        {
            entries = [.. entries.Select(each)];
        }

        if (canWrite)
        {
            var (path, file) = (FileOf(connectionId), new HistoryFile(fileVersion, entries));
            await (write == Write.Create
                ? AtomicJsonFile.CreateAsync(path, file, JsonFiles.Options, cancellationToken)
                : AtomicJsonFile.WriteAsync(path, file, JsonFiles.Options, cancellationToken));
        }

        return (entries, canWrite);
    }

    /// <summary>Puts <paramref name="entry"/> into <paramref name="entries"/> (newest first) and drops what is too old.</summary>
    protected abstract void Add(List<TEntry> entries, TEntry entry);

    /// <summary>
    /// Removes a connection's history (the connection was deleted), after the entries already on their way: one of them wrote the file
    /// anew (code review 6).
    /// </summary>
    /// <returns>What stays: the file if it could not be removed, and the copies of broken ones, which nobody else mentions.</returns>
    public Task<IReadOnlyList<string>> DeleteAsync(Guid connectionId, CancellationToken cancellationToken) =>
        _gate.SaveAsync(() =>
        {
            _deleted.Add(connectionId);
            var path = FileOf(connectionId);
            IReadOnlyList<string> left;
            try
            {
                File.Delete(path);
                left = System.IO.Directory.GetFiles(Directory, Path.GetFileName(path) + ".bad-*");
            }
            catch (DirectoryNotFoundException)
            {
                left = [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left = [path];
            }

            return Task.FromResult(left);
        }, cancellationToken);

    /// <summary>
    /// The connection is there again: deleted here and saved once more from a dialog still open in another window, it got no history
    /// until the app was restarted, without a word (code review 9). After a deletion still on its way.
    /// </summary>
    public Task AllowAsync(Guid connectionId, CancellationToken cancellationToken) =>
        _gate.ReadAsync(() => Task.FromResult(_deleted.Remove(connectionId)), cancellationToken);

    /// <summary>Whether a new history may replace the file.</summary>
    private enum Write
    {
        /// <summary>There is none.</summary>
        Create,
        Replace,

        /// <summary>A broken history is no reason to stop working: kept as a copy, then a new file.</summary>
        AfterCopy,

        /// <summary>Locked for the moment (virus scanner, backup) – the next entry tries again – or a newer FerretSharp's history.</summary>
        No,
    }

    private async Task<(IReadOnlyList<TEntry> Entries, Write Write)> ReadAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<HistoryFile>(FileOf(connectionId), fileVersion, JsonFiles.Options, cancellationToken);
        return read.State switch
        {
            JsonFileState.Missing => ([], Write.Create),
            JsonFileState.Ok when read.Version == fileVersion => (Normalize((read.Document!.Entries ?? []).OfType<TEntry>()), Write.Replace), // null by hand (A6)
            JsonFileState.Ok or JsonFileState.Empty or JsonFileState.Broken => ([], Write.AfterCopy), // no version or an unknown one, null, no JSON
            _ => ([], Write.No),
        };
    }

    /// <summary>The entries as read, without those a file edited by hand made unusable.</summary>
    protected virtual IReadOnlyList<TEntry> Normalize(IEnumerable<TEntry> entries) => entries.ToList();

    private static bool TryKeepCopy(string path)
    {
        try
        {
            VersionedJsonFile.KeepCopy(path, DateTimeOffset.Now);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // without a copy the file stays; the entry is only shown
        }
    }

    private string FileOf(Guid connectionId) => Path.Combine(Directory, connectionId.ToString("D") + ".json");

    private sealed record HistoryFile(int Version, IReadOnlyList<TEntry?>? Entries);
}
