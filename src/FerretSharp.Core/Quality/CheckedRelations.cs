using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Quality;

/// <summary>Why the database does not vouch for a relationship (WP-43): the groups of the check.</summary>
public enum CheckedRelationKind
{
    /// <summary>A relationship of the C# model without a constraint.</summary>
    Model,

    /// <summary>A declared foreign key that is disabled or was never validated.</summary>
    NotEnforced,

    /// <summary>Inferred from the column name (WP-87): orphans also tell whether the guess holds.</summary>
    Inferred,
}

/// <summary>A relationship whose rows the check looks at.</summary>
/// <param name="FromTable">Its rows are of a table; those of a view may cost a lot to read and never get a constraint.</param>
/// <param name="ConstraintPossible">Two tables, and the referenced columns are the primary key: a foreign key can be created as it is.</param>
public sealed record CheckedRelation(ForeignKeyInfo Relation, CheckedRelationKind Kind, bool FromTable, bool ConstraintPossible)
{
    /// <summary>What it connects, whatever it is called or known from: a relationship of the model that got a constraint is the same one.</summary>
    public string Key { get; } = SchemaCache.PairsOf(Relation);
}

/// <summary>
/// The relationships to check (WP-43, decisions of the user 2026-12-28): all the schema knows except those an enabled and
/// validated constraint vouches for, and those of audit tables – there a row without its parent is normal as soon as one was deleted.
/// </summary>
/// <param name="AuditTables">How many audit tables the schema has: said, so nobody takes their orphans for checked.</param>
public sealed record CheckedRelations(IReadOnlyList<CheckedRelation> All, int AuditTables)
{
    public static readonly CheckedRelations None = new([], 0);

    public static CheckedRelations Of(SchemaCache schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var checkedOnes = new List<CheckedRelation>();
        foreach (var relation in schema.ForeignKeys.Where(r => !r.Enforced))
        {
            if (schema.Find(relation.From) is not { } from || schema.AuditBaseOf(relation.From) is not null)
            {
                continue; // not listed: nothing to open its rows with
            }

            var key = schema.PrimaryKeyOf(relation.To);
            var kind = relation.IsInferred ? CheckedRelationKind.Inferred
                : relation.Source == FkSource.Declared ? CheckedRelationKind.NotEnforced
                : CheckedRelationKind.Model;
            checkedOnes.Add(new(relation, kind, from.Kind == TableKind.Table,
                kind != CheckedRelationKind.NotEnforced && from.Kind == TableKind.Table && schema.Find(relation.To)?.Kind == TableKind.Table
                && key.Count > 0 && key.Count == relation.ToColumns.Count && !key.Except(relation.ToColumns, StringComparer.Ordinal).Any()));
        }

        return new(
            [
                .. checkedOnes.DistinctBy(r => r.Key).OrderBy(r => r.Kind).ThenByDescending(r => r.FromTable)
                    .ThenBy(r => r.Relation.From.Name, StringComparer.Ordinal).ThenBy(r => string.Join(',', r.Relation.FromColumns), StringComparer.Ordinal),
            ],
            schema.Tables.Count(t => schema.AuditBaseOf(t.Ref) is not null));
    }
}
