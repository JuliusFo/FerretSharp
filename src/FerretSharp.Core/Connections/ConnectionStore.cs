using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections;

public interface IConnectionStore
{
    Task<ConnectionsFile> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(ConnectionsFile file, CancellationToken cancellationToken);
}

/// <summary>
/// What <c>connections.json</c> holds: the connections, since WP-103 the user's list of environments, since WP-116 the
/// connection templates.
/// </summary>
/// <param name="Environments">Null: the default list (<see cref="ConnectionEnvironments.Default"/>), as in files before WP-103.</param>
/// <param name="Templates">The connection templates (<see cref="ConnectionTemplates"/>); null: none, as in files before WP-116.</param>
public sealed record ConnectionsFile(
    IReadOnlyList<ConnectionProfile> Profiles, IReadOnlyList<ConnectionEnvironment>? Environments = null, IReadOnlyList<ConnectionProfile>? Templates = null);

public sealed class ConnectionStoreException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Persists connection profiles as a versioned JSON document. Writes are atomic (temp file + move).</summary>
/// <remarks>
/// Version 2 (WP-103) adds the list of environments, version 3 (WP-116) the connection templates. A file is written in the
/// lowest version that holds what it needs (version 1: the default environments only, no template), so an older FerretSharp
/// keeps reading it; one that does not refuses it as newer instead of failing on an environment it does not know – or of
/// dropping the templates with its next write.
/// </remarks>
public sealed class ConnectionStore(string filePath) : IConnectionStore
{
    public const int CurrentVersion = 3;

    /// <summary>The version of files without anything of WP-103 or WP-116.</summary>
    public const int VersionWithoutEnvironments = 1;

    /// <summary>The version of files with the list of environments (WP-103), without templates.</summary>
    public const int VersionWithEnvironments = 2;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonFileWriter _writer = new(filePath);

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
            _writer.Read(read.State);
            // Anything but a readable file of this version refuses: the manager then never overwrites it.
            return read.State switch
            {
                JsonFileState.Missing => new ConnectionsFile([]),
                JsonFileState.Ok when Incomplete(read.Document!.Connections) || Incomplete(read.Document.Templates) =>
                    throw new ConnectionStoreException(TextFormat.Format(ConnectionText.InvalidFile, FilePath, ConnectionText.IncompleteConnection)),
                // Edited by hand: one id as connection and template would load and then refuse every save (review WP-116).
                JsonFileState.Ok when SharedIds(read.Document!.Connections, read.Document.Templates) =>
                    throw new ConnectionStoreException(TextFormat.Format(ConnectionText.InvalidFile, FilePath, ConnectionText.TemplateIdShared)),
                // One id twice (a block copied by hand): connecting one opened the other (review 3.83.0 windows, A19).
                JsonFileState.Ok when (RepeatedId(read.Document!.Connections) ?? RepeatedId(read.Document.Templates)) is { } twice =>
                    throw new ConnectionStoreException(TextFormat.Format(ConnectionText.InvalidFile, FilePath, TextFormat.Format(ConnectionText.IdTwice, twice.First, twice.Second))),
                JsonFileState.Ok => new ConnectionsFile(Named(read.Document!.Connections), read.Document.Environments, Named(read.Document.Templates)),
                JsonFileState.Empty => throw new ConnectionStoreException(TextFormat.Format(CoreText.FileUnexpected, FilePath)),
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
            var templates = file.Templates ?? [];
            var (version, environments) = VersionOf([.. file.Profiles, .. templates], file.Environments, templates.Count > 0);
            await _writer.WriteAsync(
                new ConnectionsDocument(version, environments, file.Profiles, templates.Count > 0 ? templates : null), JsonFiles.Options, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The version a file with these connections (and templates) and environments needs, and the environments to write: none
    /// and version 1 while the list is the default one and every connection is in a built-in environment; version 3 with
    /// templates.
    /// </summary>
    internal static (int Version, IReadOnlyList<ConnectionEnvironment>? Environments) VersionOf(
        IReadOnlyList<ConnectionProfile> profiles, IReadOnlyList<ConnectionEnvironment>? environments, bool hasTemplates = false)
    {
        var list = ConnectionEnvironments.From(environments);
        return hasTemplates ? (CurrentVersion, list.All)
            : list.IsDefault && profiles.All(p => p.Kind.IsBuiltIn) ? (VersionWithoutEnvironments, null)
            : (VersionWithEnvironments, list.All);
    }

    private static bool SharedIds(IReadOnlyList<ConnectionProfile>? profiles, IReadOnlyList<ConnectionProfile>? templates) =>
        profiles is not null && templates is not null && profiles.Select(p => p.Id).Intersect(templates.Select(t => t.Id)).Any();

    private static (string First, string Second)? RepeatedId(IReadOnlyList<ConnectionProfile>? profiles) =>
        profiles?.GroupBy(p => p.Id).FirstOrDefault(g => g.Count() > 1)?.Take(2).ToList() is [var first, var second] ? (first.Name, second.Name) : null;

    /// <summary>Names and groups without invisible characters (<see cref="VisibleText"/>); a name of nothing else stays as it is.</summary>
    private static IReadOnlyList<ConnectionProfile> Named(IReadOnlyList<ConnectionProfile>? profiles) =>
        [.. (profiles ?? []).Select(p => p.WithVisibleNames())];

    private static bool Incomplete(IReadOnlyList<ConnectionProfile>? profiles) =>
        profiles?.Any(p => p is null || p.Address is null || p.Name is null || p.User is null) == true;

    /// <param name="Environments">Before the connections, so a reader sees them first; null in a version 1 file.</param>
    /// <param name="Templates">After the connections (WP-116); null in files of version 1 and 2.</param>
    private sealed record ConnectionsDocument(
        int Version, IReadOnlyList<ConnectionEnvironment>? Environments, IReadOnlyList<ConnectionProfile>? Connections,
        IReadOnlyList<ConnectionProfile>? Templates = null);
}
