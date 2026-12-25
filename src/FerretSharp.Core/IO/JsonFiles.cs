using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FerretSharp.Core.IO;

/// <summary>
/// How FerretSharp's own JSON files are written (connections, settings, workspaces, recent connections, saved comparisons):
/// indented, camelCase, enums as text, nulls left out, umlauts and <c>+</c> as they are (files for people to read, not
/// HTML). One place, so the stores cannot drift apart.
/// </summary>
internal static class JsonFiles
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>As <see cref="Options"/>, without indentation: for caches nobody reads by hand (review 3.44.0, A11).</summary>
    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    /// <summary>
    /// The <c>version</c> of a document, read before the document itself – also one written as text by hand: <see cref="Options"/>
    /// read it as the number it is, while <c>TryGetInt32</c> alone throws (deep review 3.84.0 outside-input). Null without one.
    /// </summary>
    public static int? VersionOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version))
        {
            return null;
        }

        return version.ValueKind switch
        {
            JsonValueKind.Number when version.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(version.GetRawText().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        };
    }
}
