using System.Text.Json;

namespace FerretSharp.Core.IO;

/// <summary>
/// Writes a file of the data folder for a store that keeps its content in memory. A file that was missing when it was read is
/// only created, never replaced: a share that did not answer looks like no file, and the first save put the little in memory
/// over everything in it (review 3.84.0 saved-state, GS1). Used inside the store's gate.
/// </summary>
internal sealed class JsonFileWriter(string path)
{
    private bool _missing;

    /// <summary>What reading the file gave.</summary>
    public void Read(JsonFileState state) => _missing = state == JsonFileState.Missing;

    /// <exception cref="IOException">Also if the file was missing and is there now.</exception>
    public async Task WriteAsync<T>(T value, JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        await (_missing ? AtomicJsonFile.CreateAsync(path, value, options, cancellationToken) : AtomicJsonFile.WriteAsync(path, value, options, cancellationToken));
        _missing = false;
    }
}
