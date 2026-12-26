using FerretSharp.Core.Resources;

namespace FerretSharp.Core.IO;

/// <summary>
/// A list the user builds entry by entry in one JSON file of the data folder (favorites, filter presets). A missing or
/// empty file means none; one that is broken, unreadable or of a newer FerretSharp is reported and never overwritten – it
/// holds every entry the user made. Loads and saves run one at a time. Review 3.75.0, B1: the favorites were a line-by-line
/// copy of the filter presets that had begun to drift.
/// </summary>
/// <typeparam name="TItem">An entry of the list.</typeparam>
/// <typeparam name="TDocument">The file's document; its shape is the file format and stays per list.</typeparam>
public abstract class UserListFile<TItem, TDocument>(string filePath)
    where TDocument : class
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonFileWriter _writer = new(filePath);

    public string FilePath => filePath;

    /// <summary>The format version this FerretSharp writes; a file with a higher one is not overwritten.</summary>
    protected abstract int CurrentVersion { get; }

    /// <summary>What the list is called in a message ("favorites", "filter preset"), in the UI language.</summary>
    protected abstract string ListName { get; }

    /// <summary>The entries of a normalized document.</summary>
    protected abstract IReadOnlyList<TItem> EntriesOf(TDocument document);

    /// <summary>The document to write for <paramref name="entries"/> in the current version.</summary>
    protected abstract TDocument DocumentOf(IReadOnlyList<TItem> entries);

    /// <summary>Repairs what a hand edit may leave (null lists, entries without a name); never throws.</summary>
    protected abstract TDocument Normalize(TDocument document);

    /// <exception cref="IOException">The file is broken, unreadable or of a newer version.</exception>
    public async Task<IReadOnlyList<TItem>> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var read = await ReadAsync(cancellationToken);
            _writer.Read(read.State);
            return read.State switch
            {
                JsonFileState.Missing or JsonFileState.Empty => [],
                JsonFileState.Ok => EntriesOf(read.Document!),
                _ => throw Problem(read),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <exception cref="IOException">
    /// The file on disk is broken, of a newer version or was missing when loaded (it is kept), or cannot be written.
    /// </exception>
    public async Task SaveAsync(IReadOnlyList<TItem> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var read = await ReadAsync(cancellationToken);
            if (read.State is JsonFileState.Broken or JsonFileState.Newer)
            {
                throw Problem(read, saving: true);
            }

            await _writer.WriteAsync(DocumentOf(entries), JsonFiles.Options, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<JsonFileRead<TDocument>> ReadAsync(CancellationToken cancellationToken) =>
        VersionedJsonFile.ReadAsync<TDocument>(filePath, CurrentVersion, JsonFiles.Options, cancellationToken, normalize: Normalize);

    private IOException Problem(JsonFileRead<TDocument> read, bool saving = false) => read.State switch
    {
        JsonFileState.Newer => new IOException(TextFormat.Format(saving ? CoreText.FileFromNewerVersionNotOverwritten : CoreText.FileFromNewerVersion, filePath, read.Version)),
        JsonFileState.Broken => new IOException(TextFormat.Format(saving ? CoreText.ListFileInvalidNotOverwritten : CoreText.ListFileInvalid, filePath, ListName, read.Error!.Message), read.Error),
        _ => new IOException(TextFormat.Format(CoreText.ListFileUnreadable, filePath, read.Error?.Message), read.Error),
    };
}
