using System.Globalization;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-58: marked cells copied as shown with rows not loaded read first, and whole columns read again.</summary>
public sealed class CellCopiesTests
{
    private static ColumnInfo Col(string name, string type) => new(name, type, null, false, null, null, true, false, null, 0);

    private static readonly TableDetails Kunden = new(
        new TableSummary("APP", "KUNDEN", TableKind.Table),
        [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2"), Col("ART", "NUMBER"), Col("NOTIZ", "CLOB")], ["ID"], [], false);

    private readonly ShellState _shell = new();
    private readonly IClipboardService _clipboard = Substitute.For<IClipboardService>();
    private readonly List<string> _copied = [];

    /// <summary>The HTML put beside the text through the host (WP-107).</summary>
    private readonly List<string> _html = [];
    private readonly List<(int Start, int Count)> _reads = [];

    /// <summary>The rows the grid has loaded, by grid index; the others are "in the database".</summary>
    private readonly Dictionary<int, RowData> _loaded = [];

    public CellCopiesTests()
    {
        _clipboard.SetTextAsync(default!).ReturnsForAnyArgs(call =>
        {
            _copied.Add(call.Arg<string>());
            return true;
        });
        _clipboard.SetTextAndHtmlAsync(default!, default!).ReturnsForAnyArgs(call =>
        {
            _copied.Add(call.ArgAt<string>(0));
            _html.Add(call.ArgAt<string>(1));
            return true;
        });
    }

    private static RowData Row(int id) => new(RowKey.None.Instance, [(decimal)id, $"N{id}", id % 2 == 0 ? 2m : 7m, null]);

    /// <summary>ART as the C# model shows it: an enum member for 2.</summary>
    private static ExportColumn ColumnOf(int column) => column == 2
        ? new ExportColumn("Art", 2, Kunden.Columns[2]) { Present = v => v is 2m ? "Gewerbe (2)" : v }
        : new ExportColumn(Kunden.Columns[column].Name, column, Kunden.Columns[column]);

    /// <param name="added">Rows committed in front of the loaded ones since they were read: the database's row at index i is row i - added.</param>
    private MarkedCells Grid(Func<IReadOnlyList<int>, AllColumnValues>? all = null, int pending = 0, int rowsInDatabase = int.MaxValue, int added = 0) => new(
        ColumnOf,
        i => _loaded.GetValueOrDefault(i),
        (start, count, _) =>
        {
            _reads.Add((start, count));
            return Task.FromResult<IReadOnlyList<RowData>?>([.. Enumerable.Range(start, Math.Max(0, Math.Min(count, rowsInDatabase - start))).Select(i => Row(i - added))]);
        },
        all,
        _ => pending,
        Workspace);

    private static readonly Guid Workspace = Guid.NewGuid();

    private Task<bool> CopyAsync(string text)
    {
        _copied.Add(text);
        return Task.FromResult(true);
    }

    private Task CopyAsync(MarkedCells grid, GridMarks marks, MarksCopy kind) =>
        CellCopies.CopyAsync(_shell, CopyAsync, _clipboard, new ListLogger(), null, grid, marks, kind);

    private void Load(int from, int to)
    {
        for (var i = from; i <= to; i++)
        {
            _loaded[i] = Row(i);
        }
    }

    [Fact]
    public async Task A_range_copies_its_cells_as_shown_in_display_order()
    {
        Load(0, 9);

        await CopyAsync(Grid(), new GridMarks(2, 3, ["c2", "c1"], false), MarksCopy.Cells);

        Assert.Equal(["Gewerbe (2)\tN2\r\n7\tN3"], _copied);
        Assert.Empty(_reads);
        Assert.Equal("2 × 2 Zellen kopiert.", _shell.Notice!.Text);
    }

    [Fact]
    public async Task One_marked_cell_is_copied_like_ctrl_c_on_it_and_remembered_for_ctrl_v()
    {
        _loaded[0] = new RowData(RowKey.None.Instance, [1m, "Zeile 1\nZeile 2", 2m, new LobValue("Vorschau", 5000)]);

        await CopyAsync(Grid(), new GridMarks(0, 0, ["c1"], false), MarksCopy.Cells);
        await CopyAsync(Grid(), new GridMarks(0, ColumnValues.MaxValues, ["c0", "c1"], false), MarksCopy.Cells); // too many: not copied
        var copied = _shell.CopiedCell;
        await CopyAsync(Grid(), new GridMarks(0, 0, ["c2"], false), MarksCopy.Cells); // the value, not the enum's member
        var value = _shell.CopiedCell;
        await CopyAsync(Grid(), new GridMarks(0, 0, ["c3"], false), MarksCopy.Cells); // only the preview: not copied
        var lob = _shell.CopiedCell;
        await CopyAsync(Grid(), new GridMarks(0, 0, ["c1", "c2"], false), MarksCopy.Cells);

        Assert.Equal(["Zeile 1\nZeile 2", "2", "", "\"Zeile 1\nZeile 2\"\tGewerbe (2)"], _copied); // not quoted alone
        Assert.Equal("Zeile 1\nZeile 2", copied); // a copy that failed keeps it
        Assert.Equal("2", value);
        Assert.Null(lob); // an empty clipboard here is no NULL to paste
        Assert.Null(_shell.CopiedCell); // several cells forget it
    }

    /// <summary>
    /// Review WP-107: a CHR(0) in a value ended the text on the clipboard – what came behind it was missing, without a word. A cell
    /// copied so is not the whole value: Ctrl+V must not take it for that.
    /// </summary>
    [Theory]
    [InlineData(MarksCopy.Cells, 1, "a1")]
    [InlineData(MarksCopy.Cells, 2, "a1\r\nb2")]
    [InlineData(MarksCopy.Table, 2, "NAME\r\na1\r\nb2")]
    [InlineData(MarksCopy.Markdown, 2, "| NAME |\n| --- |\n| a1 |\n| b2 |\n")]
    public async Task A_nul_character_does_not_end_the_copied_text(MarksCopy kind, int rows, string copied)
    {
        _loaded[0] = new RowData(RowKey.None.Instance, [1m, "a\01", 2m, null]);
        _loaded[1] = new RowData(RowKey.None.Instance, [2m, "b\02", 2m, null]);
        _shell.CellCopied("before");

        await CopyAsync(Grid(), new GridMarks(0, rows - 1, ["c1"], false), kind);

        Assert.Equal([copied], _copied);
        Assert.Equal([TextFormat.Plural(rows, GridText.Copy_NulLeftOutOne, GridText.Copy_NulLeftOutOther)], _shell.Notice!.Warnings);
        Assert.Null(_shell.CopiedCell);
    }

    [Fact]
    public async Task As_a_table_the_range_gets_its_headers()
    {
        Load(0, 9);

        await CopyAsync(Grid(), new GridMarks(1, 1, ["c0", "c2"], false), MarksCopy.Table);

        Assert.Equal(["ID\tArt\r\n1\t7"], _copied);
        // WP-107: HTML beside the text, through the host – Teams and Outlook paste a table.
        var html = Assert.Single(_html);
        Assert.StartsWith("Version:0.9", html);
        Assert.Contains(">Art</th>", html);
        Assert.Equal("1 × 2 Zellen als Tabelle kopiert.", _shell.Notice!.Text);
        Assert.Empty(_shell.Notice.Warnings);
    }

    /// <summary>WP-107: beyond 10,000 cells only the text goes, and the notice says why – not silently.</summary>
    [Fact]
    public async Task A_table_too_large_for_html_is_copied_as_text_and_says_so()
    {
        Load(0, CopiedTable.MaxHtmlCells / 2);

        await CopyAsync(Grid(), new GridMarks(0, CopiedTable.MaxHtmlCells / 2, ["c0", "c1"], false), MarksCopy.Table);

        Assert.Empty(_html);
        Assert.StartsWith("ID\tNAME\r\n0\tN0\r\n", Assert.Single(_copied));
        Assert.StartsWith("Als Text kopiert, zu groß für eine Tabelle", Assert.Single(_shell.Notice!.Warnings));
    }

    [Fact]
    public async Task As_markdown_the_range_is_a_markdown_table_with_its_headers()
    {
        Load(0, 9);

        await CopyAsync(Grid(), new GridMarks(1, 2, ["c1", "c2"], false), MarksCopy.Markdown);

        Assert.Equal(["| NAME | Art |\n| --- | --- |\n| N1 | 7 |\n| N2 | Gewerbe (2) |\n"], _copied);
        Assert.Empty(_html);
        Assert.Equal("2 × 2 Zellen als Markdown kopiert.", _shell.Notice!.Text);
    }

    [Fact]
    public async Task Rows_of_a_range_that_are_not_loaded_are_read_gap_by_gap()
    {
        Load(0, 499);
        Load(1500, 1999); // dropped from the cache in between, or never loaded

        await CopyAsync(Grid(), new GridMarks(498, 1501, ["c0"], false), MarksCopy.Cells);

        Assert.Equal([(499, 1002)], _reads); // one query for the gap and its loaded neighbours, not a block at a time
        var lines = _copied.Single().Split("\r\n");
        Assert.Equal(1004, lines.Length);
        Assert.Equal(Enumerable.Range(498, 1004).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)), lines);
    }

    [Fact]
    public async Task A_long_gap_is_read_in_parts()
    {
        Load(CellCopies.ReadSize + 10, CellCopies.ReadSize + 10); // the row after the range, loaded: it checks the reads (R11 #4)

        await CopyAsync(Grid(), new GridMarks(0, CellCopies.ReadSize + 9, ["c0"], false), MarksCopy.Cells);

        // The second part checks where the first ended, and joins the loaded row after the range.
        Assert.Equal([(0, CellCopies.ReadSize), (CellCopies.ReadSize - 1, 12)], _reads);
        Assert.Equal(CellCopies.ReadSize + 10, _copied.Single().Split("\r\n").Length);
    }

    /// <summary>
    /// Review 3.75.0 write path, A7: a gap is read in a new query. Rows committed in front meanwhile shift it, and rows of
    /// the range were taken twice while rows behind it came in. The loaded neighbours are read along and must match.
    /// </summary>
    [Theory]
    [InlineData(2, 0, 2, 6, 9)] // a gap between loaded rows
    [InlineData(2, 3, 9, -1, -1)] // a gap at the start, before loaded rows
    [InlineData(2, 0, 4, -1, -1)] // a gap at the end, after loaded rows
    public async Task A_gap_that_no_longer_lines_up_with_the_loaded_rows_copies_nothing(int added, int loadedFrom, int loadedTo, int alsoFrom, int alsoTo)
    {
        Load(loadedFrom, loadedTo);
        if (alsoFrom >= 0)
        {
            Load(alsoFrom, alsoTo);
        }

        await CopyAsync(Grid(added: added), new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
        Assert.Equal(GridText.Marks_Shifted, _shell.Notice?.Text);
    }

    /// <summary>
    /// Review WP-106: another filter applied while the rest was read. The rows around the gap may match all the same – both parts
    /// line up here –, and the copy held rows of two filters.
    /// </summary>
    [Fact]
    public async Task A_range_read_across_two_filters_copies_nothing()
    {
        Load(0, 2);
        Load(9, 9);
        var current = true;
        var grid = Grid() with { IsCurrent = () => current };
        var read = grid.ReadRows;

        await CopyAsync(grid with
        {
            ReadRows = (start, count, token) =>
            {
                current = false;
                return read(start, count, token);
            },
        }, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
        Assert.Equal(GridText.Marks_Shifted, _shell.Notice?.Text);
    }

    /// <summary>Review 3.83.0, C10: rows gone since – the read ends before the loaded row behind the gap – threw instead of saying so.</summary>
    [Fact]
    public async Task A_gap_whose_rows_are_gone_copies_nothing()
    {
        Load(0, 2);
        Load(6, 9);

        await CopyAsync(Grid(rowsInDatabase: 5), new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
        Assert.Equal(GridText.Marks_Shifted, _shell.Notice?.Text);
    }

    [Fact]
    public async Task A_read_that_ends_early_ends_the_range_there()
    {
        Load(0, 0);

        await CopyAsync(Grid(rowsInDatabase: 3), new GridMarks(1, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Equal(["1\r\n2"], _copied);
    }

    /// <summary>
    /// Code review R11 #4: the marked range and the rows next to it are no longer loaded (marked, then scrolled far away).
    /// Nothing loaded could check the reads – rows committed in front meanwhile would put other rows in its place.
    /// </summary>
    [Fact]
    public async Task A_range_with_nothing_loaded_in_or_next_to_it_copies_nothing()
    {
        Load(500, 600);

        await CopyAsync(Grid(added: 5), new GridMarks(10, 20, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
        Assert.Empty(_reads);
        Assert.Equal(GridText.Marks_NotLoaded, _shell.Notice?.Text);
    }

    /// <summary>
    /// Review 3.54.0, A5: rows not loaded were read without a way to stop – up to twenty reads over the VPN. They are a read in
    /// the background now, with its rows and "Cancel" in the status bar.
    /// </summary>
    [Fact]
    public async Task Rows_not_loaded_are_read_in_the_background_and_cancelling_copies_nothing()
    {
        Load(10, 10); // the row after the range: it checks the read (code review R11 #4)
        long? total = null;
        var grid = Grid() with
        {
            ReadRows = (start, count, token) =>
            {
                var job = Assert.Single(_shell.BackgroundReads.Running);
                total = job.Total;
                job.Cancel();
                return Task.FromResult<IReadOnlyList<RowData>?>(token.IsCancellationRequested ? null : [.. Enumerable.Range(start, count).Select(Row)]);
            },
        };

        await CopyAsync(grid, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Equal(10, total);
        Assert.Empty(_copied);
        Assert.Empty(_shell.BackgroundReads.Running);
        Assert.Equal(TextFormat.Format(GridText.Marks_Cancelled, new GridMarks(0, 9, ["c0"], false).Text), _shell.Notice!.Text);
    }

    /// <summary>
    /// Review of R8: the loop over a range ran on the thread pool and read the grid's row cache there while the grid filled
    /// it. It stays on the caller's thread now; the read runs under the workspace, so a commit waits until it is done.
    /// </summary>
    [Fact]
    public async Task Reading_rows_not_loaded_stays_on_the_ui_thread_and_holds_the_workspace()
    {
        using var ui = new UiThread();
        Load(0, 1);
        var offThread = new List<string>();
        Guid? holding = null;
        var grid = Grid() with
        {
            RowAt = i =>
            {
                if (!ui.IsCurrent)
                {
                    offThread.Add($"row {i}");
                }

                return _loaded.GetValueOrDefault(i);
            },
            ReadRows = async (start, count, _) =>
            {
                holding = _shell.BackgroundReads.ReadingIn(Workspace)?.WorkspaceId;
                await Task.Yield(); // a read leaves the thread itself
                return [.. Enumerable.Range(start, count).Select(Row)];
            },
        };

        await ui.RunAsync(() => CopyAsync(grid, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells));

        Assert.Empty(offThread);
        Assert.Equal(Workspace, holding);
        Assert.Equal(10, _copied.Single().Split("\r\n").Length);
    }

    [Fact]
    public async Task A_read_that_failed_copies_nothing()
    {
        Load(0, 2); // else the range is refused before anything is read
        var grid = Grid() with { ReadRows = (_, _, _) => Task.FromResult<IReadOnlyList<RowData>?>(null) };

        await CopyAsync(grid, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A33: the tab closed while the rest was read – nothing was copied, and nothing said so.</summary>
    [Fact]
    public async Task A_read_that_ends_with_its_tab_is_said_as_cancelled()
    {
        Load(0, 2);

        await CopyAsync(Grid() with { ReadRows = (_, _, _) => throw new OperationCanceledException() }, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Empty(_copied);
        Assert.NotNull(_shell.Notice);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A32: rows deleted since the range was marked – the notice still named every marked cell.</summary>
    [Fact]
    public async Task A_range_that_reaches_past_the_last_row_says_how_many_rows_came()
    {
        Load(0, 2);
        var grid = Grid() with { ReadRows = (start, _, _) => Task.FromResult<IReadOnlyList<RowData>?>([.. Enumerable.Range(start, 3).Select(Row)]) };

        await CopyAsync(grid, new GridMarks(0, 9, ["c0"], false), MarksCopy.Cells);

        Assert.Equal([TextFormat.Format(GridText.Marks_FewerRows, 5, 10)], _shell.Notice!.Warnings);

        // One cell left is copied as a cell, and says so too (code review R20, K9).
        await CopyAsync(grid with { ReadRows = (_, _, _) => Task.FromResult<IReadOnlyList<RowData>?>([Row(2)]) }, new GridMarks(2, 9, ["c0"], false), MarksCopy.Cells);
        Assert.Equal([TextFormat.Format(GridText.Marks_FewerRows, 1, 8)], _shell.Notice!.Warnings);
    }

    [Fact]
    public async Task A_range_with_too_many_cells_reads_and_copies_nothing()
    {
        await CopyAsync(Grid(), new GridMarks(0, ColumnValues.MaxValues / 2, ["c0", "c1"], false), MarksCopy.Cells);

        Assert.Empty(_reads);
        Assert.Empty(_copied);
        Assert.StartsWith($"Mehr als {ColumnValues.MaxValues.ToString("N0", CultureInfo.CurrentCulture)} Zellen – nichts kopiert", _shell.Notice!.Text);
    }

    [Fact]
    public async Task A_range_of_one_column_gives_an_in_list_of_database_values_but_several_columns_none()
    {
        Load(0, 9);

        await CopyAsync(Grid(), new GridMarks(0, 3, ["c1", "c2"], false), MarksCopy.InList);
        Assert.Empty(_copied);

        await CopyAsync(Grid(), new GridMarks(0, 3, ["c2"], false), MarksCopy.InList);
        Assert.Equal(["2, 7"], _copied);
    }

    /// <summary>All values of the wanted columns in one block, like the table's query over these columns.</summary>
    private static AllColumnValues All(IReadOnlyList<int> columns, params RowData[] rows) =>
        new("Alle Zeilen des Filters", rows.Length,
            _ => RowExport.FromRows([.. rows.Select(r => new RowData(RowKey.None.Instance, [.. columns.Select(c => r.Values[c])]))]),
            [.. Enumerable.Range(0, columns.Count)], "", Guid.NewGuid());

    [Fact]
    public async Task Whole_columns_are_read_again_and_copied_through_the_host_with_a_note_on_pending_changes()
    {
        IReadOnlyList<int>? asked = null;
        var grid = Grid(columns =>
        {
            asked = columns;
            var all = All(columns, Row(1), Row(2));
            return all with { Read = distinct => async (onBlock, ct) =>
            {
                Assert.NotNull(_shell.BackgroundReads.ReadingIn(all.WorkspaceId)); // no write or commit slips into it
                await all.Read(distinct)(onBlock, ct);
            } };
        }, pending: 2);

        await CopyAsync(grid, new GridMarks(-1, -1, ["c2", "c1"], true), MarksCopy.Table);

        Assert.Equal([2, 1], asked);
        Assert.Equal(["Art\tNAME\r\n7\tN1\r\nGewerbe (2)\tN2"], _copied);
        Assert.Equal("2 Spalten · alle Zeilen als Tabelle kopiert: 2 Zeilen.", _shell.Notice!.Text);
        Assert.Equal(["Stand der Datenbank: 2 Zeilen mit ausstehenden Änderungen sind nicht wie angezeigt enthalten – vorher schreiben."], _shell.Notice.Warnings);
        Assert.Empty(_shell.BackgroundReads.Running);
    }

    /// <summary>
    /// Decision of the user, 2026-11-12: whole columns known to be too large are not read up to the limit just to say so; the
    /// notice offers the export. An unknown number of rows is read as before, and so is an IN list – it takes each value once.
    /// </summary>
    [Theory]
    [InlineData(ColumnValues.MaxValues / 2 + 1, MarksCopy.Cells, false)]
    [InlineData(ColumnValues.MaxValues / 2 + 1, MarksCopy.Table, false)]
    [InlineData(ColumnValues.MaxValues / 2 + 1, MarksCopy.Markdown, false)]
    [InlineData(ColumnValues.MaxValues / 2, MarksCopy.Cells, true)]
    [InlineData(null, MarksCopy.Cells, true)]
    [InlineData(ColumnValues.MaxValues + 1, MarksCopy.InList, true)]
    public async Task Whole_columns_known_to_have_too_many_cells_are_not_read(int? rows, MarksCopy kind, bool read)
    {
        var reads = 0;
        var link = new NoticeLink("Export", "", () => Task.CompletedTask);
        var grid = Grid(columns =>
        {
            var all = All(columns, Row(1), Row(2));
            return all with
            {
                Total = rows,
                Read = distinct =>
                {
                    reads++;
                    return all.Read(distinct);
                },
            };
        }) with { Export = new("KUNDEN", () => [link]) };

        await CopyAsync(grid, new GridMarks(-1, -1, kind == MarksCopy.InList ? ["c1"] : ["c2", "c1"], true), kind);

        Assert.Equal((read ? 1 : 0, read ? 1 : 0), (reads, _copied.Count));
        Assert.Equal(!read, _shell.Notice!.Text == TextFormat.Format(GridText.Marks_ColumnsTooMany, "KUNDEN", ColumnValues.MaxValues));
        Assert.Equal(read ? [] : [link], _shell.Notice.Links);
        Assert.Equal(read ? 5 : 12, _shell.Notice.ShownFor.TotalSeconds); // time to click the link
    }

    /// <summary>Code review, 4: the notice named no table – two came as one repeated entry, with the links of the last one only.</summary>
    [Fact]
    public async Task Too_many_cells_of_two_tables_stay_two_entries_of_the_notice_history()
    {
        foreach (var name in new[] { "KUNDEN", "AUFTRAG", "AUFTRAG" })
        {
            var grid = Grid(columns => All(columns) with { Total = ColumnValues.MaxValues + 1 }) with
            {
                Export = new(name, () => [new NoticeLink(name, "", () => Task.CompletedTask)]),
            };
            await CopyAsync(grid, new GridMarks(-1, -1, ["c1"], true), MarksCopy.Cells);
        }

        Assert.Equal([("AUFTRAG", 2), ("KUNDEN", 1)], _shell.Work.Notices.Entries.Select(e => (e.Links.Single().Label, e.Count)));
    }

    [Fact]
    public async Task A_whole_column_gives_an_in_list_and_lob_columns_are_refused()
    {
        await CopyAsync(Grid(columns => All(columns, Row(1), Row(2), Row(3))), new GridMarks(-1, -1, ["c2"], true), MarksCopy.InList);
        Assert.Equal(["7, 2"], _copied); // each value once, in the order read

        await CopyAsync(Grid(columns => throw new InvalidOperationException("not read")), new GridMarks(-1, -1, ["c1", "c3"], true), MarksCopy.Cells);
        Assert.Single(_copied);
        Assert.Equal(GridText.GridMenu_CopyColumnUnavailable, _shell.Notice!.Text);
    }

    [Fact]
    public async Task Without_a_read_of_all_rows_whole_columns_copy_nothing()
    {
        await CopyAsync(Grid(all: null), new GridMarks(-1, -1, ["c1"], true), MarksCopy.Cells);

        Assert.Empty(_copied);
    }

    [Fact]
    public async Task A_loaded_result_gives_its_values_without_running_the_query()
    {
        var all = ColumnValueCopies.ForLoaded([Row(1), Row(2)], [2, 1], Guid.NewGuid());

        await CopyAsync(Grid(_ => all), new GridMarks(-1, -1, ["c2", "c1"], true), MarksCopy.Cells);

        Assert.Equal(["7\tN1\r\nGewerbe (2)\tN2"], _copied);
        Assert.Equal(2, all.Total);
    }

    /// <summary>Review WP-110, K3: rows read first take a moment – the user may be on another connection when the copy is done.</summary>
    [Theory]
    [InlineData(MarksCopy.Cells, 3)]
    [InlineData(MarksCopy.Cells, 0)] // one cell
    [InlineData(MarksCopy.InList, 3)]
    public async Task The_notice_belongs_to_the_connection_of_the_rows(MarksCopy kind, int to)
    {
        await using var app = new TestApp();
        var prod = await app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        await app.OpenAsync(TestApp.Profile("Dev")); // shown by now
        Load(0, to);

        await CellCopies.CopyAsync(app.Shell, CopyAsync, _clipboard, new ListLogger(), prod.Active, Grid(), new GridMarks(0, to, ["c1"], false), kind);

        Assert.Equal(prod.Id, Assert.Single(app.Shell.Work.Notices.Entries).Connection?.Id);
    }
}
