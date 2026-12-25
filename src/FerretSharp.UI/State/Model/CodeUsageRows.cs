using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>A column of the "Usage" view (WP-40): its property and where the code uses it, through navigations too.</summary>
/// <param name="Mapped">What the index says about it (<see cref="CodeUsageIndex.ForColumn(ClrModelMapping, TableRef, string)"/>); null if no property maps the column.</param>
public sealed record ColumnUsageRow(string Column, ColumnUse? Mapped)
{
    /// <summary>The entity whose property maps the column: not always the table's own (owned and derived types).</summary>
    public EntityExport? Entity => Mapped?.Entity;

    public PropertyExport? Property => Mapped?.Property;

    public IReadOnlyList<CodeUsage> Uses => Mapped?.Uses ?? [];

    public CodeUseState? State => Mapped?.State;

    /// <summary>Mapped, but no use outside tests and mapping code – and all code that could use it was read.</summary>
    public bool Unused => State == CodeUseState.Unused;

    /// <summary>Why the scan cannot tell whether code uses it; null if it can.</summary>
    public string? NotChecked => State switch
    {
        CodeUseState.NoGetter when Property!.IsShadow => ModelViewText.Usage_ShadowTitle,
        CodeUseState.NoGetter => ModelViewText.Usage_NoGetterTitle,
        CodeUseState.TypeNotRead => ModelViewText.Usage_TypeNotReadTitle,
        CodeUseState.OtherModel => ModelViewText.Usage_OtherModelTitle,
        _ => null,
    };

    /// <summary>The uses the filter shows.</summary>
    public IReadOnlyList<CodeUsage> Matching(UsageAccess access) =>
        access == UsageAccess.All ? Uses : Uses.Where(u => CodeUsageRows.Matches(u, access)).ToList();

    /// <summary>The columns "R" and "W": reads or writes in application code, or (<paramref name="tests"/>) in tests.</summary>
    public int Count(UsageAccess access, bool tests) => Uses.Count(u => u.IsTest == tests && CodeUsageRows.Matches(u, access));

    /// <summary>
    /// Application code filters by the column itself (<c>Where(k =&gt; k.Email == x)</c>): its queries look for rows by it.
    /// Not through a navigation – that is a join over the key – and not in tests.
    /// </summary>
    public bool Filtered => Uses.Any(u => u is { Use.Kind: CodeUseKind.Filter, IsTest: false, IsMapping: false, Navigation: null });
}

/// <summary>The filter of the "Columns" sub-tab: all uses, only reads (LINQ included) or only writes.</summary>
public enum UsageAccess
{
    All,
    Read,
    Write,
}

/// <summary>What the "Usage" view, the columns view and the designer show of the code usage index (WP-40).</summary>
public static class CodeUsageRows
{
    /// <summary>The table's columns in schema order with their uses; empty if the table has no entity.</summary>
    public static IReadOnlyList<ColumnUsageRow> Columns(ClrModelMapping mapping, CodeUsageIndex index, TableDetails details) =>
        mapping.EntityOf(details.Table.Ref) is null
            ? []
            : details.Columns.Select(c => new ColumnUsageRow(c.Name, index.ForColumn(mapping, details.Table.Ref, c.Name))).ToList();

    /// <summary>
    /// Whether the filter shows a use. A LINQ expression reads; mapping code (<c>builder.Property(x =&gt; x.Email)</c>)
    /// neither reads nor writes data, so only "All" shows it. A collection navigation (<c>customer.Orders.Add(…)</c>) is a
    /// getter and reads, though it may set the other side's foreign key.
    /// </summary>
    public static bool Matches(CodeUsage use, UsageAccess access) => access switch
    {
        UsageAccess.Read => !use.IsMapping && use.Use.Kind is CodeUseKind.Read or CodeUseKind.Expression or CodeUseKind.Filter,
        UsageAccess.Write => !use.IsMapping && use.Use.Kind == CodeUseKind.Write,
        _ => true,
    };

    /// <summary>The rows the filter shows: with "Read" or "Write" only columns with such a use, tests included.</summary>
    public static IReadOnlyList<ColumnUsageRow> Filter(IReadOnlyList<ColumnUsageRow> rows, UsageAccess access) =>
        access == UsageAccess.All ? rows : rows.Where(r => r.Uses.Any(u => Matches(u, access))).ToList();

    /// <summary>The column's row, for the columns view and the designer; null without property or entity.</summary>
    public static ColumnUsageRow? Column(ClrModelMapping mapping, CodeUsageIndex index, TableRef table, string column) =>
        index.ForColumn(mapping, table, column) is { } mapped ? new ColumnUsageRow(column, mapped) : null;

    /// <summary>
    /// For the designer's warnings and its confirmation (WP-40): each dropped or renamed column that code uses – tests and
    /// mapping code included, their build breaks too – with the first places. A dropped foreign key column also names the
    /// navigations used: the build does not break over them, their queries fail at run time. A column without a use in sight is
    /// named, too, if EF Core reads or writes it all the same, or if the scan cannot tell (code review of R21, 12); one that is
    /// "unused" is not.
    /// </summary>
    /// <param name="changed">Columns as the table has them now, and their new name (null = dropped).</param>
    public static IReadOnlyList<string> DropNotes(ClrModelMapping mapping, CodeUsageIndex index, TableRef table, IEnumerable<(string Column, string? NewName)> changed) =>
        changed
            .Select(c => (c.Column, c.NewName, Row: Column(mapping, index, table, c.Column)))
            .Select(c =>
            {
                if (c.Row is not { Uses.Count: > 0 } row)
                {
                    return NoteWithoutUse(mapping, table, c.Column, c.NewName is not null, c.Row);
                }

                if (c.NewName is not null)
                {
                    return TextFormat.Format(ModelViewText.Usage_RenameUsed, c.Column, row.Property!.Name, row.Uses.Count, Callers(row.Uses));
                }

                var direct = row.Uses.Where(u => u.Navigation is null).ToList();
                var through = row.Uses.Where(u => u.Navigation is not null).ToList();
                var navigations = string.Join(", ", through.Select(u => u.Navigation).Distinct());
                if (direct.Count == 0)
                {
                    return TextFormat.Format(ModelViewText.Usage_DropUsedNavigation, c.Column, navigations, through.Count, Callers(through));
                }

                var note = TextFormat.Format(ModelViewText.Usage_DropUsed, c.Column, row.Property!.Name, direct.Count, Callers(direct));
                return through.Count == 0 ? note : note + " " + TextFormat.Format(ModelViewText.Usage_DropAlsoNavigation, through.Count, navigations);
            })
            .OfType<string>()
            .ToList();

    /// <param name="row">Null if no property of an entity maps the column.</param>
    private static string? NoteWithoutUse(ClrModelMapping mapping, TableRef table, string column, bool renamed, ColumnUsageRow? row)
    {
        var name = row?.Property?.Name ?? mapping.OtherPathOf(table, column); // Adresse.Strasse of a complex type
        return name is null ? null
            : renamed ? TextFormat.Format(ModelViewText.Usage_RenameMapped, column, name) // also one no code uses: EF Core names it in every query
            : row is { Unused: true } ? null
            : row is null ? TextFormat.Format(ModelViewText.Usage_DropOther, column, name)
            : row.NotChecked is { } why ? TextFormat.Format(ModelViewText.Usage_DropNotChecked, column, name, why)
            : TextFormat.Format(ModelViewText.Usage_DropNeededByEf, column, name);
    }

    /// <summary>The first three callers: <c>Export.Run, Import.Run, KundenService.Run, …</c>.</summary>
    private static string Callers(IEnumerable<CodeUsage> uses)
    {
        var callers = uses.Select(u => Caller(u.Use)).Distinct().ToList();
        return string.Join(", ", callers.Take(3)) + (callers.Count > 3 ? ", …" : "");
    }

    /// <summary>
    /// Columns application code filters by without an index starting with them: its queries may read the whole table. Empty
    /// while the indexes are not known (not loaded yet, a view).
    /// </summary>
    public static IReadOnlyList<ColumnUsageRow> FilteredWithoutIndex(IReadOnlyList<ColumnUsageRow> rows, IReadOnlyList<IndexInfo>? indexes) =>
        indexes is null ? [] : rows.Where(r => r.Filtered && !IndexAdvice.HasIndexFor(r.Column, indexes)).ToList();

    /// <summary>The counter of the "Columns" sub-tab: mapped columns no code uses.</summary>
    public static int UnusedCount(IReadOnlyList<ColumnUsageRow> rows) => rows.Count(r => r.Unused);

    /// <summary>
    /// The counter of the "Queries" sub-tab: queries in application code, navigations to the table included (tests,
    /// mapping code and the DbSet property left out).
    /// </summary>
    public static int QueryCount(IEnumerable<CodeUsage> queries) => queries.Count(u => !u.IsTest && !u.IsMapping);

    public static string Kind(CodeUseKind kind) => kind switch
    {
        CodeUseKind.Read => ModelViewText.Usage_KindRead,
        CodeUseKind.Write => ModelViewText.Usage_KindWrite,
        CodeUseKind.Expression => ModelViewText.Usage_KindExpression,
        CodeUseKind.Filter => ModelViewText.Usage_KindFilter,
        _ => ModelViewText.Usage_KindQuery,
    };

    /// <summary><c>CustomerService.GetOffene</c>.</summary>
    public static string Caller(CodeUse use) => $"{ClrModelMapping.ShortName(use.CallerType)}.{use.CallerMethod}";

    /// <summary><c>CustomerService.cs:142</c>; empty without a PDB.</summary>
    public static string Location(CodeUse use) =>
        use.Document is null ? "" : use.Line is { } line ? $"{FileName(use.Document)}:{line}" : FileName(use.Document);

    /// <summary>What "Copy name" copies: <c>Customer.Email</c> (for Ctrl+T in Visual Studio).</summary>
    public static string Name(EntityExport entity, string property) => $"{ClrModelMapping.ShortName(entity.ClrType)}.{property}";

    /// <summary>What "Copy name" copies for a use: the navigation it goes through, else the property or the entity.</summary>
    public static string Name(CodeUsage use, EntityExport entity, string? property) =>
        use.Navigation ?? (property is null ? ClrModelMapping.ShortName(entity.ClrType) : Name(entity, property));

    /// <summary>"12 projects · 2 not built · 1 out of date".</summary>
    public static string Projects(CodeUsageResult result)
    {
        var parts = new List<string> { TextFormat.Format(ModelViewText.Usage_Projects, result.Projects.Count) };
        var notBuilt = result.Projects.Count(p => p.Build is { IsBuilt: false });
        var stale = result.Projects.Count(p => p.Build is { IsStale: true });
        var failed = result.Projects.Count(p => p.Error is not null);
        if (notBuilt > 0)
        {
            parts.Add(TextFormat.Format(ModelViewText.Usage_ProjectsNotBuilt, notBuilt));
        }

        if (stale > 0)
        {
            parts.Add(TextFormat.Format(ModelViewText.Usage_ProjectsStale, stale));
        }

        if (failed > 0)
        {
            parts.Add(TextFormat.Format(ModelViewText.Usage_ProjectsFailed, failed));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Tooltip of the "unused" mark; says it is not certain while code that could use the model is not read as it is now.</summary>
    public static string UnusedTitle(CodeUsageResult result) => string.Join('\n', Uncertain(result).Prepend(ModelViewText.Usage_UnusedTitle));

    /// <summary>Why "unused" may be wrong as a whole; empty if everything was read (<see cref="CodeUsageResult.IsComplete"/>).</summary>
    public static IReadOnlyList<string> Uncertain(CodeUsageResult result) =>
    [
        .. result.Solution is null ? [ModelViewText.Usage_UncertainAlone] : Array.Empty<string>(),
        .. result.Missing.Count > 0 ? [ModelViewText.Usage_UnusedUncertain] : Array.Empty<string>(),
        .. result.Stale.Count > 0 ? [ModelViewText.Usage_UncertainStale] : Array.Empty<string>(),
    ];

    /// <summary>The projects behind <see cref="Projects"/> that are not built, out of date or unreadable, one per line (tooltip).</summary>
    public static string ProjectDetails(CodeUsageResult result) =>
        string.Join("\n", result.Projects
            .Select(p => p.Error is { } error ? $"{p.Name}: {error}"
                : p.Build is { IsBuilt: false } build ? $"{p.Name}: {NotBuilt(p, build)}"
                : p.Build is { NewerSource: { } newer } ? $"{p.Name}: {TextFormat.Format(ModelViewText.Usage_Stale, FileName(newer))}"
                : p.Uses is { HasPdb: false } ? $"{p.Name}: {ModelViewText.Usage_NoPdb}"
                : null)
            .OfType<string>());

    /// <summary>Why a project not built does (or does not) leave "unused" uncertain.</summary>
    private static string NotBuilt(CodeUsageProject project, ProjectBuild build) =>
        !project.ReachesModel ? ModelViewText.Usage_NotBuiltNoModel
        : build.IsTestProject ? ModelViewText.Usage_NotBuiltTest
        : ModelViewText.Usage_NotBuilt;

    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
