namespace FerretSharp.Core.IO;

/// <summary>
/// Writes a file so that nobody sees half of it: into a temporary file beside it first, then moved over the file. If
/// writing fails or is cancelled, a file already there stays as it was and the temporary file is removed (R2 for the JSON
/// stores; WP-54 for exports, which take minutes and can be cancelled).
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="path"/> through <paramref name="write"/>, creating its directory if needed. The temporary file
    /// is <c>file.tmp</c>: a store owns its folder, and the next write replaces one left behind by a crash.
    /// </summary>
    public static Task<T> WriteAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        WriteAsync(path, path + ".tmp", FileMode.Create, write, cancellationToken);

    /// <summary>
    /// As <see cref="WriteAsync{T}"/>, for a file that was not there when it was read: never over one that is there now – the
    /// folder could not be reached at the time (review 3.84.0 saved-state, GS1).
    /// </summary>
    /// <exception cref="IOException">The file exists now.</exception>
    public static Task<T> CreateAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        WriteAsync(path, path + ".tmp", FileMode.Create, write, cancellationToken, overwrite: false);

    /// <summary>
    /// A file in a folder of the user's – a shared repository (SQL scripts, display columns, report exceptions): like
    /// <see cref="WriteAsync{T}"/>, but the temporary file gets a name of its own and is created new. With the fixed
    /// <c>file.tmp</c> a link of that name in the repository had the content written through it to a file outside, the
    /// move then turned the file itself into that link, and a file of the user's called <c>file.tmp</c> was replaced
    /// (review WP-77). Unlike <see cref="WriteExportAsync{T}"/> the target is not opened first: that check is for an
    /// export taking minutes, these files are written at once.
    /// </summary>
    public static Task<T> WriteInUserFolderAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        WriteAsync(path, $"{path}.{Guid.NewGuid():N}.tmp", FileMode.CreateNew, write, cancellationToken);

    /// <summary>
    /// A new file in a folder of the user's: like <see cref="WriteInUserFolderAsync{T}"/>, but never over a file that came
    /// up meanwhile – the move fails then (a new SQL script, a new C# file of WP-41; review 3.70.0, B4).
    /// </summary>
    /// <exception cref="IOException">The file exists now.</exception>
    public static Task<T> CreateInUserFolderAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        WriteAsync(path, $"{path}.{Guid.NewGuid():N}.tmp", FileMode.CreateNew, write, cancellationToken, overwrite: false);

    /// <summary>
    /// An export to a file the user chose (WP-54): like <see cref="WriteAsync{T}"/>, but the target is checked first – a file
    /// open in Excel would otherwise fail only at the move, after minutes of reading – and the temporary file gets a name
    /// of its own, so a file of the user's called <c>file.tmp</c> is never replaced or removed.
    /// </summary>
    /// <exception cref="IOException">The target exists and cannot be replaced (open in another program).</exception>
    /// <exception cref="UnauthorizedAccessException">The target or its folder cannot be written.</exception>
    public static Task<T> WriteExportAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
        {
            // Opening it for writing without sharing fails like the move would: in use, or read-only. Nothing is changed.
            using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
            }
        }

        return WriteAsync(path, $"{path}.{Guid.NewGuid():N}.tmp", FileMode.CreateNew, write, cancellationToken);
    }

    private static async Task<T> WriteAsync<T>(
        string path, string temp, FileMode mode, Func<Stream, CancellationToken, Task<T>> write, CancellationToken cancellationToken,
        bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            T result;
            await using (var stream = new FileStream(temp, mode, FileAccess.Write, FileShare.None, bufferSize: 1 << 16, useAsync: true))
            {
                result = await write(stream, cancellationToken);
                // On disk before the move: after a power loss NTFS may keep the rename but not the data – an empty file (R4a).
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite);
            return result;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // still locked: the next write replaces it
        }
    }
}
