using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>What happened to a column, as far as the C# project is concerned (WP-41).</summary>
public enum ColumnChangeKind
{
    /// <summary>A new column: a property and, if it says more than the name, a configuration line.</summary>
    Added,

    /// <summary>Length, precision, scale, character semantics or NULL changed: what the project configures is adjusted.</summary>
    Facets,

    /// <summary>The column is gone: the property and its configuration lines go too.</summary>
    Dropped,

    /// <summary>Renamed: the property keeps its name and gets the new column name (WP-104, decision of the user).</summary>
    Renamed,

    /// <summary>Another type: the property's C# type is replaced unless a converter or enum mapping decides it (WP-104); the same C# type adjusts the facets.</summary>
    TypeChanged,
}

/// <param name="Column">Its name before; for a new column its name.</param>
/// <param name="Before">The column as it was; null for a new one.</param>
/// <param name="After">The column as it is now; null for a dropped one.</param>
public sealed record ColumnChange(ColumnChangeKind Kind, string Column, ColumnInfo? Before, ColumnInfo? After)
{
    /// <summary>The project gets something from it: not from a new column it need not know (<see cref="ColumnInfo.CanStayUnknown"/>, WP-119).</summary>
    public bool ConcernsProject => Kind != ColumnChangeKind.Added || After is not { CanStayUnknown: true };
}

/// <summary>The changes between two states of a table that matter for the C# project (WP-41).</summary>
public static class ColumnChanges
{
    /// <summary>The changes a designer draft makes, before it runs (the preview).</summary>
    /// <param name="table">The table as it was before the draft.</param>
    public static IReadOnlyList<ColumnChange> Of(TableDetails table, TableDraft draft)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(draft);
        return Of(table, After(draft), RenamesOf(draft));
    }

    /// <summary>The columns a draft leaves, in its order.</summary>
    public static IReadOnlyList<ColumnInfo> After(TableDraft draft) => [.. draft.Columns.Where(c => !c.Dropped).Select(c => c.Column)];

    /// <summary>The columns a draft renames: old name → new name.</summary>
    public static IReadOnlyDictionary<string, string> RenamesOf(TableDraft draft) =>
        draft.Columns.Where(c => c is { Original: not null, Dropped: false } && c.Original != c.Column.Name)
            .ToDictionary(c => c.Original!, c => c.Column.Name, StringComparer.Ordinal);

    /// <summary>
    /// The foreign keys a draft adds, as far as they are complete: a new column of one gets the type of the key it references (deep
    /// review 3.84.0 code-write, GD9).
    /// </summary>
    public static IReadOnlyList<ForeignKeyInfo> ForeignKeysOf(TableRef table, TableDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return [.. draft.AddedConstraints
            .Where(c => c is { Type: ConstraintType.ForeignKey, References: not null, ReferencedColumns: not null } && c.ReferencedColumns.Count == c.Columns.Count)
            .Select(c => new ForeignKeyInfo(c.Name, table, c.Columns, c.References!, c.ReferencedColumns!, FkSource.Declared))];
    }

    /// <summary>
    /// The foreign keys with the columns they reference in <paramref name="table"/> itself by the names of before the renames, as the
    /// model has them: a key renamed in the same draft was not found (code review, 9). A new column under an old name is no key.
    /// </summary>
    public static IReadOnlyList<ForeignKeyInfo> ByOldNames(TableRef table, IReadOnlyList<ForeignKeyInfo> keys, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(renames);
        string Old(string column) => renames.FirstOrDefault(r => r.Value == column).Key ?? (renames.ContainsKey(column) ? "" : column);
        return renames.Count == 0 ? keys : [.. keys.Select(k => k.To == table ? k with { ToColumns = [.. k.ToColumns.Select(Old)] } : k)];
    }

    /// <summary>
    /// The changes between the table as it was and its columns now – after a run that may have stopped halfway, or several
    /// runs (review WP-41): a rename counts if the new name is there, else the column is looked for under its old name.
    /// Columns before in their order, then the new ones in theirs.
    /// </summary>
    /// <param name="renames">Old name → new name, as the drafts meant them.</param>
    public static IReadOnlyList<ColumnChange> Of(TableDetails before, IReadOnlyList<ColumnInfo> after, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(renames);
        var now = after.GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var assigned = new Dictionary<string, ColumnInfo>(StringComparer.Ordinal);
        // Renames first: "drop STATUS, rename STATUS_NEU to STATUS" must not give the new STATUS to the old one (second
        // review of WP-41). A rename counts if its target is there and it ran: its source is gone, or the target was no
        // column before (A → B with a new A), or the target was renamed away itself (A ↔ B; third review of WP-41). A target
        // that was there before, kept its name and whose source is still there means the rename did not run.
        var beforeNames = before.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var column in before.Columns)
        {
            if (renames.TryGetValue(column.Name, out var renamed) && renamed != column.Name
                && (!now.ContainsKey(column.Name) || !beforeNames.Contains(renamed) || renames.ContainsKey(renamed))
                && now.TryGetValue(renamed, out var moved) && matched.Add(moved.Name))
            {
                assigned[column.Name] = moved;
            }
        }

        // Then the same names, each column of now once.
        foreach (var column in before.Columns)
        {
            if (!assigned.ContainsKey(column.Name) && now.TryGetValue(column.Name, out var same) && matched.Add(same.Name))
            {
                assigned[column.Name] = same;
            }
        }

        var changes = new List<ColumnChange>();
        foreach (var column in before.Columns)
        {
            var current = assigned.GetValueOrDefault(column.Name);
            if (current is null)
            {
                changes.Add(new ColumnChange(ColumnChangeKind.Dropped, column.Name, column, null));
                continue;
            }

            if (current.Name != column.Name)
            {
                changes.Add(new ColumnChange(ColumnChangeKind.Renamed, column.Name, column, current));
            }

            if (current.DataType != column.DataType)
            {
                changes.Add(new ColumnChange(ColumnChangeKind.TypeChanged, column.Name, column, current));
            }
            else if (FacetsDiffer(column, current))
            {
                changes.Add(new ColumnChange(ColumnChangeKind.Facets, column.Name, column, current));
            }
        }

        changes.AddRange(after.Where(c => !matched.Contains(c.Name) && c.Name.Trim().Length > 0)
            .Select(c => new ColumnChange(ColumnChangeKind.Added, c.Name, null, c)));
        return changes;
    }

    /// <summary>NULL, precision, scale or – for a type with a length – length and its semantics differ.</summary>
    internal static bool FacetsDiffer(ColumnInfo before, ColumnInfo after) =>
        before.Nullable != after.Nullable || before.Precision != after.Precision || before.Scale != after.Scale
        || (OracleTypes.HasLength(after.DataType) && (before.Length != after.Length || before.CharSemantics != after.CharSemantics));
}
