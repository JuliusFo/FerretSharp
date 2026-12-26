using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.IO;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using Microsoft.Extensions.Logging;

namespace FerretSharp.UI.State;

/// <summary>How rows were copied: picks the whole notice ("3 rows copied as a table."), one sentence per language.</summary>
public enum ExportCopy
{
    Table,
    Insert,
    CSharpObjects,
    HasData,
    Markdown,
}

/// <summary>
/// The export entries of a right-click menu (R3b; were written twice, in the grid's cell menu and the result menu, and their
/// messages had drifted apart): copy a value or rows to the clipboard, save them as a file – each closing the menu and
/// telling the user what happened. Copying happens before the menu closes (the clipboard needs the page's module, which
/// goes with the menu); saving after (the native dialog is modal).
/// </summary>
/// <param name="clipboard">The clipboard through the host: "Copy as table" puts HTML beside the text (WP-107).</param>
/// <param name="missingRows">Selected rows no longer loaded: mentioned as not exported.</param>
/// <param name="close">Closes the menu.</param>
/// <param name="logger">The menu's logger: a database error of an export of all rows is logged with it.</param>
/// <param name="connection">The connection an export of all rows reads from (its errors, a lost session).</param>
public sealed class ExportActions(
    ShellState shell, DomModule dom, IClipboardService clipboard, IFileSaveService files, int missingRows, Func<Task> close, ILogger logger, ActiveConnection? connection)
{
    private readonly Guid? _connectionId = connection?.Profile?.Id;

    /// <summary>
    /// The shell of the window the connection is in now, for what a file export says after a dialog and a read of minutes: this
    /// one may be closed by then, or the connection moved (code review of small-index-hints-and-copy-limit, 5; WP-112).
    /// </summary>
    private ShellState Now => _connectionId is { } id ? shell.OtherWindowOf(id) ?? shell : shell;

    /// <summary>"1 row", "3 rows" – for headings and notices.</summary>
    public static string RowsText(long rows) => TextFormat.Plural(rows, GridText.Export_RowsOne, GridText.Export_RowsOther);

    /// <summary>"3 rows copied as a table." and the like.</summary>
    public static string CopiedText(ExportCopy kind, int rows) => kind switch
    {
        ExportCopy.Insert => TextFormat.Plural(rows, GridText.Export_CopiedAsInsertOne, GridText.Export_CopiedAsInsertOther),
        ExportCopy.CSharpObjects => TextFormat.Plural(rows, GridText.Export_CopiedAsCSharpObjectsOne, GridText.Export_CopiedAsCSharpObjectsOther),
        ExportCopy.HasData => TextFormat.Plural(rows, GridText.Export_CopiedAsHasDataOne, GridText.Export_CopiedAsHasDataOther),
        ExportCopy.Markdown => TextFormat.Plural(rows, GridText.Export_CopiedAsMarkdownOne, GridText.Export_CopiedAsMarkdownOther),
        _ => TextFormat.Plural(rows, GridText.Export_CopiedAsTableOne, GridText.Export_CopiedAsTableOther),
    };

    /// <summary>
    /// Ctrl+C with several rows selected, in either grid (R5b: written in both): the rows as a table, rows no longer loaded
    /// named as not copied. A missing clipboard says so itself (<see cref="GridBridge.CopyTextAsync"/>).
    /// </summary>
    /// <param name="selected">The selected rows in order; null for one no longer loaded.</param>
    /// <param name="shown">The columns the grid shows (<see cref="TableDetails.ShownColumns"/>, WP-119); null copies all.</param>
    public static async Task CopyRowsAsync(
        ShellState shell, GridBridge grid, TableDetails table, IReadOnlyList<RowData?> selected, IReadOnlyList<int>? shown = null)
    {
        var rows = selected.OfType<RowData>().ToList();
        var export = ClipboardText.Of(DelimitedExport.Build(table, rows, DelimitedExport.ClipboardSeparator, shown));
        if (await grid.CopyTextAsync(shell, export.Text))
        {
            shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
            shell.Notify(CopiedText(ExportCopy.Table, rows.Count), WithMissing(export.Warnings, selected.Count - rows.Count));
        }
    }

    /// <summary>
    /// The shortcut "Copy as table" without marked cells, in either grid (WP-107): the rows as Ctrl+C copies several, and HTML
    /// beside the text – Ctrl+C itself stays text (Excel takes the HTML when it is there). Rows no longer loaded are named
    /// as not copied.
    /// </summary>
    /// <param name="selected">The rows in order; null for one no longer loaded.</param>
    /// <param name="shown">As in <see cref="CopyRowsAsync"/>.</param>
    public static async Task CopyRowsAsTableAsync(
        ShellState shell, IClipboardService clipboard, TableDetails table, IReadOnlyList<RowData?> selected, IReadOnlyList<int>? shown = null)
    {
        var rows = selected.OfType<RowData>().ToList();
        if (rows.Count == 0)
        {
            // Scrolled away and unloaded: said, not silent – the clipboard keeps what it had (Review WP-107).
            if (selected.Count > 0)
            {
                shell.Notify(TextFormat.Plural(selected.Count, GridText.Grid_SelectedRowsNotCopiedOne, GridText.Grid_SelectedRowsNotCopiedOther));
            }

            return;
        }

        var export = DelimitedExport.Build(table, rows, DelimitedExport.ClipboardSeparator, shown);
        var warnings = WithMissing(export.Warnings, selected.Count - rows.Count);
        if (!await PutTableAsync(clipboard.SetTextAsync, clipboard, export.Text, rows.Count, shown?.Count ?? table.Columns.Count,
                () => CopiedTable.Of(table, rows, shown), warnings))
        {
            shell.Notify(CommonText.ClipboardUnavailable, level: NoticeLevel.Warning);
            return;
        }

        shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
        shell.Notify(CopiedText(ExportCopy.Table, rows.Count), warnings);
    }

    /// <summary>
    /// "Copy as table" (WP-107): the text and, up to <see cref="CopiedTable.MaxHtmlCells"/> cells, HTML beside it through the
    /// host – Teams, Outlook and Word paste a table. Beyond, only the text, said in <paramref name="warnings"/> (decision of
    /// the user, 2026-12-17: not silently).
    /// </summary>
    /// <param name="copy">Writes the text alone (too many cells for HTML).</param>
    /// <param name="table">Built only when it fits: not a second copy of every cell just to drop it (Review WP-107).</param>
    internal static Task<bool> PutTableAsync(
        Func<string, Task<bool>> copy, IClipboardService clipboard, string text, int rows, int columns, Func<CopiedTable> table, List<string> warnings)
    {
        text = ClipboardText.Of(text, warnings); // the HTML drops control characters itself
        if (CopiedTable.Fits(rows, columns))
        {
            return clipboard.SetTextAndHtmlAsync(text, CopiedTable.ClipboardHtml(table().Html()));
        }

        warnings.Add(TextFormat.Format(GridText.Copy_TextOnly, CopiedTable.MaxHtmlCells));
        return copy(text);
    }

    private static List<string> WithMissing(IReadOnlyList<string> warnings, int missing) => missing == 0
        ? [.. warnings]
        : [.. warnings, TextFormat.Plural(missing, GridText.Grid_SelectedRowsNotCopiedOne, GridText.Grid_SelectedRowsNotCopiedOther)];

    /// <summary>Ctrl+C on one cell, in either grid: its full value, and what it lacks (a LOB with only its preview loaded).</summary>
    public static async Task CopyCellAsync(ShellState shell, GridBridge grid, ColumnInfo column, object? value)
    {
        var cell = ClipboardText.Cell(column, value);
        if (!await grid.CopyTextAsync(shell, cell.Text))
        {
            return;
        }

        // A value not copied (a LOB preview) left the clipboard empty: Ctrl+V must not take that for NULL.
        shell.CellCopied(cell.Warnings.Count == 0 ? cell.Text : null);
        if (cell.Warnings.Count > 0)
        {
            shell.Notify(ClipboardText.NoticeOf(cell), cell.Warnings);
        }
    }

    /// <summary>The full value (like Ctrl+C), not the shortened display text.</summary>
    public async Task CopyValueAsync(ColumnInfo column, object? value)
    {
        var cell = ClipboardText.Cell(column, value);
        var copied = await dom.CopyTextAsync(cell.Text);
        await close();
        if (!copied)
        {
            shell.Notify(CommonText.ClipboardUnavailable, level: NoticeLevel.Warning);
            return;
        }

        shell.CellCopied(cell.Warnings.Count == 0 ? cell.Text : null);
        if (cell.Warnings.Count > 0)
        {
            shell.Notify(ClipboardText.NoticeOf(cell), cell.Warnings); // a LOB with only its preview loaded, a type that is not exported
        }
    }

    /// <summary>Copies any text (a C# value); only a missing clipboard is worth a word.</summary>
    public async Task CopyTextAsync(string text)
    {
        var copied = await dom.CopyTextAsync(text);
        await close();
        if (!copied)
        {
            shell.Notify(CommonText.ClipboardUnavailable, level: NoticeLevel.Warning);
            return;
        }

        shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
    }

    /// <summary>"Copy as table" of the selected rows (WP-107): HTML beside the text, <see cref="PutTableAsync"/>.</summary>
    /// <param name="table">Built only when it fits (<see cref="PutTableAsync"/>).</param>
    public async Task CopyTableAsync(ExportText export, int columns, Func<CopiedTable> table)
    {
        List<string> warnings = [.. export.Warnings];
        var copied = await PutTableAsync(dom.CopyTextAsync, clipboard, export.Text, export.Rows, columns, table, warnings);
        await close();
        if (copied)
        {
            shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
        }

        shell.Notify(copied ? CopiedText(ExportCopy.Table, export.Rows) : CommonText.ClipboardUnavailable, Warnings(warnings), level: copied ? null : NoticeLevel.Warning);
    }

    /// <param name="kind">How the rows were copied: picks the notice.</param>
    public async Task CopyAsync(ExportText export, ExportCopy kind)
    {
        export = ClipboardText.Of(export);
        var copied = await dom.CopyTextAsync(export.Text);
        await close();
        if (copied)
        {
            shell.CellCopied(null); // not one cell: Ctrl+V reads the clipboard as it is (fix-grid-paste)
        }

        var text = copied ? CopiedText(kind, export.Rows) : CommonText.ClipboardUnavailable;
        NoticeLevel? level = copied ? null : NoticeLevel.Warning;
        if (kind is ExportCopy.CSharpObjects or ExportCopy.HasData)
        {
            shell.NotifyNamingValues(text, Warnings(export.Warnings), level, NoticeSource.Of(connection)); // a value without a C# literal
        }
        else
        {
            shell.Notify(text, Warnings(export.Warnings), level: level, on: NoticeSource.Of(connection));
        }
    }

    /// <summary>The values of one column of the selected rows (WP-57); rows no longer loaded are named as not copied.</summary>
    /// <param name="column">The column as presented; <see cref="ExportColumn.Source"/> is the index of its value.</param>
    public async Task CopyColumnAsync(ExportColumn column, string columnName, ColumnValuesFormat format, IReadOnlyList<RowData> rows)
    {
        await ColumnValueCopies.CopyRowsAsync(shell, dom.CopyTextAsync, column, columnName, format, rows, missingRows, NoticeSource.Of(connection));
        await close();
    }

    /// <summary>The selected rows as a file (CSV, Excel, INSERT script): <see cref="SaveFileAsync"/>; rows no longer loaded are named as not exported.</summary>
    /// <param name="fileName">Offered file name with extension.</param>
    /// <param name="filter">Label of the file type in the dialog, e.g. <c>Excel workbook</c>.</param>
    public Task SaveRowsAsync(string fileName, string filter, int rows, Func<Stream, IProgress<long>, CancellationToken, Task<ExportSummary>> write) =>
        SaveFileAsync(fileName, filter, rows, write, Warnings, workspaceId: null);

    /// <summary>All rows of a grid's query as a file (WP-54): <see cref="SaveFileAsync"/>.</summary>
    /// <param name="workspaceId">The workspace whose session reads the rows.</param>
    /// <param name="resetSession">Gives up the session that reads if it is not the workspace's (<see cref="BackgroundRead.ResetSession"/>).</param>
    /// <param name="pending">Rows with pending changes the read does not have (<see cref="AllRowsExport.Pending"/>): the notice says so.</param>
    public Task SaveAllRowsAsync(
        string fileName, string filter, long? total, Guid workspaceId, Func<Stream, IProgress<long>, CancellationToken, Task<ExportSummary>> write,
        Action? resetSession = null, int pending = 0) =>
        SaveFileAsync(fileName, filter, total, write, warnings => [.. warnings, .. ColumnValueCopies.PendingLeftOut(pending)], workspaceId, resetSession);

    /// <summary>All rows of a grid's query as CSV.</summary>
    /// <param name="shown">The columns the grid shows (<see cref="TableDetails.ShownColumns"/>, WP-119); null writes all.</param>
    /// <param name="name">The offered file name without extension.</param>
    public Task SaveAllCsvAsync(AllRowsExport all, TableDetails table, IReadOnlyList<int>? shown, string name) =>
        SaveAllRowsAsync(name + ".csv", GridText.Export_CsvFilter, all.Total, all.WorkspaceId, (stream, progress, ct) =>
            RowExport.WriteAsync(all.Read, DelimitedExport.CreateWriter(stream, table, shown), null, progress, ct), all.ResetSession, all.Pending?.Invoke() ?? 0);

    /// <summary>All rows of a grid's query as an Excel file.</summary>
    /// <param name="excel">The columns and the names they write, looked up while reading.</param>
    /// <param name="name">The offered file name without extension.</param>
    public Task SaveAllXlsxAsync(AllRowsExport all, AllRowsExcel excel, string name) =>
        SaveAllRowsAsync(name + ".xlsx", GridText.Export_XlsxFilter, all.Total, all.WorkspaceId, async (stream, progress, ct) =>
            await RowExport.WriteAsync(all.Read, await XlsxExport.CreateWriterAsync(stream, excel.Columns, name, null, ct), excel.Names, progress, ct),
            all.ResetSession, all.Pending?.Invoke() ?? 0);

    /// <summary>
    /// The way out of a copy with too many cells: "all rows" of the export menu as links of its notice, one per format – the
    /// export has no dialog of its own to open.
    /// </summary>
    /// <param name="shown">As in <see cref="SaveAllCsvAsync"/>.</param>
    public IReadOnlyList<NoticeLink> AllRowsLinks(AllRowsExport all, TableDetails table, IReadOnlyList<int>? shown, string name, ConnectionHub hub)
    {
        // The history keeps the link longer than the connection may be open. Connected anew the workspace has the same id, but the
        // sessions the link reads on are those of the scope that is gone (code review, 2). A closed workspace has none either (8).
        bool IsOpen() => connection is not null && hub.OwnerOf(all.WorkspaceId) is { } scope && scope.Active == connection
            && scope.Workspaces.Find(all.WorkspaceId) is { IsOpen: true };
        return
        [
            new(GridText.GridMenu_SaveCsv, all.TitleOf(GridText.GridMenu_SaveCsvTitle), () => SaveAllCsvAsync(all, table, shown, name)) { IsAvailable = IsOpen },
            new(GridText.GridMenu_SaveXlsx, all.TitleOf(GridText.GridMenu_SaveXlsxTitle), () => SaveAllXlsxAsync(all, all.Excel(), name)) { IsAvailable = IsOpen },
        ];
    }

    /// <summary>
    /// An export to a file (review 3.40.0 A13, WP-54): the native dialog first, then the file is written in the background,
    /// block by block, shown in the status bar with its rows and a cancel button. It goes into a temporary file beside the
    /// target (<see cref="AtomicFile"/>): a cancelled or failed export leaves no half file, an existing one stays as it was.
    /// A database error is logged and shown like any other (<see cref="DbCalls"/>).
    /// </summary>
    /// <param name="total">Rows expected, if known: the status bar shows "x of n".</param>
    /// <param name="write">Writes the file into the stream, reporting the rows written.</param>
    private async Task SaveFileAsync(
        string fileName, string filter, long? total, Func<Stream, IProgress<long>, CancellationToken, Task<ExportSummary>> write,
        Func<IReadOnlyList<string>, IReadOnlyList<string>> warnings, Guid? workspaceId, Action? resetSession = null)
    {
        await close();
        if (await files.AskPathAsync(fileName, filter) is not { Length: > 0 } path)
        {
            return;
        }

        var label = Path.GetFileName(path);
        if (Now.BackgroundReads.IsWriting(path))
        {
            // The dialog asks before it replaces a file, but this one is not there yet: the export done last won, both said "saved".
            Now.Notify(TextFormat.Format(GridText.Export_SameFile, label), level: NoticeLevel.Warning, on: NoticeSource.Of(connection));
            return;
        }

        try
        {
            var result = await Now.RunInBackgroundAsync(logger, connection, label, total, null, workspaceId,
                (progress, token) => AtomicFile.WriteExportAsync(path, (stream, ct) => write(stream, progress, ct), token), resetSession: resetSession, path: path);
            if (result.Value is { } summary)
            {
                foreach (var failure in summary.Failures)
                {
                    QueryErrorLog.Log(logger, failure, connection?.Profile); // names left out: the toast says so, the log says why
                }

                Now.Notify(TextFormat.Plural(summary.Rows, GridText.Export_SavedOne, GridText.Export_SavedOther, path), warnings(summary.Warnings),
                    level: summary.Failures.Count > 0 ? NoticeLevel.Warning : null, on: NoticeSource.Of(connection),
                    error: summary.Failures.Count > 0 ? new AggregateException(summary.Failures) : null);
            }
            else if (result.Cancelled)
            {
                Now.Notify(TextFormat.Format(GridText.Export_Cancelled, label), on: NoticeSource.Of(connection));
            }
            else
            {
                Now.ShowFailure(result, inBackground: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Now.Notify(TextFormat.Format(CommonText.SaveFailed, ex.Message), on: NoticeSource.Of(connection), error: ex);
        }
    }

    private IReadOnlyList<string> Warnings(IReadOnlyList<string> warnings) => missingRows == 0
        ? warnings
        : [.. warnings, TextFormat.Format(GridText.Export_MissingRows, RowsText(missingRows))];
}
