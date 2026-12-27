using System.Security.Cryptography;
using System.Text;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Scripts;

/// <summary>A script as read from its file.</summary>
/// <param name="FileHash">The file's bytes as read (<see cref="ScriptFiles.HashOf(byte[])"/>): a save checks against it whether someone changed the file since.</param>
public sealed record ScriptDocument(ParsedScript Script, string FileHash);

/// <summary>How a save treats a file already there.</summary>
public enum ScriptWriteMode
{
    /// <summary>A new script: an existing file is not replaced (<see cref="ScriptWriteOutcome.Exists"/>).</summary>
    New,

    /// <summary>The file the tab was opened from: replaced only if unchanged since (<see cref="ScriptWriteOutcome.ChangedOnDisk"/>).</summary>
    Update,

    /// <summary>Replaced whatever it holds (the user confirmed).</summary>
    Replace,
}

public enum ScriptWriteOutcome
{
    Written,

    /// <summary>The file exists (<see cref="ScriptWriteMode.New"/>): nothing written.</summary>
    Exists,

    /// <summary>The file changed since it was read, or is gone (<see cref="ScriptWriteMode.Update"/>): nothing written.</summary>
    ChangedOnDisk,
}

/// <param name="FileHash">The bytes written (<see cref="ScriptWriteOutcome.Written"/>), else null.</param>
public sealed record ScriptWrite(ScriptWriteOutcome Outcome, string? FileHash);

/// <summary>
/// Reads, writes and deletes script files (WP-77), always through <see cref="ScriptPaths.Resolve"/>. Writing is atomic
/// (<see cref="AtomicFile"/>) and keeps what a file has: its encoding with or without BOM and its line breaks – a file in a
/// shared repository must not show as changed in every line. New files are UTF-8 without BOM with CRLF (decision of the
/// user, 2026-11-08).
/// </summary>
public static class ScriptFiles
{
    /// <summary>A larger file is not read: a script is a few kilobytes, and Monaco shows it whole.</summary>
    public const long MaxBytes = 1024 * 1024;

    private const string NewFileLineBreak = "\r\n";

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Reads and splits the script.</summary>
    /// <exception cref="RefusedException">The path is refused, the file is missing, too large or cannot be read.</exception>
    public static Task<ScriptDocument> ReadAsync(string root, string relative, CancellationToken cancellationToken) =>
        Task.Run(() => ReadCoreAsync(root, relative, cancellationToken), cancellationToken); // off the UI thread: a share over VPN

    private static async Task<ScriptDocument> ReadCoreAsync(string root, string relative, CancellationToken cancellationToken)
    {
        var path = ScriptPaths.Resolve(root, relative);
        var bytes = await ReadBytesAsync(path, relative, cancellationToken)
                    ?? throw new RefusedException(TextFormat.Format(ScriptText.FileMissing, relative));
        var (text, _) = Decode(bytes);
        return new ScriptDocument(ScriptHeaders.Parse(text), HashOf(bytes));
    }

    /// <summary>The hash of the file's bytes now; null if it does not exist.</summary>
    /// <exception cref="RefusedException">The path is refused, the file is too large or cannot be read.</exception>
    public static Task<string?> FileHashAsync(string root, string relative, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var path = ScriptPaths.Resolve(root, relative);
            return await ReadBytesAsync(path, relative, cancellationToken) is { } bytes ? HashOf(bytes) : null;
        }, cancellationToken);

    /// <summary>
    /// Writes the script: header and body (<see cref="ScriptHeaders.Compose"/>) in the file's encoding and line breaks.
    /// Creates missing folders below the root, the root itself only with <paramref name="createRoot"/>.
    /// </summary>
    /// <param name="expectedHash">For <see cref="ScriptWriteMode.Update"/>: the file as read when the tab opened it.</param>
    /// <param name="createRoot">
    /// The root may be created (the personal folder). A shared folder that is gone (repository moved) is refused, not
    /// created anew empty (review WP-77, K10).
    /// </param>
    /// <exception cref="RefusedException">The path is refused, the text does not fit the file's encoding, or writing failed.</exception>
    public static Task<ScriptWrite> WriteAsync(
        string root, string relative, ScriptHeader header, string body, ScriptWriteMode mode, string? expectedHash, CancellationToken cancellationToken,
        bool createRoot = false) =>
        Task.Run(() => WriteCoreAsync(root, relative, header, body, mode, expectedHash, createRoot, cancellationToken), cancellationToken);

    private static async Task<ScriptWrite> WriteCoreAsync(
        string root, string relative, ScriptHeader header, string body, ScriptWriteMode mode, string? expectedHash, bool createRoot,
        CancellationToken cancellationToken)
    {
        var path = ScriptPaths.Resolve(root, relative);
        if (!createRoot && !Directory.Exists(root))
        {
            throw new RefusedException(TextFormat.Format(ScriptText.FolderMissing, root));
        }

        var existing = await ReadBytesAsync(path, relative, cancellationToken);
        switch (mode)
        {
            case ScriptWriteMode.New when existing is not null:
                return new ScriptWrite(ScriptWriteOutcome.Exists, null);
            case ScriptWriteMode.Update when existing is null || HashOf(existing) != expectedHash:
                return new ScriptWrite(ScriptWriteOutcome.ChangedOnDisk, null);
        }

        // Bytes that are no character of the file's encoding show as "�", and saving wrote those: the original was gone (A9).
        if (mode == ScriptWriteMode.Update && !IsText(existing!))
        {
            throw new RefusedException(TextFormat.Format(ScriptText.FileNotText, relative));
        }

        var (encoding, preamble, lineBreak) = existing is null ? (StrictUtf8, Array.Empty<byte>(), NewFileLineBreak) : FormatOf(existing);
        var text = ScriptHeaders.Compose(header, body).Replace("\n", lineBreak, StringComparison.Ordinal);
        byte[] bytes;
        try
        {
            bytes = [.. preamble, .. encoding.GetBytes(text)];
        }
        catch (EncoderFallbackException ex)
        {
            throw new RefusedException(TextFormat.Format(ScriptText.EncodingCannotHold, relative, encoding.WebName), ex);
        }

        // What would not be read again is not written: a script of 1.5 MB could be saved once and never opened after (A5).
        if (bytes.Length > MaxBytes)
        {
            throw new RefusedException(TextFormat.Format(ScriptText.TextTooLarge, relative, MaxBytes / 1024));
        }

        try
        {
            // A temporary file of its own name (review WP-77, S1): a link or a file of the user's called "x.sql.tmp" in a
            // shared folder is never written through or replaced. A new script never replaces one that came up since the
            // check above (review 3.70.0, B4).
            Func<Stream, CancellationToken, Task<bool>> content = async (stream, ct) =>
            {
                await stream.WriteAsync(bytes, ct);
                await stream.FlushAsync(ct);
                // Looked at once more right before the move: over the VPN writing takes long enough for a pull (A8).
                if (mode == ScriptWriteMode.Update && (await ReadBytesAsync(path, relative, ct) is not { } now || HashOf(now) != expectedHash))
                {
                    throw new ChangedMeanwhileException();
                }

                return true;
            };
            await (mode == ScriptWriteMode.New
                ? AtomicFile.CreateInUserFolderAsync(path, content, cancellationToken)
                : AtomicFile.WriteInUserFolderAsync(path, content, cancellationToken));
        }
        catch (ChangedMeanwhileException)
        {
            return new ScriptWrite(ScriptWriteOutcome.ChangedOnDisk, null);
        }
        catch (IOException) when (mode == ScriptWriteMode.New && File.Exists(path))
        {
            return new ScriptWrite(ScriptWriteOutcome.Exists, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RefusedException(TextFormat.Format(ScriptText.FileNotWritten, relative, ex.Message), ex);
        }

        return new ScriptWrite(ScriptWriteOutcome.Written, HashOf(bytes));
    }

    /// <summary>The file changed between the check and the move: nothing is replaced.</summary>
    private sealed class ChangedMeanwhileException : Exception;

    /// <summary>The bytes are text of the encoding they are read with: written again unchanged, they are the same.</summary>
    private static bool IsText(byte[] bytes)
    {
        var (encoding, preamble, _) = FormatOf(bytes);
        try
        {
            return encoding.GetBytes(encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length)).AsSpan().SequenceEqual(bytes.AsSpan(preamble.Length));
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>The folder is there (off the UI thread: a share may hang).</summary>
    public static Task<bool> FolderExistsAsync(string root) => Task.Run(() => Directory.Exists(root));

    /// <summary>
    /// The line breaks of a text as <c>\n</c>: CR LF and CR. Not <see cref="string.ReplaceLineEndings(string)"/>, which also turns form feed, NEL
    /// and the Unicode separators into line breaks – inside a value that is another value (deep review 3.84.0 sql-tools, A9).
    /// </summary>
    public static string LineFeeds(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>Deletes the script's file (not its folder); a file already gone is nothing to do.</summary>
    /// <exception cref="RefusedException">The path is refused or the file cannot be deleted.</exception>
    public static Task DeleteAsync(string root, string relative, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var path = ScriptPaths.Resolve(root, relative);
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new RefusedException(TextFormat.Format(ScriptText.FileNotDeleted, relative, ex.Message), ex);
            }
        }, cancellationToken);

    /// <summary>The hash of a file's bytes (SHA-256, hex).</summary>
    public static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The hash of a text with its line breaks as <c>\n</c> – what a tab compares to see whether it was changed.</summary>
    public static string HashOf(string text) => HashOf(Encoding.UTF8.GetBytes(LineFeeds(text)));

    /// <summary>
    /// The text of the first bytes of a file (the header of a script in the list). <paramref name="cut"/>: more follows, so
    /// a UTF-8 character cut at the end is left out first – it made the whole head read as Windows-1252 (review WP-77, K9).
    /// </summary>
    public static string DecodeHead(byte[] head, bool cut)
    {
        ArgumentNullException.ThrowIfNull(head);
        var length = head.Length;
        if (cut)
        {
            // The last lead byte within the last four: if its character needs more bytes than are there, it was cut.
            for (var i = length - 1; i >= Math.Max(0, length - 4); i--)
            {
                var b = head[i];
                if ((b & 0xC0) == 0x80)
                {
                    continue; // a continuation byte
                }

                var needs = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
                if (i + needs > length)
                {
                    length = i;
                }

                break;
            }
        }

        return Decode(head[..length]).Text;
    }

    /// <summary>The text of a file's bytes: by its BOM, else UTF-8 if it is valid UTF-8, else Windows-1252.</summary>
    public static (string Text, Encoding Encoding) Decode(byte[] bytes)
    {
        var (encoding, preamble, _) = FormatOf(bytes);
        return (encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length), encoding);
    }

    private static (Encoding Encoding, byte[] Preamble, string LineBreak) FormatOf(byte[] bytes)
    {
        Encoding encoding;
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);
        }
        else if (bytes is [0xFF, 0xFE, ..])
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        }
        else if (bytes is [0xFE, 0xFF, ..])
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        }
        else
        {
            encoding = IsUtf8(bytes) ? StrictUtf8 : Windows1252();
        }

        var preamble = encoding.GetPreamble();
        var text = encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
        var lineBreak = TextFileFormat.LineBreakOf(text);
        return (encoding, preamble, lineBreak);
    }

    private static bool IsUtf8(byte[] bytes)
    {
        try
        {
            StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>An older file written as ANSI (German Windows); a character it cannot hold is refused on save, not replaced by "?".</summary>
    private static readonly Lazy<Encoding> Ansi = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
    });

    private static Encoding Windows1252() => Ansi.Value;

    private static async Task<byte[]?> ReadBytesAsync(string path, string relative, CancellationToken cancellationToken)
    {
        try
        {
            // Opened, not asked whether it exists: that is "no" for every error, and a share out of reach read as a file that is gone (A8).
            // Not beside a writer: half a file is a script without its WHERE (code review of R31, 4). It is "in use" then, and asked for again.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1 << 16, useAsync: true);
            if (stream.Length > MaxBytes)
            {
                throw new RefusedException(TextFormat.Format(ScriptText.FileTooLarge, relative, MaxBytes / 1024));
            }

            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, cancellationToken);
            return bytes.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RefusedException(TextFormat.Format(ScriptText.FileUnreadable, relative, ex.Message), ex);
        }
    }
}
