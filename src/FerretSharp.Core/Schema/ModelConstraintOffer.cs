namespace FerretSharp.Core.Schema;

/// <summary>Whether a relationship without a constraint can get one ("Create constraint").</summary>
public enum ModelConstraintOffer
{
    /// <summary>Both sides are tables, the referenced columns are the primary key.</summary>
    Ready,

    /// <summary>
    /// Both sides are tables, but the referenced columns are not the primary key: a unique key may still fit – the designer
    /// says so once it has loaded the table (ORA-02270).
    /// </summary>
    NotPrimaryKey,

    /// <summary>A side is a view, a table reached through a synonym or not loaded: the designer cannot add it.</summary>
    NotTables,
}

/// <summary>
/// The one rule for the "Constraints" view, the report, the data quality check and the agents: two copies of it did not look for synonyms
/// and offered what the designer cannot do (review 3.86.0, A6).
/// </summary>
public static class ModelConstraintOffers
{
    /// <summary>A constraint can be created as it is.</summary>
    public static bool IsReady(ForeignKeyInfo relation, SchemaCache schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return Of(relation, schema.Find, schema.PrimaryKeyOf) == ModelConstraintOffer.Ready;
    }

    /// <summary>
    /// What "Create constraint" does for <paramref name="relation"/>: both sides must be tables of the schema the designer
    /// offers to reference (no view, no synonym). The primary key is known without a round trip, unique keys are not.
    /// </summary>
    public static ModelConstraintOffer Of(ForeignKeyInfo relation, Func<TableRef, TableSummary?> find, Func<TableRef, IReadOnlyList<string>> primaryKeyOf)
    {
        ArgumentNullException.ThrowIfNull(relation);
        static bool IsTable(TableSummary? table) => table is { Kind: TableKind.Table, Synonym: null };
        if (!IsTable(find(relation.From)) || !IsTable(find(relation.To)))
        {
            return ModelConstraintOffer.NotTables;
        }

        var key = primaryKeyOf(relation.To);
        return key.Count == relation.ToColumns.Count && key.ToHashSet(StringComparer.Ordinal).SetEquals(relation.ToColumns)
            ? ModelConstraintOffer.Ready
            : ModelConstraintOffer.NotPrimaryKey;
    }
}
