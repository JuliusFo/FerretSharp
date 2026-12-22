using FerretSharp.Core.IO;

namespace FerretSharp.Core.Workspaces;

/// <summary>What was open when Windows ended the session (decision of the user 2026-12-22): names and counts, no values.</summary>
public sealed record UnfinishedWork(DateTimeOffset At, IReadOnlyList<string> Lines);

/// <summary>
/// Remembers open work while Windows wants to end the session and FerretSharp asks (review 3.83.0 windows, A3): ended by force,
/// the next start says what is gone. Removed once the app ends in order or the session goes on.
/// </summary>
public sealed class UnfinishedExit(string filePath)
{
    public const int CurrentVersion = 1;

    /// <summary>Notes the open work; false if the file could not be written.</summary>
    public async Task<bool> NoteAsync(UnfinishedWork work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await AtomicJsonFile.WriteAsync(filePath, new Document(CurrentVersion, work.At, work.Lines), JsonFiles.Options, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What the last session left behind, once; null if it ended in order (or the file cannot be read).</summary>
    public async Task<UnfinishedWork?> TakeAsync(CancellationToken cancellationToken)
    {
        var read = await VersionedJsonFile.ReadAsync<Document>(filePath, CurrentVersion, JsonFiles.Options, cancellationToken);
        Forget();
        return read.Document is { Lines: { } lines } document && lines.OfType<string>().ToList() is { Count: > 0 } work ? new UnfinishedWork(document.At, work) : null;
    }

    public void Forget()
    {
        try
        {
            File.Delete(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // said once more at the next start
        }
    }

    private sealed record Document(int Version, DateTimeOffset At, IReadOnlyList<string>? Lines);
}
