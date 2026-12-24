using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// A named set of filter rows, optionally with a sort order, saved to apply again (WP-37), e.g. "Open orders". Keyed by
/// the table name without owner like the display columns (ADR 0022): the schema is the same on Prod, Test and Dev, its
/// name may differ – a preset applies on every connection.
/// </summary>
/// <param name="Table">The table's name (<see cref="TableSummary.Name"/>), compared ordinally like Oracle names.</param>
/// <param name="Sorts">Empty: the preset keeps the sort order of the tab it is applied to.</param>
public sealed record FilterPreset(Guid Id, string Name, string Table, IReadOnlyList<FilterCondition> Filters, IReadOnlyList<SortSpec> Sorts)
{
    public const int MaxNameLength = 60;
}

/// <summary>A preset applied to a table: the filter rows and sort order for the tab, and what did not fit.</summary>
/// <param name="Sorts">Null: keep the tab's sort order (the preset has none, or none of its columns can be sorted here).</param>
/// <param name="MissingColumns">Columns of the preset the table does not have (another version of the schema); their rows come disabled.</param>
public sealed record AppliedPreset(IReadOnlyList<FilterCondition> Filters, IReadOnlyList<SortSpec>? Sorts, IReadOnlyList<string> MissingColumns)
{
    /// <summary>Tables of relation filters (WP-80) the schema has no relationship to; those filters come disabled.</summary>
    public IReadOnlyList<string> UnknownRelations { get; init; } = [];
}

/// <summary>Rules of filter presets (WP-37); the filter model itself stays as it is (LINQ-translatable).</summary>
public static class FilterPresets
{
    /// <summary>The key a table's presets are saved under.</summary>
    public static string TableKey(TableSummary table) => table.Name;

    /// <summary>Same name for the same table, ignoring case: "Offen" and "offen" would be indistinguishable in the menu.</summary>
    public static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <returns>A user-facing error for a preset name, or null.</returns>
    public static string? NameProblem(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length == 0 ? QueryText.PresetNameMissing
            : trimmed.Length > FilterPreset.MaxNameLength ? TextFormat.Format(QueryText.PresetNameTooLong, FilterPreset.MaxNameLength)
            : null;
    }

    /// <summary>
    /// Whether the tab's rows (as edited, with disabled ones) and sort order differ from what applying
    /// <paramref name="preset"/> gives – "Open orders · changed" in the filter bar. A preset without a sort order (or none
    /// that fits the table) does not mind the tab's.
    /// </summary>
    public static bool Differs(
        FilterPreset preset, TableDetails table, IReadOnlyList<FilterCondition> filters, IReadOnlyList<SortSpec> sorts, RelationLookup? relations = null,
        RelatedTables? related = null)
    {
        // Group ids only tell groups apart: the filter bar numbers them anew (FilterGroups.Normalize).
        var applied = Apply(preset, table, [], append: false, relations, related);
        var wanted = FilterGroups.Normalize(applied.Filters);
        var current = FilterGroups.Normalize(filters);
        return !FilterCondition.Same(wanted, current)
               || applied.Sorts is { } presetSorts && !presetSorts.SequenceEqual(sorts);
    }

    /// <summary>
    /// The filter rows and sort order of <paramref name="preset"/> for <paramref name="table"/>: replacing the current
    /// rows, or after them (<paramref name="append"/>; its groups get new ids). Rows on columns the table does not have come disabled (and are
    /// listed), so the user sees what the preset wanted; sorts on such columns, or on ones that cannot be sorted, are left out.
    /// </summary>
    public static AppliedPreset Apply(
        FilterPreset preset, TableDetails table, IReadOnlyList<FilterCondition> current, bool append, RelationLookup? relations = null,
        RelatedTables? related = null)
    {
        var fitted = Fit(table, preset.Filters, preset.Sorts, relations, related);
        return append ? fitted with { Filters = FilterGroups.Normalize([.. current, .. FilterGroups.Renumber(current, fitted.Filters)]) } : fitted;
    }

    /// <summary>
    /// Filter rows and a sort order made for another version of <paramref name="table"/> (a preset, a link from another
    /// database – WP-37), fitted to this one: rows on columns it does not have come disabled (and are listed), sorts on
    /// such columns or on ones that cannot be sorted are left out (null if none is left). A relation filter (WP-80) comes
    /// disabled if the schema does not know its path: only known relationships are followed (decision of the user), also from outside.
    /// </summary>
    /// <param name="relations">The relationships of the connection; null knows none.</param>
    /// <param name="related">
    /// The tables relation filters lead to, as far as loaded: their conditions are fitted like the rows of the table itself, a
    /// missing column named with its table (code review WP-80, 5).
    /// </param>
    public static AppliedPreset Fit(
        TableDetails table, IReadOnlyList<FilterCondition> wanted, IReadOnlyList<SortSpec> wantedSorts, RelationLookup? relations = null,
        RelatedTables? related = null)
    {
        var missing = new List<string>();
        var unknown = new List<string>();
        var filters = new List<FilterCondition>();
        foreach (var filter in wanted)
        {
            if (filter.Relation is { } relation)
            {
                var step = relations is null ? relation.Steps[0] : relations.Unknown(relation, table.Table.Ref);
                if (step is not null && !unknown.Contains(step.Table))
                {
                    unknown.Add(step.Table);
                }

                filters.Add(step is null ? FitConditions(table, filter, related, missing) : filter with { Enabled = false });
                continue;
            }

            if (table.Columns.Any(c => c.Name == filter.Column))
            {
                filters.Add(filter);
                continue;
            }

            if (filter.Column.Length > 0 && !missing.Contains(filter.Column))
            {
                missing.Add(filter.Column);
            }

            filters.Add(filter with { Enabled = false });
        }

        var sorts = wantedSorts
            .Where(s => table.Columns.FirstOrDefault(c => c.Name == s.Column) is { } column && ColumnCategories.IsSortable(ColumnCategories.Of(column)))
            .DistinctBy(s => s.Column)
            .ToList();
        foreach (var sort in wantedSorts.Where(s => table.Columns.All(c => c.Name != s.Column) && !missing.Contains(s.Column)))
        {
            missing.Add(sort.Column);
        }

        return new(filters, sorts.Count == 0 ? null : sorts, missing) { UnknownRelations = unknown };
    }

    /// <summary>
    /// The relation filters of a preset once the tables they lead to are loaded: conditions on a column such a table does not have
    /// come disabled and are named, <c>AUFTRAG.STATUS</c>. The preset's rows show at once, the tables may take a while (second code
    /// review WP-80, N2).
    /// </summary>
    public static (IReadOnlyList<FilterCondition> Filters, IReadOnlyList<string> Missing) FitConditions(
        TableDetails table, IReadOnlyList<FilterCondition> filters, RelatedTables related)
    {
        ArgumentNullException.ThrowIfNull(filters);
        var missing = new List<string>();
        return ([.. filters.Select(f => FitConditions(table, f, related, missing))], missing);
    }

    private static FilterCondition FitConditions(TableDetails table, FilterCondition filter, RelatedTables? related, List<string> missing)
    {
        if (filter.Relation is not { } relation || related?.DetailsOf(relation.Steps[^1].TableFor(table.Table.Ref)) is not { } end)
        {
            return filter; // not loaded: applying names it
        }

        bool Gone(FilterCondition condition) => condition is { Enabled: true, Relation: null } && end.IndexOf(condition.Column) < 0;
        if (!relation.Conditions.Any(Gone))
        {
            return filter;
        }

        missing.AddRange(relation.Conditions.Where(c => Gone(c) && c.Column.Length > 0).Select(c => $"{end.Table.Name}.{c.Column}").Distinct().Where(n => !missing.Contains(n)).ToList());
        return filter with { Relation = relation with { Conditions = [.. relation.Conditions.Select(c => Gone(c) ? c with { Enabled = false } : c)] } };
    }
}

/// <summary>
/// The filter presets in <c>filter-presets.json</c> in the data folder (WP-37). A missing file means none. A broken file
/// or one of a newer FerretSharp is reported and never overwritten – it holds the user's presets for every table.
/// </summary>
public sealed class FilterPresetStore(string filePath) : UserListFile<FilterPreset, FilterPresetStore.Document>(filePath)
{
    protected override int CurrentVersion => 1;

    protected override string ListName => CoreText.ListNameFilterPresets;

    protected override IReadOnlyList<FilterPreset> EntriesOf(Document document) => [.. document.Presets!.OfType<FilterPreset>()];

    protected override Document DocumentOf(IReadOnlyList<FilterPreset> entries) => new(CurrentVersion, entries);

    /// <summary>Entries edited by hand: presets without name or table are left out, lists set to null become empty.</summary>
    protected override Document Normalize(Document document) => document with
    {
        Presets = (document.Presets ?? [])
            .Where(p => p is { Name: not null, Table: not null })
            .Select(p => p! with
            {
                Filters = FilterCondition.FromFile(p.Filters),
                Sorts = SortSpec.FromFile(p.Sorts),
            })
            .ToList(),
    };

    /// <summary>The file format (<c>filter-presets.json</c>).</summary>
    public sealed record Document(int Version, IReadOnlyList<FilterPreset?>? Presets);
}
