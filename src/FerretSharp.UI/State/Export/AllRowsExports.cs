using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>The columns of an Excel export of all rows, and the names they write – looked up while reading.</summary>
/// <param name="Names">Null if the columns show no names.</param>
public sealed record AllRowsExcel(IReadOnlyList<ExportColumn> Columns, DisplayNames? Names);

/// <summary>
/// All rows of a grid's query for the export menu (WP-54): read again, block by block, in the workspace's session.
/// </summary>
/// <param name="Heading">Heading of the menu group ("All rows of the filter · 12,345 rows").</param>
/// <param name="Read">Reads the rows (<see cref="IDataAccess.ReadAllAsync"/>, <see cref="IDataAccess.ReadSqlAllAsync"/>).</param>
/// <param name="Total">Rows expected, if counted.</param>
/// <param name="Excel">
/// The Excel columns, built when the export is chosen (on the UI thread: it takes the presentations as they are then) – not
/// on every opening of the menu.
/// </param>
/// <param name="WorkspaceId">The workspace whose session reads the rows (<see cref="BackgroundRead.WorkspaceId"/>).</param>
public sealed record AllRowsExport(string Heading, RowReader Read, long? Total, Func<AllRowsExcel> Excel, Guid WorkspaceId)
{
    /// <summary>Gives up the session that reads if it is not the workspace's (<see cref="BackgroundRead.ResetSession"/>).</summary>
    public Action? ResetSession { get; init; }

    /// <summary>
    /// Rows of the tab with changes not written yet, asked when the export starts: the read has the database's values, and the file
    /// said nothing of it (deep review 3.83.0 copy-export-restore, A12). Null for a result, which has none.
    /// </summary>
    public Func<int>? Pending { get; init; }

    /// <summary>What the export does, under heading and format in its tooltip: read again, or write the rows held (WP-81).</summary>
    public string Note { get; init; } = GridText.GridMenu_AllRowsTitle;

    /// <summary>The tooltip of the export in a format: heading, <paramref name="format"/>, <see cref="Note"/>.</summary>
    public string TitleOf(string format) => Heading + Environment.NewLine + format + Environment.NewLine + Note;
}

/// <summary>What "all rows" of a table tab and of a SQL editor result read and write (WP-54).</summary>
public static class AllRowsExports
{
    /// <summary>
    /// All rows of a table tab's query as it stands when the menu opens: its applied filters and sort order (not the filter
    /// rows being typed). Its names beside foreign keys are looked up anew while reading – with every link of the grid, also
    /// one the grid switched off – and formatted with the targets' presentation as it is when the export starts.
    /// </summary>
    /// <param name="presentationOf">The presentation of a target table (<c>PresentationService.For</c>).</param>
    /// <param name="dataOf">The data access of a workspace (<c>WorkspaceManager.GetDataAsync</c>).</param>
    public static AllRowsExport ForTable(
        TableTab tab, TableDetails details, TablePresentation presentation, DisplayNames gridNames,
        Func<TableDetails, TablePresentation> presentationOf, Func<Guid, CancellationToken, Task<IDataAccess>> dataOf, Action? resetSession = null)
    {
        var (filters, sorts, workspaceId) = (tab.ReadFilter, tab.Sorts, tab.WorkspaceId);
        var shown = details.ShownColumns(tab.ShowInvisible);
        var total = TotalOf(tab);
        return new AllRowsExport(
            Heading(GridText.GridMenu_AllRowsGroup, total),
            async (onBlock, ct) => await (await dataOf(workspaceId, ct)).ReadAllAsync(details, filters, sorts, onBlock, ct),
            total,
            () =>
            {
                var names = FreshNames(gridNames, presentationOf);
                return new AllRowsExcel(PresentedExport.Columns(presentation, names ?? DisplayNames.None, shown), names);
            },
            workspaceId)
        {
            ResetSession = resetSession,
            Pending = () => tab.Changes?.PendingIn(shown ?? [.. Enumerable.Range(0, details.Columns.Count)]) ?? 0,
        };
    }

    /// <summary>
    /// New names over the grid's links for an export that looks them up while reading (with every link of the grid, also
    /// one the grid switched off); null if the grid has none. The export formats off the UI thread: the targets'
    /// presentations (one level deeper too, WP-65) are taken now, not looked up from there.
    /// </summary>
    private static DisplayNames? FreshNames(DisplayNames gridNames, Func<TableDetails, TablePresentation> presentationOf)
    {
        if (gridNames.IsEmpty)
        {
            return null;
        }

        var targets = gridNames.Links
            .SelectMany(l => l.Parts.Where(p => p.Via is not null).Select(p => p.Via!.Target).Prepend(l.Target))
            .DistinctBy(t => t.Table.Ref).ToDictionary(t => t.Table.Ref, presentationOf);
        return gridNames.Fresh((target, column, value) => targets[target.Table.Ref].Present(column, value).Text);
    }

    /// <summary>
    /// All rows of a SQL editor result: the query runs again – refused if it now returns other columns than
    /// <paramref name="columns"/>. Names beside foreign keys (WP-73) are looked up anew while reading, as for a table.
    /// </summary>
    /// <param name="total">The result's size if all its rows were loaded.</param>
    /// <param name="xlsxColumns">The Excel columns with the names they write (<see cref="SqlResultPresentation.ExportColumns"/>).</param>
    /// <param name="gridNames">The names of the result grid; <see cref="DisplayNames.None"/> writes none.</param>
    /// <param name="presentationOf">The presentation of a target table (<c>PresentationService.For</c>).</param>
    public static AllRowsExport ForResult(
        QuerySpec query, IReadOnlyList<SqlColumn> columns, long? total, Func<DisplayNames?, IReadOnlyList<ExportColumn>> xlsxColumns,
        DisplayNames gridNames, Func<TableDetails, TablePresentation> presentationOf, Guid workspaceId,
        Func<Guid, CancellationToken, Task<IDataAccess>> dataOf)
    {
        var names = columns.Select(c => c.Name).ToList();
        return new AllRowsExport(
            Heading(GridText.GridMenu_AllResultRowsGroup, total),
            async (onBlock, ct) => await (await dataOf(workspaceId, ct)).ReadSqlAllAsync(query, names, onBlock, ct),
            total,
            () =>
            {
                var names = FreshNames(gridNames, presentationOf);
                return new AllRowsExcel(xlsxColumns(names), names);
            },
            workspaceId);
    }

    /// <summary>
    /// The rows a result holds in memory (WP-81: kept, or all loaded): exported as they are, the query does not run again.
    /// Names beside foreign keys are looked up anew in the workspace's session, as for <see cref="ForResult"/>.
    /// </summary>
    /// <param name="headingFormat">The menu group's heading with <c>{0}</c> for the number of rows (kept rows, all rows).</param>
    public static AllRowsExport ForHeld(
        IReadOnlyList<RowData> rows, string headingFormat, Func<DisplayNames?, IReadOnlyList<ExportColumn>> xlsxColumns,
        DisplayNames gridNames, Func<TableDetails, TablePresentation> presentationOf, Guid workspaceId,
        Func<Guid, CancellationToken, Task<IDataAccess>> dataOf) =>
        new(
            Heading(headingFormat, rows.Count),
            async (onBlock, ct) =>
            {
                var lookup = await dataOf(workspaceId, ct);
                foreach (var block in rows.Chunk(IDataAccess.BlockSize))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!await onBlock(block, lookup, ct))
                    {
                        return;
                    }
                }
            },
            rows.Count,
            () =>
            {
                var names = FreshNames(gridNames, presentationOf);
                return new AllRowsExcel(xlsxColumns(names), names);
            },
            workspaceId)
        {
            Note = GridText.GridMenu_HeldRowsTitle,
        };

    /// <summary>The rows of a table tab's query, if known: counted, or all loaded.</summary>
    internal static long? TotalOf(TableTab tab) => tab.Loaded.Total ?? (tab.Loaded.AllLoaded ? tab.Loaded.Count : null);

    /// <summary>A heading of the menu group for all rows, with the number of rows if it is known.</summary>
    internal static string Heading(string format, long? total) =>
        TextFormat.Format(format, total is { } rows ? " · " + ExportActions.RowsText(rows) : "");
}
