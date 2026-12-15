namespace FerretSharp.Core.Schema;

/// <summary>
/// Relationships inferred from column names (WP-87, ADR 0068): a column named like the single-column primary key of exactly
/// one other table of the schema refers to that table (<c>AUFTRAG.SDKUNDE_ID</c> → <c>SDKUNDE.SDKUNDE_ID</c>). Nothing is
/// kept: they are worked out again whenever the schema or another source of relationships changes, and one disappears as
/// soon as a constraint or the C# model relates its column. Only by the same column name (decision of the user,
/// 2026-12-15) – the naming convention over table names (<c>KUNDE_ID</c> → <c>KUNDE.ID</c>) stays a suggestion of the
/// designer (<see cref="Design.ForeignKeyTargets"/>).
/// </summary>
public static class InferredRelations
{
    /// <summary>The relationships inferred, as <see cref="FkSource.Convention"/> without <see cref="ForeignKeyInfo.Audit"/>.</summary>
    /// <param name="owner">The schema browsed: source and target both belong to it, no synonym targets.</param>
    /// <param name="tables">The objects of the cache (<see cref="SchemaCache.Tables"/>).</param>
    /// <param name="primaryKeys">The primary keys by table.</param>
    /// <param name="columns">The columns named like a single-column key (<see cref="ISchemaReader.GetKeyNamedColumnsAsync"/>).</param>
    /// <param name="known">The relationships of the other sources: a column one of them starts from is related already.</param>
    /// <param name="auditTables">
    /// The audit tables of the connection's template: never a source – their relationships are their base table's
    /// (<see cref="SchemaCache.LinksOf"/>), and nothing leads into an audit table.
    /// </param>
    public static IReadOnlyList<ForeignKeyInfo> Infer(
        string owner,
        IReadOnlyList<TableSummary> tables,
        IReadOnlyDictionary<TableRef, IReadOnlyList<string>> primaryKeys,
        IReadOnlyList<KeyNamedColumn> columns,
        IEnumerable<ForeignKeyInfo> known,
        IReadOnlySet<TableRef> auditTables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(primaryKeys);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(auditTables);
        if (columns.Count == 0)
        {
            return [];
        }

        var own = tables.Where(t => t.Synonym is null && t.Owner == owner).ToDictionary(t => t.Ref);

        // A key name counts only if exactly one table has it as its single-column key: two (a 1:1 extension sharing its base
        // table's key name) say nothing about which one a column means.
        var targets = own.Values
            .Where(t => t.Kind == TableKind.Table && primaryKeys.GetValueOrDefault(t.Ref) is { Count: 1 })
            .GroupBy(t => primaryKeys[t.Ref][0], StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Ref, StringComparer.Ordinal);
        if (targets.Count == 0)
        {
            return [];
        }

        var related = known
            .SelectMany(fk => fk.FromColumns.Select(column => (fk.From, column)))
            .ToHashSet();
        var inferred = new List<ForeignKeyInfo>();
        foreach (var column in columns)
        {
            if (targets.TryGetValue(column.Column, out var target)
                && target != column.Table
                && own.ContainsKey(column.Table)
                && !auditTables.Contains(column.Table)
                && !related.Contains((column.Table, column.Column)))
            {
                inferred.Add(new ForeignKeyInfo(column.Column, column.Table, [column.Column], target, [column.Column], FkSource.Convention));
            }
        }

        return inferred;
    }
}
