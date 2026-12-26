namespace FerretSharp.Core.IO;

/// <summary>
/// A small file of state the app keeps in memory and writes on each change (recent connections, connection groups, work clones, used
/// scripts, windows). A broken or missing one means none; one of a newer FerretSharp is kept as it is. One that could not be read –
/// held by a backup while the app started – is read again before the next change: the empty state it left was written over it
/// (review 3.84.0 saved-state, GS13). Used inside the owner's gate.
/// </summary>
internal sealed class StateFile<TDocument>(string path, int currentVersion) where TDocument : class
{
    private readonly JsonFileWriter _writer = new(path);
    private JsonFileState _state;

    /// <summary>The last read failed: read it again before working out a change from what is in memory.</summary>
    public bool IsUnread => _state == JsonFileState.Unreadable;

    /// <returns>The document; null if there is none to use.</returns>
    public async Task<TDocument?> ReadAsync(CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<TDocument>(path, currentVersion, JsonFiles.Options, cancellationToken);
        _state = read.State;
        _writer.Read(read.State);
        return read.Document;
    }

    /// <returns>False if it was not written: the state counts all the same, until quitting. True also for a newer file, which stays.</returns>
    public async Task<bool> WriteAsync(TDocument document, CancellationToken cancellationToken)
    {
        if (_state == JsonFileState.Newer)
        {
            return true;
        }

        if (IsUnread)
        {
            return false;
        }

        try
        {
            await _writer.WriteAsync(document, JsonFiles.Options, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
