using System.Collections.Concurrent;
using System.Text.Json;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Workspaces;

/// <param name="Errors">Files that could not be read; they are skipped and left untouched.</param>
public sealed record WorkspaceLoadResult(IReadOnlyList<Workspace> Workspaces, IReadOnlyList<string> Errors);

public interface IWorkspaceStore
{
    /// <param name="waitForHeld">Reads a file another program holds again a few times; false takes what can be read now.</param>
    Task<WorkspaceLoadResult> LoadAsync(Guid connectionId, CancellationToken cancellationToken, bool waitForHeld = true);

    Task SaveAsync(Workspace workspace, CancellationToken cancellationToken);

    Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>Removes all workspaces of a deleted connection, each on its own.</summary>
    /// <returns>The files that could not be removed (held by another program).</returns>
    Task<IReadOnlyList<string>> DeleteForConnectionAsync(Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>One versioned JSON file per workspace (<c>workspaces/{id}.json</c>). Writes are atomic (temp file + move).</summary>
public sealed partial class WorkspaceStore(string directory) : IWorkspaceStore
{
    public const int CurrentVersion = 1;

    private readonly FileGate _gate = new();

    /// <summary>
    /// Files that stayed unreadable although they were waited for: read once at the next connect, not waited for again until they
    /// could be read.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _heldForLong = new(StringComparer.OrdinalIgnoreCase);

    public string DirectoryPath { get; } = directory;

    public async Task<WorkspaceLoadResult> LoadAsync(Guid connectionId, CancellationToken cancellationToken, bool waitForHeld = true)
    {
        var files = await _gate.ReadAsync(() => ReadAllAsync(cancellationToken, of: connectionId), cancellationToken);
        if (waitForHeld)
        {
            files = await WithoutHeldAsync(files, cancellationToken);
        }

        var workspaces = new List<Workspace>();
        var errors = new List<string>();
        foreach (var (_, document, error, owner, _) in files)
        {
            if (error is not null)
            {
                // Only this connection's files, and those whose connection is unknown (review 3.31.0, A41: a broken
                // file of one connection was reported on connecting to every other one).
                if (owner is null || owner == connectionId)
                {
                    errors.Add(error);
                }
            }
            else if (document!.Workspace.ConnectionId == connectionId)
            {
                workspaces.Add(document.Workspace);
            }
        }

        return new WorkspaceLoadResult(workspaces, errors);
    }

    public Task SaveAsync(Workspace workspace, CancellationToken cancellationToken) =>
        _gate.SaveAsync(
            () =>
            {
                _owners[PathOf(workspace.Id)] = workspace.ConnectionId;
                return AtomicJsonFile.WriteAsync(PathOf(workspace.Id), new WorkspaceDocument(CurrentVersion, workspace), JsonFiles.Options, cancellationToken);
            },
            cancellationToken);

    public Task DeleteAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        _gate.SaveAsync(() =>
        {
            File.Delete(PathOf(workspaceId));
            return Task.CompletedTask;
        }, cancellationToken);

    public async Task<IReadOnlyList<string>> DeleteForConnectionAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (left, held) = await DeleteForConnectionAsync(connectionId, () => ReadAllAsync(cancellationToken), cancellationToken);
        if (held.Count == 0)
        {
            return left;
        }

        // Held by another program, a file says neither whose it is nor can it go: it stayed without a word (code review 10).
        var again = await WithoutHeldAsync(held, cancellationToken);
        var (leftThen, heldThen) = await DeleteForConnectionAsync(connectionId, () => Task.FromResult(again), cancellationToken);
        return [.. left, .. leftThen, .. heldThen.Select(f => f.File)];
    }

    /// <returns>What stays, and apart from it the files held by another program that are or may be of this connection.</returns>
    private Task<(List<string> Left, List<StoredFile> Held)> DeleteForConnectionAsync(
        Guid connectionId, Func<Task<IReadOnlyList<StoredFile>>> read, CancellationToken cancellationToken) =>
        _gate.SaveAsync(async () =>
        {
            var (left, held) = (new List<string>(), new List<StoredFile>());
            foreach (var stored in await read())
            {
                var (file, document, _, owner, _) = stored;
                if (stored.IsHeld)
                {
                    if (!_owners.TryGetValue(file, out var known) || known == connectionId)
                    {
                        held.Add(stored);
                    }

                    continue;
                }

                try
                {
                    if (document?.Workspace.ConnectionId == connectionId)
                    {
                        File.Delete(file);
                    }
                    else if (owner == connectionId || file == DirectoryPath)
                    {
                        left.Add(file); // broken or of a newer version: kept, but said; so is a folder that cannot be listed
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left.Add(file); // the first one held kept all that came after it, and the histories (review 3.84.0 saved-state, GS7)
                }
            }

            return (left, held);
        }, cancellationToken);

    /// <summary>The connection of each file read or written in this run: one that is held now is not named for another connection.</summary>
    private readonly ConcurrentDictionary<string, Guid> _owners = new(StringComparer.OrdinalIgnoreCase);

    private string PathOf(Guid workspaceId) => Path.Combine(DirectoryPath, workspaceId.ToString("D") + ".json");

    /// <summary>How often and after how long a file another program holds is read again: a backup or virus scanner lets go soon.</summary>
    private const int Retries = 4;

    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);

    /// <summary>Called before each pause: tests count them.</summary>
    internal Action? Pausing { get; set; }

    /// <summary>
    /// Reads the files that are held again, a few times: held for a moment while connecting, a file left its workspace out until the next
    /// connect (review 3.84.0 saved-state, GS5). The pauses lie outside the gate, which all connections share, and a file that stays held
    /// is waited for once: six connections took twelve seconds (code review 3).
    /// </summary>
    private async Task<IReadOnlyList<StoredFile>> WithoutHeldAsync(IReadOnlyList<StoredFile> files, CancellationToken cancellationToken)
    {
        bool WorthWaiting(StoredFile file) => file.IsHeld && !_heldForLong.ContainsKey(file.File);
        for (var i = 0; i < Retries && files.Any(WorthWaiting); i++)
        {
            Pausing?.Invoke();
            await Task.Delay(RetryPause, cancellationToken);
            var before = files;
            files = await _gate.ReadAsync(async () =>
            {
                var again = new List<StoredFile>();
                foreach (var file in before)
                {
                    if (!WorthWaiting(file))
                    {
                        again.Add(file);
                    }
                    else if (await ReadAsync(file.File, cancellationToken) is { } read)
                    {
                        again.Add(read);
                    }
                }

                return again;
            }, cancellationToken);
        }

        foreach (var file in files)
        {
            if (file.IsHeld)
            {
                _heldForLong[file.File] = true;
            }
            else
            {
                _heldForLong.TryRemove(file.File, out _);
            }
        }

        return files;
    }

    /// <param name="Document">Null if it cannot be used, then <paramref name="Error"/> says why.</param>
    /// <param name="Owner">The connection it belongs to, as far as known.</param>
    /// <param name="IsHeld">It could not be opened; another program may let go of it.</param>
    private sealed record StoredFile(string File, WorkspaceDocument? Document, string? Error, Guid? Owner, bool IsHeld = false);

    /// <param name="of">
    /// Leaves out the files known to be another connection's: each connect read those of all connections, twice (deep review 3.84.0 long-run, LB8).
    /// </param>
    private async Task<IReadOnlyList<StoredFile>> ReadAllAsync(CancellationToken cancellationToken, Guid? of = null)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(DirectoryPath, "*.json");
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [new(DirectoryPath, null, $"{DirectoryPath}: {ex.Message}", null)]; // Directory.Exists says no to that, too: no workspaces, without a word
        }

        var result = new List<StoredFile>();
        foreach (var file in files)
        {
            if (of is { } wanted && _owners.TryGetValue(file, out var known) && known != wanted)
            {
                continue;
            }

            if (await ReadAsync(file, cancellationToken) is { } read)
            {
                if (read.Owner is { } owner)
                {
                    _owners[file] = owner;
                }

                result.Add(read);
            }
        }

        return result;
    }

    /// <returns>Null for a file deleted meanwhile.</returns>
    private async Task<StoredFile?> ReadAsync(string file, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(file);
        var read = await VersionedJsonFile.ReadAsync<WorkspaceDocument>(file, CurrentVersion, JsonFiles.Options, cancellationToken,
            complete: document => document.Workspace is not null,
            normalize: document => document with { Workspace = document.Workspace.Normalized() });

        // Every file on its own: one that cannot be used is reported and left as it is, the others still load (A41).
        return read.State switch
        {
            JsonFileState.Missing => null,
            // A copy made by hand keeps the id of the original (review 3.83.0 windows, A18): the workspace of one connection read
            // from its database and wrote into the other's, which had the same id. A file is named after its id.
            JsonFileState.Ok when !string.Equals(name, Path.GetFileName(PathOf(read.Document!.Workspace.Id)), StringComparison.OrdinalIgnoreCase) =>
                new(file, null, TextFormat.Format(WorkspaceText.FileNameNotId, name, read.Document.Workspace.Id), read.Document.Workspace.ConnectionId),
            JsonFileState.Ok => new(file, read.Document, null, read.Document!.Workspace.ConnectionId),
            JsonFileState.Empty => new(file, null, TextFormat.Format(CoreText.FileUnexpected, name), null),
            JsonFileState.Newer => new(file, null, TextFormat.Format(CoreText.FileFromNewerVersion, name, read.Version), await OwnerOfAsync(file)),
            JsonFileState.Broken => new(file, null, TextFormat.Format(WorkspaceText.InvalidFile, name, read.Error!.Message), await OwnerOfAsync(file)),
            _ => new(file, null, $"{name}: {read.Error!.Message}", null, IsHeld: true), // unreadable: rights, locked
        };
    }

    /// <summary>The connection a broken or newer file names, if its text still shows it.</summary>
    private static async Task<Guid?> OwnerOfAsync(string file)
    {
        try
        {
            return ConnectionIdText().Match(await File.ReadAllTextAsync(file)) is { Success: true } match
                   && Guid.TryParse(match.Groups["id"].Value, out var id)
                ? id
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"""connectionId""\s*:\s*""(?<id>[0-9a-fA-F-]{36})""")]
    private static partial System.Text.RegularExpressions.Regex ConnectionIdText();

    private sealed record WorkspaceDocument(int Version, Workspace Workspace);
}
