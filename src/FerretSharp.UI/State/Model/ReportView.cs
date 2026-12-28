using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>Columns without property of one table (the report's grouped list).</summary>
public sealed record ReportColumnGroup(EntityMapping Entity, IReadOnlyList<ColumnWithoutProperty> Columns);

/// <summary>The first rows of a list and how many more there are (the report shows the rest on "show all").</summary>
public sealed record ReportSlice<T>(IReadOnlyList<T> Shown, int More);

/// <summary>
/// What the report page (WP-72) shows of a <see cref="ModelReport"/>: which sections are open, the search and chips of each
/// list, which table groups are open and which lists show all their rows. The open sections are kept for the session
/// (decision of the user: not saved), the rest belongs to the page.
/// </summary>
public sealed class ReportView
{
    /// <summary>Rows (or table groups) a list shows before "show all".</summary>
    public const int FirstRows = 25;

    private static readonly HashSet<ReportPart> s_open = [ReportPart.Tables, ReportPart.Columns, ReportPart.Relations, ReportPart.Quality];
    private static readonly Lock s_lock = new();

    private readonly HashSet<(ReportPart Part, string? List)> _showAll = [];
    private readonly HashSet<TableRef> _openGroups = [];

    public bool IsOpen(ReportPart part)
    {
        lock (s_lock)
        {
            return s_open.Contains(part);
        }
    }

    public void Toggle(ReportPart part)
    {
        lock (s_lock)
        {
            if (!s_open.Remove(part))
            {
                s_open.Add(part);
            }
        }
    }

    /// <summary>A tile or a link leads to the section: it opens.</summary>
    public void Open(ReportPart part)
    {
        lock (s_lock)
        {
            s_open.Add(part);
        }
    }

    /// <param name="list">One of several lists of the section (the two halves of the relationships); null for its only one.</param>
    public void ShowAll(ReportPart part, string? list = null) => _showAll.Add((part, list));

    /// <summary>The first <see cref="FirstRows"/> of <paramref name="rows"/>, all after <see cref="ShowAll"/>.</summary>
    public ReportSlice<T> Slice<T>(ReportPart part, IReadOnlyList<T> rows, string? list = null) =>
        _showAll.Contains((part, list)) || rows.Count <= FirstRows ? new(rows, 0) : new([.. rows.Take(FirstRows)], rows.Count - FirstRows);

    // Tables without entity.

    public string TableSearch { get; set; } = "";

    /// <summary>Views and materialized views too (by default only tables, decision of the user).</summary>
    public bool TableViews { get; set; }

    /// <summary>Only tables with a foreign key to or from a mapped table: likely part of the domain.</summary>
    public bool TableLinked { get; set; }

    /// <summary>The audit tables and exceptions too.</summary>
    public bool TableHidden { get; set; }

    public IReadOnlyList<TableWithoutEntity> Tables(ModelReport report, ClrModelMapping mapping)
    {
        var search = new TextSearch(TableSearch);
        return [.. report.Tables.Where(t =>
            (TableHidden || !t.IsHidden)
            && (TableViews || t.Table.Kind == TableKind.Table)
            && (!TableLinked || t.Outgoing.Any(f => mapping.EntityOf(f.To) is not null) || t.Incoming.Any(f => mapping.EntityOf(f.From) is not null))
            && search.Matches(t.Table.DisplayName))];
    }

    /// <summary>Views, materialized views and hidden tables, counted for the chips.</summary>
    public static (int Views, int Hidden) TableCounts(ModelReport report) =>
        (report.Tables.Count(t => t.Table.Kind != TableKind.Table && !t.IsHidden), report.Tables.Count(t => t.IsHidden));

    // Columns without property.

    public string ColumnSearch { get; set; } = "";

    /// <summary>One flat list instead of groups by table.</summary>
    public bool ColumnsFlat { get; set; }

    /// <summary>Only NOT NULL columns without default (an insert through EF fails).</summary>
    public bool ColumnsRequired { get; set; }

    public IReadOnlyList<ColumnWithoutProperty> Columns(ModelReport report)
    {
        var search = new TextSearch(ColumnSearch);
        return [.. report.Columns.Where(c =>
            (!ColumnsRequired || c.RequiredWithoutDefault)
            && search.Matches($"{c.Entity.Table.DisplayName}.{c.Column.Name} {ClrModelMapping.ShortName(c.Entity.Entity.ClrType)}"))];
    }

    /// <summary><see cref="Columns"/> by table, in the order of the list.</summary>
    public IReadOnlyList<ReportColumnGroup> ColumnGroups(ModelReport report) =>
        [.. Columns(report).GroupBy(c => c.Entity.Table.Ref).Select(g => new ReportColumnGroup(g.First().Entity, [.. g]))];

    /// <summary>Groups start closed; the search opens the ones it finds (the user looks for a column).</summary>
    public bool IsGroupOpen(TableRef table) => _openGroups.Contains(table) || ColumnSearch.Trim().Length > 0;

    public void ToggleGroup(TableRef table)
    {
        if (!_openGroups.Remove(table))
        {
            _openGroups.Add(table);
        }
    }

    public void OpenGroups(IEnumerable<ReportColumnGroup> groups) => _openGroups.UnionWith(groups.Select(g => g.Entity.Table.Ref));

    public void CloseGroups() => _openGroups.Clear();

    public bool AnyGroupOpen => _openGroups.Count > 0;

    // Relationships.

    /// <summary>Only relationships of the model a constraint could be created for as they are.</summary>
    public bool RelationsConstraintOnly { get; set; }

    public IReadOnlyList<ModelOnlyRelation> ModelOnly(ModelReport report) =>
        [.. report.ModelOnly.Where(r => !RelationsConstraintOnly || r.ConstraintPossible)];

    // Mismatches (moved from the model page).

    public HashSet<MismatchSeverity> Severities { get; } = [MismatchSeverity.Error, MismatchSeverity.Warning, MismatchSeverity.Hint];

    public string MismatchSearch { get; set; } = "";

    public IReadOnlyList<ColumnMismatch> Mismatches(ModelReport report)
    {
        var search = new TextSearch(MismatchSearch);
        return [.. report.Mismatches.Where(m => Severities.Contains(m.Severity) && search.Matches(
            $"{ClrModelMapping.ShortName(m.Entity.ClrType)}.{m.Property.Name} {m.Table.DisplayName}.{m.Column.Name}"))];
    }

    // Entities (moved from the model page).

    public string EntitySearch { get; set; } = "";

    /// <summary>
    /// The model's entities with a table or view, by short name, with where each was found (null: not in the schema) – the
    /// table the model page had.
    /// </summary>
    public IReadOnlyList<(EntityExport Entity, EntityMapping? Located)> Entities(ClrModelMapping mapping)
    {
        var search = new TextSearch(EntitySearch);
        var located = mapping.Entities.GroupBy(m => m.Entity).ToDictionary(g => g.Key, g => g.First());
        return [.. mapping.Model.Entities
            .Where(e => e.Table is not null || e.View is not null)
            .Select(e => (Entity: e, Located: located.GetValueOrDefault(e)))
            .Where(e => search.Matches($"{ClrModelMapping.ShortName(e.Entity.ClrType)} {e.Located?.Table.DisplayName ?? e.Entity.View ?? e.Entity.Table}"))
            .OrderBy(e => ClrModelMapping.ShortName(e.Entity.ClrType), StringComparer.Ordinal)];
    }

    // Unused columns.

    public string UnusedSearch { get; set; } = "";

    /// <summary>Also those test code uses.</summary>
    public bool UnusedWithTests { get; set; } = true;

    public IReadOnlyList<UnusedProperty> Unused(IReadOnlyList<UnusedProperty> rows)
    {
        var search = new TextSearch(UnusedSearch);
        return [.. rows.Where(u => (UnusedWithTests || !u.UsedInTests)
            && search.Matches($"{ClrModelMapping.ShortName(u.Entity.ClrType)}.{u.Property.Name} {u.Located?.Table.DisplayName}.{u.Property.Column}"))];
    }

    // Data quality (WP-43).

    public string QualitySearch { get; set; } = "";

    /// <summary>Only the relationships starting in this schema; null for all.</summary>
    public string? QualitySchema { get; set; }

    public bool QualityFindingsOnly { get; set; }

    private readonly HashSet<CheckedRelationKind> _closedKinds = [];

    public bool IsGroupOpen(CheckedRelationKind kind) => !_closedKinds.Contains(kind);

    public void ToggleGroup(CheckedRelationKind kind)
    {
        if (!_closedKinds.Remove(kind))
        {
            _closedKinds.Add(kind);
        }
    }

    /// <summary>The schemas the relationships start in, the first one's first.</summary>
    public static IReadOnlyList<string> QualitySchemas(QualityService quality)
    {
        ArgumentNullException.ThrowIfNull(quality);
        return [.. quality.Relations.All.Select(r => r.Relation.From.Owner).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The relationships of a group to show, those with orphans first, most of them on top. Not while a check runs: the row it is at
    /// would jump away.
    /// </summary>
    public IReadOnlyList<CheckedRelation> QualityRelations(QualityService quality, CheckedRelationKind kind)
    {
        ArgumentNullException.ThrowIfNull(quality);
        var search = new TextSearch(QualitySearch);
        var rows = quality.Relations.All.Where(r => r.Kind == kind
            && (QualitySchema is null || r.Relation.From.Owner == QualitySchema)
            && (!QualityFindingsOnly || quality.ResultOf(r) is { Rows: > 0 })
            && search.Matches($"{QualityRows.Describe(r.Relation)} {r.Relation.Name}"));
        return [.. quality.Running ? rows : rows.OrderByDescending(r => quality.ResultOf(r)?.Rows ?? 0)];
    }

    public IReadOnlyList<CheckedColumn> QualityColumns(QualityService quality)
    {
        ArgumentNullException.ThrowIfNull(quality);
        var search = new TextSearch(QualitySearch);
        var rows = quality.Columns.Where(c => (!QualityFindingsOnly || quality.ResultOf(c) is { Unknown: > 0 })
            && search.Matches($"{c.Table.DisplayName}.{c.Column.Name} {c.Values.Property.ClrType}"));
        return [.. quality.Running ? rows : rows.OrderByDescending(c => quality.ResultOf(c) is { Unknown: > 0 })];
    }

    public IReadOnlyList<SequenceFinding> QualitySequences(IReadOnlyList<SequenceFinding> findings)
    {
        var search = new TextSearch(QualitySearch);
        return
        [
            .. findings.Where(f => (!QualityFindingsOnly || f.IsBehind)
                    && search.Matches($"{f.Sequence.Sequence.Name} {string.Join(' ', f.Sequence.Targets.Select(t => $"{t.Key.Table}.{t.Key.Column}"))}"))
                .OrderByDescending(f => f.IsBehind),
        ];
    }
}
