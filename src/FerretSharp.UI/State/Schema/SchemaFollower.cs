using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// Tells a view that reads the dictionary itself when the schema was read anew – after DDL here or "Reload schema": a PL/SQL tab, the
/// synonyms or grants of a schema went on showing what they had read, without a word (deep review 3.86.0 schema-objects, A5). Asked only while
/// the view is shown, a hidden one follows when it comes to the front.
/// </summary>
internal sealed class SchemaFollower
{
    private (SchemaCache? Schema, int Reads)? _seen;

    /// <summary>Whether the schema was read anew since the last question; false the first time, and for another connect: the views are built anew.</summary>
    public bool Moved(SchemaCache? schema)
    {
        var before = _seen;
        _seen = (schema, schema?.Reads ?? 0);
        return before is { } seen && ReferenceEquals(seen.Schema, schema) && seen.Reads != _seen.Value.Reads;
    }
}
