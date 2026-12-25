using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Scripts;

namespace FerretSharp.Core.Connections.Transfer;

/// <summary>
/// Reading foreign JSON leniently: missing or oddly typed values are null, never an exception – also a text that is none (a
/// lone surrogate, deep review 3.84.0 outside-input, OI6).
/// </summary>
internal static class ImportJson
{
    private static ReadOnlySpan<byte> Utf8Bom => [0xef, 0xbb, 0xbf];

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static JsonDocument Parse(byte[] json)
    {
        try
        {
            // Saved as ANSI by an editor or a tool: the first umlaut threw once it was read (OI6). Decoded like a script.
            if (!Utf8.IsValid(json))
            {
                json = Encoding.UTF8.GetBytes(ScriptFiles.Decode(json).Text);
            }

            // JsonDocument does not skip a UTF-8 byte order mark (PowerShell 5.1 "Out-File -Encoding utf8", some editors).
            var memory = json.AsMemory();
            return JsonDocument.Parse(memory.Span.StartsWith(Utf8Bom) ? memory[Utf8Bom.Length..] : memory, Options);
        }
        catch (JsonException ex)
        {
            throw new ConnectionImportException(TextFormat.Format(ConnectionText.ImportInvalidJson, ex.Message), ex);
        }
    }

    /// <summary>A string value (numbers and booleans as their text); null if missing, empty or an object/array.</summary>
    public static string? Text(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => Decoded(value.GetString),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        };
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>The name of a property; null if it is no text.</summary>
    public static string? Name(JsonProperty property) => Decoded(() => property.Name);

    private static string? Decoded(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>How much a file to import may be: connection files are a few KB, a project export maybe a few hundred.</summary>
internal static class ImportLimits
{
    public const long MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxZipEntries = 10_000;

    /// <summary>The environments a FerretSharp file brings (WP-103): more than anyone keeps, few enough for every row's choice.</summary>
    public const int MaxEnvironments = 100;

    /// <summary>
    /// Connections of a file or an installation: far more than anyone keeps. The preview compares every one with the others and
    /// draws a row for each; 20,000 (2 MB) held all windows for 14 seconds (review 3.83.0, A14).
    /// </summary>
    public const int MaxConnections = 2_000;

    /// <summary>
    /// The longest value of a connection (deep review 3.84.0 outside-input, OI8): a name of megabytes went to the page, as text,
    /// tooltip and label, and with the import into every start. Two quoted names of 128 characters (a proxy user) fit.
    /// </summary>
    public const int MaxShown = 300;

    /// <summary>The columns hidden from agents: a list, one per line.</summary>
    public const int MaxHiddenColumns = 20_000;

    /// <summary>Whether a value is longer than anyone needs (<see cref="MaxShown"/>); the paths only count when they are taken.</summary>
    public static bool TooLong(ConnectionProfile profile) =>
        new[] { profile.Name, profile.Kind.Id, profile.User, profile.DefaultSchema, profile.Group, profile.AppEnvironment }
            .Concat(profile.Address switch
            {
                HostPortAddress hp => [hp.Host, hp.ServiceName, hp.Sid],
                TnsAliasAddress tns => [tns.Alias],
                _ => [],
            })
            .Any(text => text?.Length > MaxShown)
        || profile.AgentHiddenColumns?.Length > MaxHiddenColumns;

    /// <summary>A text of the file as the preview shows it: without invisible characters, cut at <see cref="MaxShown"/>.</summary>
    /// <param name="emoji">For names of connections (<see cref="VisibleText.Clean"/>).</param>
    public static string Shown(string? text, bool emoji = false)
    {
        if (text?.Length > MaxShown * 4)
        {
            text = text[..(MaxShown * 4)]; // megabytes are not cleaned just to be cut
        }

        var visible = VisibleText.Clean(text, emoji);
        return visible.Length <= MaxShown ? visible : visible[..(char.IsHighSurrogate(visible[MaxShown - 2]) ? MaxShown - 2 : MaxShown - 1)] + "…";
    }

    /// <summary>All entries of a zip together (a zip bomb could otherwise unpack 10,000 × 16 MB).</summary>
    public const long MaxZipBytes = 64 * 1024 * 1024;

    /// <summary>One zip entry, refusing anything larger than <see cref="MaxFileBytes"/> (whatever the header claims).</summary>
    /// <param name="unpacked">
    /// Grows by what was unpacked, also of an entry that turns out damaged or too large – no more than that: five damaged ones,
    /// counted in full, refused the whole file (code review R23, 9).
    /// </param>
    public static byte[] ReadEntry(ZipArchiveEntry entry, ref long unpacked)
    {
        if (entry.Length > MaxFileBytes)
        {
            throw new ConnectionImportException(ConnectionText.ImportFileTooLarge);
        }

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            unpacked += read;
            if (buffer.Length + read > MaxFileBytes)
            {
                throw new ConnectionImportException(ConnectionText.ImportFileTooLarge);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>A file from disk, refusing anything larger than <see cref="MaxFileBytes"/>.</summary>
    public static async Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            RefuseLarge(path);
            return await File.ReadAllBytesAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConnectionImportException(TextFormat.Format(ConnectionText.ImportUnreadable, ex.Message), ex);
        }
    }

    /// <inheritdoc cref="ReadFileAsync"/>
    public static byte[] ReadFile(string path)
    {
        try
        {
            RefuseLarge(path);
            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConnectionImportException(TextFormat.Format(ConnectionText.ImportUnreadable, ex.Message), ex);
        }
    }

    private static void RefuseLarge(string path)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new ConnectionImportException(ConnectionText.ImportFileTooLarge);
        }
    }
}
