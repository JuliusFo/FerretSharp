using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// Tells a view that reads the dictionary itself when the schema was read anew – after DDL here or "Reload schema": a PL/SQL tab, the
/// synonyms or grants of a schema went on showing what they had read, without a word (deep review 3.86.0 schema-objects, A5). Asked only while
/// the view is shown, a hidden one follows when it comes to the front.
/// </summary>
internal sealed class SchemaFollower
{
    private (SchemaCache? Schema, DateTimeOffset? ReadAt, bool FromCache)? _seen;

    /// <summary>Whether the schema was read anew since the last question; false the first time.</summary>
    public bool Moved(SchemaCache? schema)
    {
        var now = (schema, schema?.LoadedAt, schema?.IsFromCache == true);
        var before = _seen;
        _seen = now;

        // The check of a schema shown from the cache is no change: the view did not read that from the cache.
        return before is { } seen && ReferenceEquals(seen.Schema, schema) && seen.ReadAt != now.LoadedAt && !seen.FromCache;
    }
}
