using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

public enum MappingIssueKind
{
    /// <summary>The entity's table or view is not in the schema (not created yet, dropped, other schema).</summary>
    EntityWithoutTable,

    /// <summary>
    /// The entity's table or view is in the database, but not in the list of the browsed schema (a grant without synonym, a synonym
    /// over a database link): its queries work, FerretSharp shows no names and compares nothing.
    /// </summary>
    EntityNotListed,

    /// <summary>A property's column is not in the table.</summary>
    PropertyWithoutColumn,

    /// <summary>A column of a mapped table that no property maps.</summary>
    ColumnWithoutProperty,

    /// <summary>
    /// Table or column exists only in another letter case. EF Core quotes identifiers on Oracle, so the project's queries
    /// would not find it; FerretSharp still matches it for the display.
    /// </summary>
    CaseMismatch,
}

/// <param name="Entity">Entity name (CLR full name) if the issue belongs to one.</param>
public sealed record MappingIssue(MappingIssueKind Kind, string? Entity, string? Property, TableRef? Table, string? Column, string Message)
{
    /// <summary>The entity's CLR type, for its short name: <see cref="Entity"/> writes generic and owned types in EF Core's own way.</summary>
    public string? ClrType { get; init; }
}

/// <summary>An entity and the table (or view) it maps to; <see cref="Properties"/> by column name.</summary>
public sealed record EntityMapping(EntityExport Entity, TableSummary Table, IReadOnlyDictionary<string, PropertyExport> Properties);

/// <summary>
/// The C# model laid over the database (the annotation layer, CLAUDE.md section 2): which entity and property belong to
/// a table and column, and where model and database differ. The schema records stay as they are; this sits beside them,
/// addressed by (owner, table, column).
/// </summary>
public sealed class ClrModelMapping
{
    private readonly Dictionary<TableRef, List<EntityMapping>> _byTable;

    private readonly ILookup<(TableRef Table, string Column), ColumnMismatch> _mismatchesByColumn;

    private readonly Dictionary<TableRef, IReadOnlyList<ColumnInfo>> _columns;

    private readonly Dictionary<(TableRef Table, string Column), string> _others;

    private readonly HashSet<TableRef> _split;

    private ClrModelMapping(
        ModelExport model, List<EntityMapping> entities, List<MappingIssue> issues, List<ColumnMismatch> mismatches,
        Dictionary<TableRef, IReadOnlyList<ColumnInfo>> columns, Dictionary<(TableRef, string), string> others, HashSet<TableRef> split, string defaultOwner)
    {
        Model = model;
        DefaultOwner = defaultOwner;
        _columns = columns;
        _others = others;
        _split = split;
        Entities = entities;
        Issues = issues;
        ColumnMismatches = mismatches;
        _byTable = entities.GroupBy(e => e.Table.Ref).ToDictionary(g => g.Key, g => g.ToList());
        _mismatchesByColumn = mismatches.ToLookup(m => (m.Table.Ref, m.Column.Name));
        ForeignKeys = RelationshipsOf(entities);
    }

    /// <summary>Properties whose column does not fit them (type, NULL, length, precision), most severe first.</summary>
    public IReadOnlyList<ColumnMismatch> ColumnMismatches { get; }

    /// <summary>The mismatches of one column (several entities may share it).</summary>
    public IEnumerable<ColumnMismatch> MismatchesOf(TableRef table, string column) => _mismatchesByColumn[(table, column)];

    /// <summary>
    /// The model's relationships as foreign keys between tables (<see cref="FkSource.ClrModel"/>), named after the
    /// navigation (<c>Auftrag.Kunde</c>). Whether the database declares them too is up to <see cref="SchemaCache"/>.
    /// </summary>
    public IReadOnlyList<ForeignKeyInfo> ForeignKeys { get; }

    public ModelExport Model { get; }

    /// <summary>The schema a table without one means: the model's default schema, else the connection's.</summary>
    public string DefaultOwner { get; }

    /// <summary>Entities found in the schema – one entry per table or view (an entity on both has two).</summary>
    public IReadOnlyList<EntityMapping> Entities { get; }

    /// <summary>How many entities were found in the schema (each counted once).</summary>
    public int MappedEntityCount => Entities.Select(e => e.Entity).Distinct().Count();

    public IReadOnlyList<MappingIssue> Issues { get; }

    /// <summary>The entity of a table: the one that stands for its rows if several share it (<see cref="Rank"/>).</summary>
    public EntityMapping? EntityOf(TableRef table) => _byTable.GetValueOrDefault(table)?[0];

    /// <summary>Every entity of a table, <see cref="EntityOf"/> first, owned ones last; empty without one.</summary>
    public IEnumerable<EntityMapping> EntitiesOf(TableRef table) => _byTable.GetValueOrDefault(table) ?? [];

    /// <summary>
    /// The columns of a mapped table or view as read when matching (WP-72: the report shows their types and writes property
    /// code without a query of its own); empty for any other table.
    /// </summary>
    public IReadOnlyList<ColumnInfo> ColumnsOf(TableRef table) => _columns.GetValueOrDefault(table) ?? [];

    /// <summary>
    /// Columns without property that came while the app ran (a remap after DDL, "Schema neu laden", the check of a cached
    /// schema): only those make a preselected rename pair (review WP-104) – a column that never had a property is no
    /// renamed one. Empty after the first load of a model.
    /// </summary>
    public IReadOnlySet<(TableRef Table, string Column)> NewColumns { get; private set; } = new HashSet<(TableRef, string)>();

    /// <summary>
    /// Takes the new columns over from the mapping this one replaces; with <paramref name="schemaChanged"/> also those
    /// without property here that had one or were not there before. Call before the mapping is published.
    /// </summary>
    internal ClrModelMapping Since(ClrModelMapping? previous, bool schemaChanged)
    {
        if (previous is null)
        {
            return this;
        }

        var unmapped = Unmapped(this);
        var known = schemaChanged ? Unmapped(previous) : null;
        NewColumns = unmapped.Where(c => previous.NewColumns.Contains(c) || known is not null && !known.Contains(c)).ToHashSet();
        return this;

        static HashSet<(TableRef, string)> Unmapped(ClrModelMapping mapping) =>
            mapping.Issues.Where(i => i is { Kind: MappingIssueKind.ColumnWithoutProperty, Table: not null, Column: not null }).Select(i => (i.Table!, i.Column!)).ToHashSet();
    }

    public PropertyExport? PropertyOf(TableRef table, string column) =>
        _byTable.TryGetValue(table, out var entities)
            ? entities.Select(e => e.Properties.GetValueOrDefault(column)).FirstOrDefault(p => p is not null)
            : null;

    /// <summary>
    /// What a column holds that no property of an entity maps, but EF does (<see cref="EntityExport.OtherColumns"/>):
    /// <c>Adresse.Strasse</c> of a complex type; null for any other column.
    /// </summary>
    public string? OtherPathOf(TableRef table, string column) => _others.GetValueOrDefault((table, column));

    /// <summary>A further table of an entity split over several (<see cref="EntityExport.SplitTables"/>): without entity of its own, but none is missing.</summary>
    public bool IsSplitTable(TableRef table) => _split.Contains(table);

    /// <summary>
    /// Matches every entity to its table or view (exact name; a synonym of the browsed schema; otherwise in another
    /// letter case, reported) and every property to its column, and lists the differences – also of type, NULL, length
    /// and precision (<see cref="ColumnTypeCheck"/>).
    /// </summary>
    /// <param name="progress">The current step, for the model page.</param>
    public static async Task<ClrModelMapping> BuildAsync(
        ModelExport model, SchemaCache schema, CancellationToken cancellationToken, IProgress<string>? progress = null)
    {
        var entities = new List<EntityMapping>();
        var issues = new List<MappingIssue>();
        var defaultOwner = model.DefaultSchema ?? schema.Owner;

        // A model file may hold very many entities: no search of all tables for each, and a newer load or a disconnect ends it
        // (deep review 3.84.0 clr-model, MG-7).
        var anyCase = new Dictionary<string, TableSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in schema.Tables)
        {
            anyCase.TryAdd(table.Ref.ToString(), table);
        }

        var candidatesOf = new List<(EntityExport Entity, List<Candidate> Candidates)>();
        foreach (var entity in model.Entities)
        {
            // Queries use the view if the entity has one; a table beside it serves SaveChanges only. Conventions often give
            // every entity a table name, also those on views – that table not existing is no difference worth reporting, a
            // missing view is: every query fails, whatever the table (deep review 3.84.0 clr-model, MD8).
            // Neither: keyless types on raw SQL, shared-type entities without a table – nothing to show.
            var candidates = new List<Candidate>();
            if (entity.View is { } viewName)
            {
                candidates.Add(new(new TableRef(entity.ViewSchema ?? defaultOwner, viewName), true));
            }

            if (entity.Table is { } tableName)
            {
                candidates.Add(new(new TableRef(entity.Schema ?? defaultOwner, tableName), false));
            }

            candidatesOf.Add((entity, candidates));
        }

        // The further tables of an entity split over several; without them each of its queries fails, too (code review of R21, 10).
        var splitTables = model.Entities.SelectMany(e => e.SplitTables ?? [], (e, s) => (Entity: e, Table: new Candidate(new TableRef(s.Schema ?? defaultOwner, s.Table), s.IsView)))
            .DistinctBy(s => s.Table.Name).ToList();

        // The list holds the browsed schema and the targets of its synonyms, one entry per object: what is missing there may exist
        // all the same (deep review 3.84.0 clr-model, MD9). One question for all of them.
        var unlisted = candidatesOf.Where(c => c.Candidates.Count > 0).Select(c => c.Candidates[0].Name).Concat(splitTables.Select(s => s.Table.Name))
            .Where(n => Locate(schema, n) is null).ToHashSet();
        Dictionary<TableRef, TableRef?> elsewhere = [];
        if (unlisted.Count > 0)
        {
            try
            {
                elsewhere = (await schema.GetExistingAsync(unlisted, cancellationToken)).DistinctBy(e => e.Name).ToDictionary(e => e.Name, e => e.Target);
            }
            catch (DatabaseException ex) when (!ex.IsConnectionLost)
            {
                // It only words an issue more exactly: without an answer the names count as missing, and the model is there all the
                // same (code review of R21, 4). A lost connection ends the load, the columns could not be read either.
            }
        }

        var located = new List<(EntityExport Entity, TableSummary Table, bool IsView)>();
        foreach (var (entity, candidates) in candidatesOf)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < candidates.Count; i++)
            {
                if ((Locate(schema, candidates[i].Name) ?? (i == 0 ? NotLocated(entity, candidates[i]) : null)) is { } table)
                {
                    located.Add((entity, table, candidates[i].IsView));
                }
            }
        }

        // An entity split over several tables reads the others with every query: they have an entity, but it is the one of the first –
        // a property added for one of their columns would go there (deep review 3.84.0 clr-model, MD10).
        var split = splitTables.Select(s => (Locate(schema, s.Table.Name) ?? NotLocated(s.Entity, s.Table))?.Ref).OfType<TableRef>().ToHashSet();

        // What a name means that the list does not have: another synonym of a listed object, or an issue – with the table if only
        // the letter case differs.
        TableSummary? NotLocated(EntityExport entity, Candidate candidate)
        {
            var (name, isView) = candidate;
            var exists = elsewhere.TryGetValue(name, out var target)
                         || name.Owner == schema.Owner && elsewhere.TryGetValue(new TableRef(SynonymInfo.PublicOwner, name.Name), out target);
            if (target is not null && schema.Find(target) is { } listed)
            {
                return listed;
            }

            if (exists)
            {
                issues.Add(new MappingIssue(MappingIssueKind.EntityNotListed, entity.Name, null, name, null,
                    TextFormat.Format(ClrModelText.EntityNotListed, ShortName(entity.ClrType), Qualified(name, defaultOwner))) { ClrType = entity.ClrType });
                return null;
            }

            if (anyCase.GetValueOrDefault(name.ToString()) is { } table)
            {
                var sameOwner = table.Owner == name.Owner; // else the names may be the same (MD14)
                issues.Add(new MappingIssue(MappingIssueKind.CaseMismatch, entity.Name, null, table.Ref, null,
                    TextFormat.Format(isView ? ClrModelText.ViewCaseMismatch : ClrModelText.TableCaseMismatch, ShortName(entity.ClrType),
                        sameOwner ? name.Name : name.ToString(), sameOwner ? table.Name : table.Ref.ToString())) { ClrType = entity.ClrType });
                return table;
            }

            issues.Add(new MappingIssue(MappingIssueKind.EntityWithoutTable, entity.Name, null, name, null,
                TextFormat.Format(isView ? ClrModelText.EntityWithoutView : ClrModelText.EntityWithoutTable,
                    ShortName(entity.ClrType), Qualified(name, defaultOwner))) { ClrType = entity.ClrType });
            return null;
        }

        // One query per schema for all columns: one per table took minutes for a large model over a VPN.
        var columnsByOwner = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>>(StringComparer.Ordinal);
        foreach (var owner in located.Select(l => l.Table.Owner).Distinct(StringComparer.Ordinal))
        {
            progress?.Report(TextFormat.Format(ClrModelText.StepReadColumns, owner));
            columnsByOwner[owner] = await schema.GetColumnsAsync(owner, cancellationToken);
        }

        progress?.Report(ClrModelText.StepCompare);
        var mismatches = new List<ColumnMismatch>();
        var columnsByTable = new Dictionary<TableRef, IReadOnlyList<ColumnInfo>>();
        var others = new Dictionary<(TableRef, string), string>();
        foreach (var sharing in located.GroupBy(l => l.Table.Ref))
        {
            var names = sharing.Select(l => l.Entity.Name).ToHashSet(StringComparer.Ordinal);
            var group = sharing.OrderBy(l => Rank(l.Entity, names)).ToList();
            var table = group[0].Table;
            var columnInfos = columnsByOwner[table.Owner].GetValueOrDefault(table.Name) ?? [];
            columnsByTable[table.Ref] = columnInfos;
            var columns = new Dictionary<string, ColumnInfo>(StringComparer.Ordinal);
            var columnsAnyCase = new Dictionary<string, ColumnInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in columnInfos)
            {
                columns.TryAdd(column.Name, column);
                columnsAnyCase.TryAdd(column.Name, column);
            }

            var mapped = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (entity, _, isView) in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var properties = new Dictionary<string, PropertyExport>(StringComparer.Ordinal);
                var (inherited, inheritedPaths) = InheritedHere(entity, group.Select(g => g.Entity));
                foreach (var property in entity.Properties)
                {
                    if (ColumnIn(isView, property.Column, property.ViewColumn) is not { } modelColumn)
                    {
                        continue;
                    }

                    var known = inherited.Contains(property.Name); // said for the base class, on the same table
                    var column = columns.GetValueOrDefault(modelColumn);
                    if (column is null && columnsAnyCase.TryGetValue(modelColumn, out var caseOnly))
                    {
                        if (!known)
                        {
                            issues.Add(new MappingIssue(MappingIssueKind.CaseMismatch, entity.Name, property.Name, table.Ref, caseOnly.Name,
                                TextFormat.Format(ClrModelText.ColumnCaseMismatch, ShortName(entity.ClrType), property.Name, modelColumn, caseOnly.Name)) { ClrType = entity.ClrType });
                        }

                        column = caseOnly;
                    }

                    if (column is null)
                    {
                        if (!known)
                        {
                            issues.Add(new MappingIssue(MappingIssueKind.PropertyWithoutColumn, entity.Name, property.Name, table.Ref, modelColumn,
                                TextFormat.Format(ClrModelText.PropertyWithoutColumn, ShortName(entity.ClrType), property.Name, table.DisplayName, modelColumn)) { ClrType = entity.ClrType });
                        }

                        continue;
                    }

                    properties.TryAdd(column.Name, property);
                    mapped.Add(column.Name);
                    if (!known)
                    {
                        // Views and materialized views are only read; SaveChanges writes to the entity's table.
                        mismatches.AddRange(ColumnTypeCheck.Check(entity, property, table, column, readOnly: table.Kind != TableKind.Table));
                    }
                }

                foreach (var other in entity.OtherColumns ?? [])
                {
                    if (ColumnIn(isView, other.Column, other.ViewColumn) is not { } name)
                    {
                        continue;
                    }

                    var column = columns.GetValueOrDefault(name) ?? columnsAnyCase.GetValueOrDefault(name);
                    if (column is not null)
                    {
                        others.TryAdd((table.Ref, column.Name), other.Path);
                        mapped.Add(column.Name);
                    }

                    if (!columns.ContainsKey(name) && !inheritedPaths.Contains(other.Path))
                    {
                        issues.Add(column is null
                            ? new MappingIssue(MappingIssueKind.PropertyWithoutColumn, entity.Name, other.Path, table.Ref, name,
                                TextFormat.Format(ClrModelText.PropertyWithoutColumn, ShortName(entity.ClrType), other.Path, table.DisplayName, name)) { ClrType = entity.ClrType }
                            : new MappingIssue(MappingIssueKind.CaseMismatch, entity.Name, other.Path, table.Ref, column.Name,
                                TextFormat.Format(ClrModelText.ColumnCaseMismatch, ShortName(entity.ClrType), other.Path, name, column.Name)) { ClrType = entity.ClrType });
                    }
                }

                entities.Add(new EntityMapping(entity, table, properties));
            }

            // An invisible column is usually one the application is not meant to know: missed only if an insert needs it (WP-119,
            // decision of the user).
            foreach (var column in columnInfos.Where(c => !mapped.Contains(c.Name)
                && (!c.IsInvisible || (table.Kind == TableKind.Table && c.NeedsValue))).Select(c => c.Name))
            {
                issues.Add(new MappingIssue(MappingIssueKind.ColumnWithoutProperty, group[0].Entity.Name, null, table.Ref, column,
                    TextFormat.Format(ClrModelText.ColumnWithoutProperty, table.DisplayName, column, string.Join(", ", group.Select(g => ShortName(g.Entity.ClrType))))) { ClrType = group[0].Entity.ClrType });
            }
        }

        var ordered = mismatches
            .OrderBy(m => m.Severity)
            .ThenBy(m => ShortName(m.Entity.ClrType), StringComparer.Ordinal)
            .ThenBy(m => m.Column.Position)
            .ToList();
        return new ClrModelMapping(model, entities, issues, ordered, columnsByTable, others, split, defaultOwner);
    }

    /// <summary>
    /// Which entity stands for a table several share, the lowest first – the export has them by name, and <c>db.Autos</c> reads only
    /// some of the vehicles (deep review 3.84.0 clr-model, MD1): the root of a hierarchy before its derived types, the entity with the key
    /// before one that borrows it (table splitting) and one without; owned types last. By name among equals.
    /// </summary>
    /// <param name="sharing">The names of the table's entities.</param>
    private static int Rank(EntityExport entity, HashSet<string> sharing) =>
        entity.IsOwned ? 4
        : entity.BaseType is { } root && sharing.Contains(root) ? 3
        : entity.PrimaryKey.Count == 0 ? 2
        : entity.ForeignKeys.Any(f => f.PrincipalEntity != entity.Name && sharing.Contains(f.PrincipalEntity) && f.Properties.SequenceEqual(entity.PrimaryKey, StringComparer.Ordinal)) ? 1
        : 0;

    /// <summary>
    /// The properties and paths (<see cref="EntityExport.OtherColumns"/>) an entity has from a base class on the same table: the export
    /// lists them with every derived type, and the report named and counted each difference once per type.
    /// </summary>
    /// <param name="sharing">The entities of the table.</param>
    private static (HashSet<string> Properties, HashSet<string> Paths) InheritedHere(EntityExport entity, IEnumerable<EntityExport> sharing)
    {
        var (properties, paths) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        var seen = new HashSet<string>(StringComparer.Ordinal) { entity.Name }; // a model file may hold a circle
        for (var name = entity.BaseType; name is not null && seen.Add(name);)
        {
            var above = sharing.FirstOrDefault(e => e.Name == name);
            properties.UnionWith(above?.Properties.Select(p => p.Name) ?? []);
            paths.UnionWith(above?.OtherColumns?.Select(o => o.Path) ?? []);
            name = above?.BaseType;
        }

        return (properties, paths);
    }

    /// <summary>
    /// Every model foreign key whose properties all map to columns, from each table or view of the dependent entity to
    /// the principal's table (its view if it has no table). Left out: links of a table to itself over the same columns
    /// (owned types and table splitting share the owner's table and key), duplicates (derived types sharing a table), and one whose sides
    /// have not as many columns (a model file edited by hand).
    /// </summary>
    /// <remarks>
    /// Names are unique per table: an owned type used twice (delivery and billing address, both with a <c>Land</c>) gave two relationships
    /// the same key (<see cref="Relations.RelationGraph.KeyOf"/>) – the record diagram threw, and the query designer joined over the other's
    /// column (deep review 3.84.0 relations, A2).
    /// </remarks>
    private static List<ForeignKeyInfo> RelationshipsOf(List<EntityMapping> entities)
    {
        var byName = entities.ToLookup(e => e.Entity.Name, StringComparer.Ordinal);
        var result = new List<ForeignKeyInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependent in entities)
        {
            foreach (var fk in dependent.Entity.ForeignKeys)
            {
                var principal = byName[fk.PrincipalEntity].OrderBy(e => e.Table.Kind == TableKind.Table ? 0 : 1).FirstOrDefault();
                if (principal is null
                    || Columns(dependent, fk.Properties) is not { } from
                    || Columns(principal, fk.PrincipalProperties) is not { } to
                    || from.Count != to.Count
                    || (dependent.Table.Ref == principal.Table.Ref && from.SequenceEqual(to, StringComparer.Ordinal)))
                {
                    continue;
                }

                if (seen.Add($"{dependent.Table.Ref}\0{principal.Table.Ref}\0{string.Join('\0', from)}\0{string.Join('\0', to)}"))
                {
                    var name = $"{ShortName(dependent.Entity.ClrType)}.{fk.Navigation ?? string.Join("+", fk.Properties)}";
                    result.Add(new ForeignKeyInfo(name, dependent.Table.Ref, from, principal.Table.Ref, to, FkSource.ClrModel));
                }
            }
        }

        // By their columns, and – over the same columns to another table – by that, too.
        return Apart(Apart(result, r => string.Join(", ", r.FromColumns)), r => r.To.Name);

        static List<ForeignKeyInfo> Apart(List<ForeignKeyInfo> relations, Func<ForeignKeyInfo, string> by)
        {
            var shared = relations.CountBy(r => (r.From, r.Name)).Where(n => n.Value > 1).Select(n => n.Key).ToHashSet();
            return shared.Count == 0 ? relations : [.. relations.Select(r => shared.Contains((r.From, r.Name)) ? r with { Name = $"{r.Name} ({by(r)})" } : r)];
        }
    }

    /// <summary>The columns of the given properties of an entity, or null if one of them has no column.</summary>
    private static List<string>? Columns(EntityMapping entity, IReadOnlyList<string> properties)
    {
        var columns = new List<string>(properties.Count);
        foreach (var property in properties)
        {
            var column = entity.Properties.FirstOrDefault(p => p.Value.Name == property).Key;
            if (column is null)
            {
                return null;
            }

            columns.Add(column);
        }

        return columns.Count > 0 ? columns : null;
    }

    /// <summary>
    /// The object a name means: a table or view of that schema, in the browsed one otherwise a synonym (private before
    /// public, as Oracle resolves it; deep review 3.84.0 clr-model, MD12). A name in another schema must exist there: EF writes
    /// the owner (<c>HasDefaultSchema</c> too), and the synonyms listed are those of the browsed schema.
    /// </summary>
    private static TableSummary? Locate(SchemaCache schema, TableRef name) =>
        schema.Find(name) ?? (name.Owner == schema.Owner ? schema.FindSynonym(name.Name) : null);

    /// <summary>A view or table an entity is mapped to.</summary>
    private sealed record Candidate(TableRef Name, bool IsView);

    /// <summary>The column that counts where the entity was found.</summary>
    private static string? ColumnIn(bool view, string? column, string? viewColumn) => view ? viewColumn ?? column : column;

    private static string Qualified(TableRef name, string defaultOwner) => name.Owner == defaultOwner ? name.Name : name.ToString();

    /// <summary><c>Shop.Entities.Kunde</c> → <c>Kunde</c>, <c>Shop.Audit`1+Line</c> → <c>Line</c>.</summary>
    public static string ShortName(string clrType)
    {
        var arguments = clrType.IndexOf('[', StringComparison.Ordinal); // an older export: Entry`1[[System.Int32, …]]
        var name = arguments >= 0 ? clrType[..arguments] : clrType;
        name = name[(name.LastIndexOfAny(['.', '+']) + 1)..];
        var generic = name.IndexOf('`', StringComparison.Ordinal);
        return generic >= 0 ? name[..generic] : name;
    }
}
