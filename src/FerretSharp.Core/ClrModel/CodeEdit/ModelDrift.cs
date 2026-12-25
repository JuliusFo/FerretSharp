using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>What a difference between the C# model and a mapped table asks of the project (WP-104).</summary>
public enum DriftKind
{
    /// <summary>A column no property maps: a property is added.</summary>
    Add,

    /// <summary>A property whose column is gone: column renamed – the property keeps its name, the column name is written.</summary>
    Rename,

    /// <summary>NULL, length or precision differ: what the project configures is adjusted.</summary>
    Facets,

    /// <summary>The C# type cannot read the column (or an integer no longer holds it): the property's type is replaced.</summary>
    Type,

    /// <summary>A property whose column is gone: the property and its configuration lines go.</summary>
    Remove,
}

/// <summary>One line of the preview: a difference, checked or not.</summary>
/// <param name="Id">Stable for the table: kind and column or property (<c>add|FAX</c>, <c>remove|Fax</c>).</param>
/// <param name="Property">The entity's property; null for <see cref="DriftKind.Add"/>.</param>
/// <param name="Column">The table's column; null for <see cref="DriftKind.Remove"/>.</param>
/// <param name="Detail">What the model check says about it (facets, type); null otherwise.</param>
public sealed record DriftRow(string Id, DriftKind Kind, PropertyExport? Property, ColumnInfo? Column, string? Detail, bool Checked);

/// <summary>
/// What the user chose in the preview, only where it differs from the preselection: a row checked or unchecked, a property
/// assigned to another column than suggested (or to none – null).
/// </summary>
public sealed record DriftChoice(IReadOnlyDictionary<string, bool> Checks, IReadOnlyDictionary<string, string?> Renames)
{
    public static readonly DriftChoice Default = new(new Dictionary<string, bool>(), new Dictionary<string, string?>());

    public DriftChoice Check(string id, bool value) => this with { Checks = new Dictionary<string, bool>(Checks, StringComparer.Ordinal) { [id] = value } };

    public DriftChoice Rename(string property, string? column) =>
        this with { Renames = new Dictionary<string, string?>(Renames, StringComparer.Ordinal) { [property] = column } };

    /// <summary>The same choices: a record compares the dictionaries by reference.</summary>
    public string Key => string.Join("|", Checks.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}"))
                         + "#" + string.Join("|", Renames.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key}={r.Value}"));
}

/// <summary>
/// The differences between the C# model and a mapped table, as changes for the project (WP-104, ADR 0050 addendum): the
/// model is brought in line with the table whatever changed it – the designer, the SQL editor, the schema compare, a
/// colleague. Only the leading entity of the table (<see cref="ClrModelMapping.EntityOf"/>) is written; others are named.
/// Preselection (decision of the user, 2026-12-05): add, facets, type and a rename pair on; remove never – a property
/// without column may also mean "wrong connection" or "database older than the code".
/// </summary>
public sealed class ModelDrift
{
    private ModelDrift(
        EntityMapping entity, IReadOnlyList<ColumnInfo> unmapped, IReadOnlyList<PropertyExport> orphans,
        IReadOnlyList<(PropertyExport Property, ColumnInfo Column, DriftKind Kind, string Detail, bool Checked)> mismatched,
        IReadOnlyDictionary<string, string> suggestedRenames, IReadOnlyList<string> otherEntities, IReadOnlySet<string> newColumns)
    {
        Entity = entity;
        _newColumns = newColumns;
        Unmapped = unmapped;
        Orphans = orphans;
        Mismatched = mismatched;
        SuggestedRenames = suggestedRenames;
        OtherEntities = otherEntities;
    }

    private readonly IReadOnlySet<string> _newColumns;

    public EntityMapping Entity { get; }

    public TableRef Table => Entity.Table.Ref;

    /// <summary>Columns of the table no property of any of its entities maps, in their order.</summary>
    public IReadOnlyList<ColumnInfo> Unmapped { get; }

    /// <summary>Properties of the leading entity whose column is not in the table.</summary>
    public IReadOnlyList<PropertyExport> Orphans { get; }

    /// <summary>Properties of the leading entity whose column does not fit them, as facets or type.</summary>
    public IReadOnlyList<(PropertyExport Property, ColumnInfo Column, DriftKind Kind, string Detail, bool Checked)> Mismatched { get; }

    /// <summary>
    /// Property → column: a property without column and a column without property of the same table, each the other's only
    /// candidate, whose type, length and precision fit (NULL may differ – then the facet comes along; decision of the user).
    /// Preselected only if the column came while the app ran (<see cref="ClrModelMapping.NewColumns"/>): one that never had
    /// a property is more likely an old column the code does not use than the renamed one (review WP-104).
    /// </summary>
    public IReadOnlyDictionary<string, string> SuggestedRenames { get; }

    /// <summary>Other entities of the table (owned types, table splitting): named, not written.</summary>
    public IReadOnlyList<string> OtherEntities { get; }

    /// <summary>
    /// The differences of a mapped table; null if no entity maps it, or for the view of an entity that also maps a table:
    /// the table leads – a column name, property or facet written for the view would change the table's mapping too, and
    /// the two would undo each other (review WP-104).
    /// </summary>
    public static ModelDrift? Of(ClrModelMapping mapping, TableRef table)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        return Of(mapping, table, mapping.Issues.Where(i => i.Table == table), mapping.ColumnMismatches.Where(m => m.Table.Ref == table));
    }

    /// <param name="issues">The mapping's issues of the table.</param>
    /// <param name="mismatches">The mapping's mismatches of the table.</param>
    private static ModelDrift? Of(ClrModelMapping mapping, TableRef table, IEnumerable<MappingIssue> issues, IEnumerable<ColumnMismatch> mismatches)
    {
        if (mapping.EntityOf(table) is not { } entity
            || OnView(entity.Table) && mapping.Entities.Any(e => e.Entity == entity.Entity && !OnView(e.Table)))
        {
            return null;
        }

        var columns = mapping.ColumnsOf(table);
        var issueList = issues.ToList();
        var unmapped = issueList
            .Where(i => i is { Kind: MappingIssueKind.ColumnWithoutProperty, Column: not null })
            .Select(i => columns.FirstOrDefault(c => c.Name == i.Column))
            .OfType<ColumnInfo>()
            .OrderBy(c => c.Position)
            .ToList();
        var orphans = issueList
            .Where(i => i is { Kind: MappingIssueKind.PropertyWithoutColumn, Property: not null } && i.Entity == entity.Entity.Name)
            .Select(i => entity.Entity.Properties.FirstOrDefault(p => p.Name == i.Property))
            .OfType<PropertyExport>()
            .Distinct()
            .ToList();
        var mismatched = new List<(PropertyExport, ColumnInfo, DriftKind, string, bool)>();
        var readOnly = OnView(entity.Table);
        foreach (var group in mismatches.Where(m => m.Entity == entity.Entity).GroupBy(m => m.Property))
        {
            if (KindOf(group.Key, group.First().Column, group.ToList(), readOnly) is { } kind)
            {
                mismatched.Add((group.Key, group.First().Column, kind.Kind, string.Join(" ", group.Select(m => m.Message)), kind.Checked));
            }
        }

        var others = mapping.EntitiesOf(table).Where(e => e.Entity != entity.Entity).Select(e => ClrModelMapping.ShortName(e.Entity.ClrType)).Distinct().ToList();
        var fresh = unmapped.Where(c => mapping.NewColumns.Contains((table, c.Name))).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        return new ModelDrift(entity, unmapped, orphans, [.. mismatched.OrderBy(m => m.Item2.Position)],
            SuggestRenames(entity, unmapped, orphans), others, fresh);
    }

    /// <summary>A view of the entity: NULL there is only a hint (Oracle reports outer-joined columns as nullable).</summary>
    private bool ReadOnly => OnView(Entity.Table);

    /// <summary>A view or materialized view, no table (review 3.75.0, B6: the check stood three times).</summary>
    private static bool OnView(TableSummary table) => table.Kind != TableKind.Table;

    /// <summary>The lines of the preview with the user's choices, columns in their order, properties without column last.</summary>
    public IReadOnlyList<DriftRow> Rows(DriftChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var renames = RenamesOf(choice);
        var rows = new List<(int Order, DriftRow Row)>();
        foreach (var property in Orphans)
        {
            if (renames.TryGetValue(property.Name, out var target))
            {
                var column = Unmapped.First(c => c.Name == target);
                var id = $"rename|{property.Name}";
                var preselected = choice.Renames.ContainsKey(property.Name) || _newColumns.Contains(column.Name); // the user's own, or a new column
                rows.Add((column.Position, new DriftRow(id, DriftKind.Rename, property, column, null, choice.Checks.GetValueOrDefault(id, preselected))));
            }
            else
            {
                var id = $"remove|{property.Name}";
                rows.Add((int.MaxValue, new DriftRow(id, DriftKind.Remove, property, null, null, choice.Checks.GetValueOrDefault(id, false))));
            }
        }

        foreach (var (property, column, kind, detail, preselected) in Mismatched)
        {
            var id = $"{(kind == DriftKind.Type ? "type" : "facets")}|{property.Name}";
            rows.Add((column.Position, new DriftRow(id, kind, property, column, detail, choice.Checks.GetValueOrDefault(id, preselected))));
        }

        var targets = renames.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var column in Unmapped.Where(c => !targets.Contains(c.Name)))
        {
            var id = $"add|{column.Name}";
            rows.Add((column.Position, new DriftRow(id, DriftKind.Add, null, column, null, choice.Checks.GetValueOrDefault(id, true))));
        }

        return [.. rows.OrderBy(r => r.Order).ThenBy(r => r.Row.Kind).Select(r => r.Row)];
    }

    /// <summary>
    /// The checked rows as the changes <see cref="EntityCodeChanges.Plan"/> takes – the same a designer draft gives. "Before"
    /// is the column as the model sees it (configured length, precision, NULL), so only what differs is touched.
    /// </summary>
    public IReadOnlyList<ColumnChange> Changes(DriftChoice choice)
    {
        var changes = new List<ColumnChange>();
        foreach (var row in Rows(choice).Where(r => r.Checked))
        {
            switch (row.Kind)
            {
                case DriftKind.Add:
                    changes.Add(new ColumnChange(ColumnChangeKind.Added, row.Column!.Name, null, row.Column));
                    break;
                case DriftKind.Remove:
                    changes.Add(new ColumnChange(ColumnChangeKind.Dropped, row.Property!.Column!, ModelColumn(row.Property, null), null));
                    break;
                case DriftKind.Facets:
                    changes.Add(new ColumnChange(ColumnChangeKind.Facets, row.Column!.Name, ModelColumn(row.Property!, row.Column), Target(row.Property!, row.Column, Check(row))));
                    break;
                case DriftKind.Type:
                    changes.Add(new ColumnChange(ColumnChangeKind.TypeChanged, row.Column!.Name, ModelColumn(row.Property!, row.Column), Target(row.Property!, row.Column, Check(row))));
                    break;
                case DriftKind.Rename:
                    // Under the old name: the plan finds the property through the model's column (EntityCodeChanges.PropertyOf).
                    var old = row.Property!.Column!;
                    var before = ModelColumn(row.Property, row.Column) with { Name = old };
                    var check = Check(row);
                    var target = Target(row.Property, row.Column!, check);
                    changes.Add(new ColumnChange(ColumnChangeKind.Renamed, old, before, target));
                    // A type change the preview would not preselect (a bool without converter on a text column: a converter
                    // forgotten) does not come along with a rename either – only the column name is written (review WP-104).
                    if (KindOf(row.Property, row.Column!, check, ReadOnly) is { Checked: true, Kind: var kind })
                    {
                        changes.Add(new ColumnChange(kind == DriftKind.Type ? ColumnChangeKind.TypeChanged : ColumnChangeKind.Facets, old, before, target));
                    }

                    break;
            }
        }

        return changes;

        List<ColumnMismatch> Check(DriftRow row) => ColumnTypeCheck.Check(Entity.Entity, row.Property!, Entity.Table, row.Column!, readOnly: ReadOnly).ToList();
    }

    /// <summary>
    /// For each mapped table its differences as keys (<c>add|FAX</c>): after DDL, a table with a key it did not have before
    /// has new differences (decision of the user: old ones of the model report do not count).
    /// </summary>
    public static IReadOnlyDictionary<TableRef, IReadOnlySet<string>> KeysOf(ClrModelMapping? mapping) =>
        AllOf(mapping).ToDictionary(d => d.Key, d =>
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            ids.UnionWith(d.Value.Unmapped.Select(c => $"add|{c.Name}"));
            ids.UnionWith(d.Value.Orphans.Select(p => $"remove|{p.Name}"));
            ids.UnionWith(d.Value.Mismatched.Select(m => $"{m.Kind}|{m.Property.Name}|{m.Detail}"));
            return (IReadOnlySet<string>)ids;
        });

    /// <summary>The mapped tables with at least one difference, each with its drift (the model report's buttons).</summary>
    public static IReadOnlyDictionary<TableRef, ModelDrift> AllOf(ClrModelMapping? mapping)
    {
        var drifts = new Dictionary<TableRef, ModelDrift>();
        if (mapping is null)
        {
            return drifts;
        }

        // Grouped once: a search through all issues per table was ~1–2 million comparisons per refresh at 425 tables (review WP-104).
        var issues = mapping.Issues.Where(i => i.Table is not null).ToLookup(i => i.Table!);
        var mismatches = mapping.ColumnMismatches.ToLookup(m => m.Table.Ref);
        foreach (var table in mapping.Entities.Select(e => e.Table.Ref).Distinct())
        {
            if (Of(mapping, table, issues[table], mismatches[table]) is { } drift && drift.Unmapped.Count + drift.Orphans.Count + drift.Mismatched.Count > 0)
            {
                drifts[table] = drift;
            }
        }

        return drifts;
    }

    /// <summary>
    /// The preview has a row for this mismatch of the model report: a property of the leading entity whose difference changes
    /// code – not a mere hint (BYTE semantics, a time zone) nor another entity of the table (review WP-104).
    /// </summary>
    public bool Treats(ColumnMismatch mismatch)
    {
        ArgumentNullException.ThrowIfNull(mismatch);
        return mismatch.Entity == Entity.Entity && Mismatched.Any(m => m.Property == mismatch.Property);
    }

    /// <summary>The preview has a row for this issue of the model report: a column without property, a property of the leading entity without column.</summary>
    public bool Treats(MappingIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.Kind switch
        {
            MappingIssueKind.ColumnWithoutProperty => Unmapped.Any(c => c.Name == issue.Column),
            MappingIssueKind.PropertyWithoutColumn => issue.Entity == Entity.Entity.Name && Orphans.Any(p => p.Name == issue.Property),
            _ => false,
        };
    }

    /// <summary>The tables that have a difference now that they did not have before, in the order of <paramref name="after"/>.</summary>
    public static IReadOnlyList<TableRef> NewIn(IReadOnlyDictionary<TableRef, IReadOnlySet<string>> before, IReadOnlyDictionary<TableRef, IReadOnlySet<string>> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return [.. after.Where(a => !before.TryGetValue(a.Key, out var old) || a.Value.Any(k => !old.Contains(k))).Select(a => a.Key)];
    }

    /// <summary>The number of rows the preview would show (the bar of the "Columns" view).</summary>
    public int Count => Rows(DriftChoice.Default).Count;

    /// <summary>The suggested renames with the user's assignments; an assignment to a column that is not free is left out.</summary>
    private Dictionary<string, string> RenamesOf(DriftChoice choice)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        var free = Unmapped.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        // The user's own first: a column they chose wins over a suggestion that would take it.
        foreach (var (property, column) in choice.Renames)
        {
            if (column is not null && Orphans.Any(p => p.Name == property) && free.Remove(column))
            {
                renames[property] = column;
            }
        }

        foreach (var (property, column) in SuggestedRenames)
        {
            if (!choice.Renames.ContainsKey(property) && free.Remove(column))
            {
                renames[property] = column;
            }
        }

        return renames;
    }

    /// <summary>
    /// Mismatches of a property as one row: the type, or an integer that no longer holds the column (its C# type would
    /// change: <c>int</c> → <c>long</c>), else the facets. Type hints that are no error (a time zone lost, a RAW of another
    /// length) give no row – there is no type to write that the project would want.
    /// </summary>
    /// <param name="readOnly">A view: NULL counts only from a warning, which a view never gives (review WP-104).</param>
    private static (DriftKind Kind, bool Checked)? KindOf(PropertyExport property, ColumnInfo column, IReadOnlyList<ColumnMismatch> mismatches, bool readOnly)
    {
        if (mismatches.Count == 0)
        {
            return null;
        }

        if (mismatches.Any(m => m is { Kind: ColumnMismatchKind.Type, Severity: MismatchSeverity.Error }))
        {
            // A bool without converter on a text column: a converter forgotten (the check says so), not a string meant – the
            // row is offered, not preselected (review WP-104).
            var forgotten = property is { ClrType: "bool", Converter: null } && ColumnCategories.Of(column) == ColumnCategory.Text;
            return (DriftKind.Type, !forgotten);
        }

        var integer = property.ClrType is "byte" or "short" or "int" or "long" && property.Converter is null;
        if (integer && mismatches.Any(m => m.Kind == ColumnMismatchKind.Precision) && PropertyCode.DefaultType(column) != property.ClrType)
        {
            return (DriftKind.Type, true);
        }

        // Only where the model's facets differ from the column's: a hint like "BYTE semantics" changes no number in the code.
        return mismatches.Any(m => m.Kind is ColumnMismatchKind.Length or ColumnMismatchKind.Precision
                                   || m is { Kind: ColumnMismatchKind.Nullability, Severity: not MismatchSeverity.Hint })
               && ColumnChanges.FacetsDiffer(ModelColumn(property, column), Target(property, column, mismatches))
            ? (DriftKind.Facets, true)
            : null;
    }

    /// <summary>
    /// The column the code is brought to: the table's facets where the check reported them, the model's else – the row names a
    /// length too long, not the <c>?</c> of a string, which is no difference on Oracle (deep review 3.84.0 code-write, GD16). So a
    /// view keeps the model's NULL: Oracle reports outer-joined view columns as nullable, only a hint (review WP-104).
    /// </summary>
    private static ColumnInfo Target(PropertyExport property, ColumnInfo column, IReadOnlyList<ColumnMismatch> mismatches)
    {
        var model = ModelColumn(property, column);
        bool Reported(ColumnMismatchKind kind) => mismatches.Any(m => m.Kind == kind);
        if (mismatches.Any(m => m is { Kind: ColumnMismatchKind.Type, Severity: MismatchSeverity.Error }))
        {
            return mismatches[0].Table.Kind != TableKind.Table ? column with { Nullable = model.Nullable } : column; // another type: nothing of the model's fits it, and the check looked no further
        }

        var (length, number) = (Reported(ColumnMismatchKind.Length), Reported(ColumnMismatchKind.Precision));
        return column with
        {
            Nullable = mismatches.Any(m => m is { Kind: ColumnMismatchKind.Nullability, Severity: not MismatchSeverity.Hint }) ? column.Nullable : model.Nullable,
            Length = length ? column.Length : model.Length,
            Precision = number ? column.Precision : model.Precision,
            Scale = number ? column.Scale : model.Scale,
        };
    }

    /// <summary>The column as the model describes it: configured length, precision and scale, EF's NULL; the rest as the table has it.</summary>
    private static ColumnInfo ModelColumn(PropertyExport property, ColumnInfo? column)
    {
        var basis = column ?? new ColumnInfo(property.Column ?? property.Name, "VARCHAR2", null, false, null, null, true, false, null, 0);
        return basis with
        {
            Name = property.Column ?? basis.Name,
            Nullable = property.ColumnNullable ?? property.Nullable,
            Length = property.MaxLength ?? basis.Length,
            Precision = property.Precision ?? basis.Precision,
            Scale = property.Scale ?? basis.Scale,
        };
    }

    private static Dictionary<string, string> SuggestRenames(EntityMapping entity, IReadOnlyList<ColumnInfo> unmapped, IReadOnlyList<PropertyExport> orphans)
    {
        var fits = orphans.ToDictionary(
            p => p.Name,
            p => unmapped.Where(c => !ColumnTypeCheck.Check(entity.Entity, p, entity.Table, c, readOnly: entity.Table.Kind != TableKind.Table)
                .Any(m => m.Kind != ColumnMismatchKind.Nullability)).Select(c => c.Name).ToList(),
            StringComparer.Ordinal);
        var suggestions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (property, columns) in fits)
        {
            if (columns is [var column] && fits.Count(f => f.Value.Contains(column, StringComparer.Ordinal)) == 1)
            {
                suggestions[property] = column;
            }
        }

        return suggestions;
    }
}
