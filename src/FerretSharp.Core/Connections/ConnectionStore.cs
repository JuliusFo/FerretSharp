using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

public interface IConnectionStore
{
    Task<ConnectionsFile> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(ConnectionsFile file, CancellationToken cancellationToken);
}

/// <summary>What <c>connections.json</c> holds: the connections and, since WP-103, the user's list of environments.</summary>
/// <param name="Environments">Null: the default list (<see cref="ConnectionEnvironments.Default"/>), as in files before WP-103.</param>
public sealed record ConnectionsFile(IReadOnlyList<ConnectionProfile> Profiles, IReadOnlyList<ConnectionEnvironment>? Environments = null);

public sealed class ConnectionStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Persists connection profiles as a versioned JSON document. Writes are atomic (temp file + move).</summary>
/// <remarks>
/// Version 2 (WP-103) adds the list of environments. A file is written as version 1 as long as it needs nothing of version 2
/// (the default environments only), so an older FerretSharp keeps reading it; one that does refuses it as newer instead of
/// failing on an environment it does not know.
/// </remarks>
public sealed class ConnectionStore(string filePath) : IConnectionStore
{
    public const int CurrentVersion = 2;

    /// <summary>The version of files without anything of WP-103.</summary>
    public const int VersionWithoutEnvironments = 1;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; } = filePath;

    /// <exception cref="ConnectionStoreException">
    /// The file cannot be read, is no valid connections file or comes from a newer version – every such case, so the
    /// manager refuses to overwrite it (review 3.31.0, A6: an address without "type", a missing list or an I/O error got
    /// through, the list was empty, and the first new connection replaced all the others).
    /// </exception>
    public async Task<ConnectionsFile> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var read = await VersionedJsonFile.ReadAsync<ConnectionsDocument>(FilePath, CurrentVersion, JsonFiles.Options, cancellationToken);
            // Anything but a readable file of this version refuses: the manager then never overwrites it.
            return read.State switch
            {
                JsonFileState.Missing => new ConnectionsFile([]),
                JsonFileState.Ok when read.Document!.Connections?.Any(p => p is null || p.Address is null || p.Name is null || p.User is null) == true =>
                    throw new ConnectionStoreException(TextFormat.Format(ConnectionText.InvalidFile, FilePath, ConnectionText.IncompleteConnection)),
                JsonFileState.Ok => new ConnectionsFile(read.Document!.Connections ?? [], read.Document.Environments),
                JsonFileState.Empty => throw new ConnectionStoreException(TextFormat.Format(CoreText.FileEmpty, FilePath)),
                JsonFileState.Newer => throw new ConnectionStoreException(TextFormat.Format(CoreText.FileFromNewerVersion, FilePath, read.Version)),
                _ => throw new ConnectionStoreException(TextFormat.Format(ConnectionText.InvalidFile, FilePath, read.Error!.Message), read.Error),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ConnectionsFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var (version, environments) = VersionOf(file.Profiles, file.Environments);
            await AtomicJsonFile.WriteAsync(FilePath, new ConnectionsDocument(version, environments, file.Profiles), JsonFiles.Options, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The version a file with these connections and environments needs, and the environments to write: none and version 1
    /// while the list is the default one and every connection is in a built-in environment.
    /// </summary>
    internal static (int Version, IReadOnlyList<ConnectionEnvironment>? Environments) VersionOf(
        IReadOnlyList<ConnectionProfile> profiles, IReadOnlyList<ConnectionEnvironment>? environments)
    {
        var list = ConnectionEnvironments.From(environments);
        return list.IsDefault && profiles.All(p => p.Kind.IsBuiltIn)
            ? (VersionWithoutEnvironments, null)
            : (CurrentVersion, list.All);
    }

    /// <param name="Environments">Before the connections, so a reader sees them first; null in a version 1 file.</param>
    private sealed record ConnectionsDocument(int Version, IReadOnlyList<ConnectionEnvironment>? Environments, IReadOnlyList<ConnectionProfile>? Connections);
}
