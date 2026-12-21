using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;
using Microsoft.JSInterop;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// A13 and WP-54: an export asks where first, then writes in the background – shown in the status bar, cancellable, never a
/// half file.
/// </summary>
public sealed class ExportActionsTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ShellState _shell = new();
    private readonly IFileSaveService _files = Substitute.For<IFileSaveService>();
    private readonly IClipboardService _clipboard = Substitute.For<IClipboardService>();

    private static readonly TableDetails Kunden = new(new TableSummary("APP", "KUNDEN", TableKind.Table),
        [new ColumnInfo("ID", "NUMBER", null, false, null, null, true, false, null, 0)], ["ID"], [], false);

    private ExportActions Actions(int missingRows = 0) =>
        new(_shell, new DomModule(Substitute.For<IJSRuntime>()), _clipboard, _files, missingRows, () => Task.CompletedTask, new ListLogger(), null);

    private string Target(string name)
    {
        var path = _folder.Combine(name);
        _files.AskPathAsync(name, "CSV").Returns(path);
        return path;
    }

    private static async Task<ExportSummary> WriteAsync(Stream stream, string text, CancellationToken ct, params string[] warnings)
    {
        await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), ct);
        return new ExportSummary(3, warnings);
    }

    [Fact]
    public async Task Saves_after_the_dialog_in_the_background_shown_while_it_runs()
    {
        var path = Target("KUNDEN.csv");
        BackgroundRead? running = null;

        await Actions(missingRows: 2).SaveRowsAsync("KUNDEN.csv", "CSV", 3, (stream, _, ct) =>
        {
            running = Assert.Single(_shell.BackgroundReads.Running);
            return WriteAsync(stream, "a;b", ct, "LOB nur Vorschau");
        });

        Assert.Equal("KUNDEN.csv", running!.Label);
        Assert.Equal(3, running.Total);
        Assert.Empty(_shell.BackgroundReads.Running);
        Assert.Equal("a;b", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal($"3 Zeilen gespeichert: {path}", _shell.Notice!.Text);
        Assert.Equal(["LOB nur Vorschau", "2 Zeilen der Auswahl nicht mehr geladen – nicht exportiert."], _shell.Notice.Warnings);
    }

    /// <summary>
    /// Review 3.44.0, C9: the target open in Excel – only the core's file handling was tested. The export says so, leaves the
    /// file as it was and is gone from the status bar; nothing is read.
    /// </summary>
    [Fact]
    public async Task A_locked_target_says_so_and_leaves_the_file_and_the_status_bar()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks a file against replacing it.");
        var path = Target("KUNDEN.csv");
        await File.WriteAllTextAsync(path, "alt", TestContext.Current.CancellationToken);
        var read = false;

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), (stream, _, ct) =>
            {
                read = true;
                return WriteAsync(stream, "neu", ct);
            });
        }

        Assert.False(read);
        Assert.StartsWith("Speichern fehlgeschlagen:", _shell.Notice!.Text);
        Assert.Empty(_shell.BackgroundReads.Running);
        Assert.Equal("alt", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([path], Directory.GetFiles(_folder.Path)); // no temporary file left
    }

    [Fact]
    public async Task All_rows_do_not_mention_selected_rows_no_longer_loaded()
    {
        Target("KUNDEN.csv");

        await Actions(missingRows: 2).SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), (stream, _, ct) => WriteAsync(stream, "a;b", ct));

        Assert.Empty(_shell.Notice!.Warnings);
    }

    [Fact]
    public async Task A_cancelled_dialog_writes_nothing()
    {
        var written = false;
        _files.AskPathAsync(default!, default!).ReturnsForAnyArgs((string?)null);

        await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), (stream, _, ct) =>
        {
            written = true;
            return WriteAsync(stream, "a;b", ct);
        });

        Assert.False(written);
        Assert.Null(_shell.Notice);
        Assert.Empty(_shell.BackgroundReads.Running);
    }

    [Fact]
    public async Task Cancelling_keeps_the_existing_file_and_says_so()
    {
        var path = Target("KUNDEN.csv");
        await File.WriteAllTextAsync(path, "alt", TestContext.Current.CancellationToken);

        await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), async (stream, _, ct) =>
        {
            await stream.WriteAsync("halb"u8.ToArray(), ct);
            _shell.BackgroundReads.Running[0].Cancel(); // the status bar's button
            ct.ThrowIfCancellationRequested();
            return new ExportSummary(0, []);
        });

        Assert.Equal("alt", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.tmp"));
        Assert.Equal("Export abgebrochen – KUNDEN.csv wurde nicht geschrieben.", _shell.Notice!.Text);
        Assert.Empty(_shell.BackgroundReads.Running);
    }

    [Fact]
    public async Task A_database_error_opens_the_error_dialog_and_leaves_no_file()
    {
        var path = Target("KUNDEN.csv");

        await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), (_, _, _) =>
            throw new DatabaseException("Snapshot zu alt", "ORA-01555"));

        Assert.Equal("ORA-01555", _shell.ErrorDetails!.ErrorCode);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.tmp"));
        Assert.Empty(_shell.BackgroundReads.Running);
    }

    [Fact]
    public async Task A_refusal_is_a_notice()
    {
        Target("SQL 1.csv");

        await Actions().SaveAllRowsAsync("SQL 1.csv", "CSV", null, Guid.NewGuid(), (_, _, _) => throw new RefusedException("Andere Spalten"));

        Assert.Equal("Andere Spalten", _shell.Notice!.Text);
        Assert.Null(_shell.ErrorDetails);
    }

    [Fact]
    public void Progress_is_reported_until_the_export_ends()
    {
        var exports = new BackgroundReads();
        var changes = 0;
        exports.Changed += () => changes++;

        var export = exports.Start("KUNDEN.xlsx", 1200);
        exports.Report(export, 500);
        exports.Report(export, 500); // nothing new
        exports.End(export);
        exports.Report(export, 1000); // a report posted before the end, arriving after it

        Assert.Equal(500, export.Rows);
        Assert.Equal(3, changes);
        Assert.Empty(exports.Running);
    }

    /// <summary>
    /// WP-107: the shortcut "Copy as table" without marked cells – the rows through the host with HTML beside the text (the
    /// shortcut may come while a background read ends), a row no longer loaded named.
    /// </summary>
    [Fact]
    public async Task The_shortcut_copies_rows_as_a_table_with_html_through_the_host()
    {
        _clipboard.SetTextAndHtmlAsync(default!, default!).ReturnsForAnyArgs(true);

        await ExportActions.CopyRowsAsTableAsync(_shell, _clipboard, Kunden, [new RowData(RowKey.None.Instance, [1m]), null]);

        await _clipboard.Received(1).SetTextAndHtmlAsync("ID\r\n1\r\n", Arg.Is<string>(h => h.Contains(">1</td>")));
        Assert.Equal("1 Zeile als Tabelle kopiert.", _shell.Notice!.Text);
        Assert.Single(_shell.Notice.Warnings); // the row no longer loaded
    }

    /// <summary>Review WP-107 (second pass): beyond the limit the cells are not built a second time only to be dropped.</summary>
    [Fact]
    public async Task Beyond_the_html_limit_only_the_text_goes_and_the_table_is_never_built()
    {
        List<string> warnings = [];
        string? copied = null;

        Assert.True(await ExportActions.PutTableAsync(
            text => Task.FromResult((copied = text) is not null), _clipboard, "T", CopiedTable.MaxHtmlCells + 1, 1,
            () => throw new InvalidOperationException("built"), warnings));

        Assert.Equal("T", copied);
        Assert.Single(warnings); // text only, said
        Assert.Empty(_clipboard.ReceivedCalls());
    }

    /// <summary>Review WP-107: with every selected row scrolled away and unloaded the shortcut did nothing, without a word.</summary>
    [Fact]
    public async Task The_shortcut_says_so_when_no_selected_row_is_loaded_any_more()
    {
        await ExportActions.CopyRowsAsTableAsync(_shell, _clipboard, Kunden, [null, null]);

        Assert.Equal("2 der markierten Zeilen sind nicht mehr geladen – nicht kopiert.", _shell.Notice!.Text);
        Assert.Empty(_clipboard.ReceivedCalls());
    }

    public void Dispose() => _folder.Dispose();

    /// <summary>Review WP-110, M1: a value without a C# literal is named in the warning – the notice history keeps it out on Prod.</summary>
    [Fact]
    public async Task Rows_copied_as_csharp_from_prod_leave_the_values_out_of_the_notice_history()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var js = Substitute.For<IJSRuntime>();
        var actions = new ExportActions(app.Shell, new DomModule(js), _clipboard, _files, 0, () => Task.CompletedTask, new ListLogger(), scope.Active);

        foreach (var kind in new[] { ExportCopy.CSharpObjects, ExportCopy.HasData })
        {
            await actions.CopyAsync(new ExportText("new Kunde()", 1, ["Name: custom converter X, database value 'Müller'"]), kind);

            Assert.Contains("Müller", Assert.Single(app.Shell.Notice!.Warnings));
            Assert.Empty(app.Shell.Work.Notices.Entries[0].Warnings);
        }

        // On Dev by the time it is copied: still a notice about Prod.
        await app.OpenAsync(TestApp.Profile("Dev"));
        await actions.CopyAsync(new ExportText("new Kunde()", 1, ["Name: custom converter X, database value 'Müller'"]), ExportCopy.HasData);
        var entry = app.Shell.Work.Notices.Entries[0];
        Assert.Equal(scope.Id, entry.Connection?.Id);
        Assert.Empty(entry.Warnings);
    }
}
