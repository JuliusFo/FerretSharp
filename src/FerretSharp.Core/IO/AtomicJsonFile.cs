using System.Text.Json;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.IO;

/// <summary>
/// Writes a JSON file so that a reader never sees half of it (<see cref="AtomicFile"/>): if writing fails (disk full,
/// cancelled, a value that cannot be serialized), the old file stays as it was (R2: was in six stores).
/// </summary>
/// <remarks>
/// On the thread pool, whoever calls: forcing the file to the disk, and a share behind a silent VPN, held up the UI thread with each
/// setting, statement and tab (review 3.84.0 saved-state, GS4). Writes of one file are in order because each store runs them in its gate.
/// </remarks>
public static class AtomicJsonFile
{
    private static readonly Lock RunningLock = new();
    private static readonly HashSet<Task> Running = [];

    /// <summary>
    /// Ends once the saves begun have ended, also those waiting for their turn (<see cref="FileGate"/>): the app waits for it before it
    /// exits. Never fails.
    /// </summary>
    public static async Task WhenWrittenAsync()
    {
        Task[] running;
        lock (RunningLock)
        {
            running = [.. Running];
        }

        await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static Task OnPool(Func<Task> write) => OnPool(async () =>
    {
        await write();
        return true;
    });

    internal static Task<T> OnPool<T>(Func<Task<T>> save)
    {
        var task = Task.Run(save);
        lock (RunningLock)
        {
            Running.Add(task);
        }

        _ = task.ContinueWith(ended =>
        {
            lock (RunningLock)
            {
                Running.Remove(ended);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>Writes <paramref name="value"/> to <paramref name="path"/>, creating its directory if needed.</summary>
    public static Task WriteAsync<T>(string path, T value, JsonSerializerOptions options, CancellationToken cancellationToken) =>
        OnPool(() => AtomicFile.WriteAsync(path, async (stream, ct) =>
        {
            await JsonSerializer.SerializeAsync(stream, value, options, ct);
            return true;
        }, cancellationToken));

    /// <summary>
    /// As <see cref="WriteAsync{T}"/>, for a file in a folder of the user's (a shared repository): see
    /// <see cref="AtomicFile.WriteInUserFolderAsync{T}"/>.
    /// </summary>
    public static Task WriteInUserFolderAsync<T>(string path, T value, JsonSerializerOptions options, CancellationToken cancellationToken) =>
        OnPool(() => AtomicFile.WriteInUserFolderAsync(path, async (stream, ct) =>
        {
            await JsonSerializer.SerializeAsync(stream, value, options, ct);
            return true;
        }, cancellationToken));

    /// <summary>As <see cref="WriteAsync{T}"/> for a file that was missing when read: <see cref="AtomicFile.CreateAsync{T}"/>.</summary>
    /// <exception cref="IOException">The file exists now; it stays as it is.</exception>
    public static Task CreateAsync<T>(string path, T value, JsonSerializerOptions options, CancellationToken cancellationToken) =>
        OnPool(() => CreateAsync(path, value, options, AtomicFile.CreateAsync, cancellationToken));

    /// <summary>As <see cref="WriteInUserFolderAsync{T}"/> for a file that was missing when read.</summary>
    /// <exception cref="IOException">The file exists now; it stays as it is.</exception>
    public static Task CreateInUserFolderAsync<T>(string path, T value, JsonSerializerOptions options, CancellationToken cancellationToken) =>
        OnPool(() => CreateAsync(path, value, options, AtomicFile.CreateInUserFolderAsync, cancellationToken));

    private static async Task CreateAsync<T>(string path, T value, JsonSerializerOptions options,
        Func<string, Func<Stream, CancellationToken, Task<bool>>, CancellationToken, Task<bool>> create, CancellationToken cancellationToken)
    {
        try
        {
            await create(path, async (stream, ct) =>
            {
                await JsonSerializer.SerializeAsync(stream, value, options, ct);
                return true;
            }, cancellationToken);
        }
        catch (IOException ex) when (File.Exists(path))
        {
            throw new IOException(TextFormat.Format(CoreText.FileAppearedNotOverwritten, path), ex);
        }
    }
}
