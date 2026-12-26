using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.IO;

/// <summary>What reading one of FerretSharp's own JSON files found (<see cref="VersionedJsonFile.ReadAsync{T}"/>).</summary>
public enum JsonFileState
{
    /// <summary>There is no file: opening it said so. One out of reach is <see cref="Unreadable"/>.</summary>
    Missing,

    /// <summary>Read, and in a version this FerretSharp knows.</summary>
    Ok,

    /// <summary>JSON, but no document in it (<c>null</c>, or without the part the store needs).</summary>
    Empty,

    /// <summary>No JSON, or a shape that does not fit (a value of the wrong type, an address without <c>type</c>).</summary>
    Broken,

    /// <summary>The file could not be read (access, locked by a virus scanner or a backup, a share that does not answer).</summary>
    Unreadable,

    /// <summary>Written by a newer FerretSharp (its <c>version</c> is higher): not read, since it may hold shapes this one does not know.</summary>
    Newer,
}

/// <summary>A read of a versioned JSON file: its state, the document (only <see cref="JsonFileState.Ok"/>) and why not.</summary>
/// <param name="Version">The <c>version</c> in the file; null if it has none or it was not read.</param>
/// <param name="Error">What went wrong for <see cref="JsonFileState.Broken"/> and <see cref="JsonFileState.Unreadable"/>.</param>
/// <param name="Content">The text read, for <see cref="JsonFileState.Broken"/> only: a store that can mend part of it (the settings,
/// fix/robustness) reads it from here, not from the file a second time.</param>
public sealed record JsonFileRead<T>(JsonFileState State, T? Document, int? Version, Exception? Error = null, string? Content = null) where T : class;

/// <summary>
/// Reading FerretSharp's own versioned JSON files (connections, recent connections, settings, workspaces, SQL history,
/// saved comparisons) one way – each store decides explicitly what a state means for it (R5b, review 3.31.0 B2: eight
/// copies with six rules; settings, workspaces and comparisons took a newer file with an unknown shape for a broken one,
/// the recent connections had no version, and a hand edit could still crash the start, A6).
/// </summary>
public static class VersionedJsonFile
{
    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Reads <paramref name="path"/>. The version first: above <paramref name="currentVersion"/> the file is
    /// <see cref="JsonFileState.Newer"/> without deserializing it. A document <paramref name="complete"/> rejects (or null)
    /// is <see cref="JsonFileState.Empty"/>; a complete one goes through <paramref name="normalize"/> (collections set to
    /// null by hand become empty) and is <see cref="JsonFileState.Ok"/>.
    /// </summary>
    /// <remarks>On the thread pool, also <paramref name="complete"/> and <paramref name="normalize"/> (as <see cref="AtomicJsonFile"/>).</remarks>
    public static Task<JsonFileRead<T>> ReadAsync<T>(string path, int currentVersion, JsonSerializerOptions options, CancellationToken cancellationToken,
        Func<T, bool>? complete = null, Func<T, T>? normalize = null)
        where T : class =>
        Task.Run(() => ReadCoreAsync(path, currentVersion, options, complete, normalize, cancellationToken), CancellationToken.None);

    private static async Task<JsonFileRead<T>> ReadCoreAsync<T>(string path, int currentVersion, JsonSerializerOptions options,
        Func<T, bool>? complete, Func<T, T>? normalize, CancellationToken cancellationToken)
        where T : class
    {
        int? version = null;
        ReadOnlyMemory<byte> utf8 = default;
        try
        {
            // Bytes, not text: decoding to text put U+FFFD in place of bytes that are no UTF-8 (a file saved as ANSI by hand),
            // and the next save kept it – in a workspace also in pending values (second review pass of fix/robustness). Such a
            // file is broken, as before (where reading a string of it threw).
            // Not File.Exists before: it says no to every error, also to a share that is not reachable (review 3.84.0 saved-state, GS1).
            try
            {
                utf8 = await File.ReadAllBytesAsync(path, cancellationToken);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(JsonFileState.Missing, null, null);
            }
            if (utf8.Span.StartsWith(Bom))
            {
                utf8 = utf8[Bom.Length..];
            }

            if (!Utf8.IsValid(utf8.Span))
            {
                var notUtf8 = new JsonException(CoreText.FileNotUtf8);
                utf8 = default; // no text to mend
                throw notUtf8;
            }

            using var json = JsonDocument.Parse(utf8);
            var root = json.RootElement;
            if (JsonFiles.VersionOf(root) is { } found)
            {
                version = found;
                if (found > currentVersion)
                {
                    return new(JsonFileState.Newer, null, found);
                }
            }

            var document = root.Deserialize<T>(options);
            return document is null || complete?.Invoke(document) == false
                ? new(JsonFileState.Empty, null, version)
                : new(JsonFileState.Ok, normalize is null ? document : normalize(document), version);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // NotSupportedException: polymorphic JSON without "type", or with "type" not first (edited by hand).
            return new(JsonFileState.Broken, null, version, ex, utf8.IsEmpty ? null : Encoding.UTF8.GetString(utf8.Span));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(JsonFileState.Unreadable, null, version, ex); // ArgumentException: a path of the user's that is none
        }
    }

    /// <summary>
    /// Copies a file a store could not use next to it (<c>settings.json.bad-20261011-153000</c>) before it is replaced –
    /// an identical copy kept earlier is reused (every start with the same file would add one). The path of the copy.
    /// </summary>
    /// <exception cref="IOException">The file could not be copied.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be copied.</exception>
    public static string KeepCopy(string path, DateTimeOffset now)
    {
        var content = File.ReadAllBytes(path);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (Directory.EnumerateFiles(folder, Path.GetFileName(path) + ".bad-*").FirstOrDefault(f => File.ReadAllBytes(f).AsSpan().SequenceEqual(content)) is { } kept)
        {
            return kept;
        }

        var copy = $"{path}.bad-{now:yyyyMMdd-HHmmss}";
        File.Copy(path, copy, overwrite: false);
        return copy;
    }
}
