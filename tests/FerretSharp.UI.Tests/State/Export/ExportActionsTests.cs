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

    /// <summary>
    /// Deep review 3.83.0 copy-export-restore, A26: the second export into a file not there yet replaced the first without a question,
    /// both said "saved".
    /// </summary>
    [Fact]
    public async Task A_second_export_into_the_file_being_written_is_refused()
    {
        var path = Target("KUNDEN.csv");

        await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), async (stream, _, ct) =>
        {
            await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, Guid.NewGuid(), (_, _, _) => throw new InvalidOperationException("written"));
            Assert.StartsWith("KUNDEN.csv wird gerade", _shell.Notice!.Text, StringComparison.Ordinal);
            return await WriteAsync(stream, "erster", ct);
        });

        Assert.Equal("erster", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, A12, A25: what the read does not have is said, and only a read on the workspace's session holds it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_rows_name_pending_changes_and_hold_the_workspace_only_on_its_own_session(bool ownSession)
    {
        Target("KUNDEN.csv");
        var workspace = Guid.NewGuid();
        (bool In, bool For) reading = default;

        await Actions().SaveAllRowsAsync("KUNDEN.csv", "CSV", null, workspace, (stream, _, ct) =>
        {
            reading = (_shell.BackgroundReads.ReadingIn(workspace) is not null, _shell.BackgroundReads.ReadingFor(workspace) is not null);
            return WriteAsync(stream, "a;b", ct);
        }, ownSession ? () => { } : null, pending: 2);

        Assert.Equal((!ownSession, true), reading);
        Assert.Equal(ColumnValueCopies.PendingLeftOut(2), _shell.Notice!.Warnings);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, C6: remembered, Ctrl+V would have set the next cell to NULL.</summary>
    [Fact]
    public async Task A_lob_preview_that_was_not_copied_is_not_remembered_as_a_copied_value()
    {
        var js = Substitute.For<IJSRuntime>();
        var module = Substitute.For<IJSObjectReference>();
        js.InvokeAsync<IJSObjectReference>(default!, default(object?[])).ReturnsForAnyArgs(module);
        module.InvokeAsync<bool>("copyText", Arg.Any<object?[]>()).Returns(true);
        var actions = new ExportActions(_shell, new DomModule(js), _clipboard, _files, 0, () => Task.CompletedTask, new ListLogger(), null);
        var note = new ColumnInfo("NOTIZ", "CLOB", null, false, null, null, true, false, null, 1);

        await actions.CopyValueAsync(note, "kurz");
        Assert.Equal("kurz", _shell.CopiedCell);
        await actions.CopyValueAsync(note, new LobValue("Anf", 5000));

        Assert.Null(_shell.CopiedCell);
        Assert.Single(_shell.Notice!.Warnings);
    }

    /// <summary>Deep review 3.83.0 copy-export-restore, C11: names of an export of Prod that failed went to the log with their binds.</summary>
    [Fact]
    public async Task A_failed_lookup_of_names_is_logged_without_values_on_prod()
    {
        await using var app = new TestApp();
        var scope = await app.OpenAsync(TestApp.Profile("Prod", ConnectionKind.Prod));
        var log = new ListLogger();
        var actions = new ExportActions(app.Shell, new DomModule(Substitute.For<IJSRuntime>()), _clipboard, _files, 0, () => Task.CompletedTask, log, scope.Active);
        Target("KUNDEN.csv");
        var failure = new DatabaseException("no such table", "ORA-00942")
        {
            Statement = new Core.Query.QuerySpec("SELECT :k0 FROM dual", [new Core.Query.QueryParameter("k0", "geheim", Core.Query.OracleTypeHint.Varchar2)]),
        };

        await actions.SaveAllRowsAsync("KUNDEN.csv", "CSV", null, scope.Workspaces.Active!.Id, async (stream, _, ct) =>
            await WriteAsync(stream, "a", ct) with { Failures = [failure] });

        Assert.Contains("ORA-00942", string.Join("\n", log.Lines), StringComparison.Ordinal);
        Assert.DoesNotContain("geheim", string.Join("\n", log.Lines), StringComparison.Ordinal);
    }

    /// <summary>
    /// Code review of small-index-hints-and-copy-limit, 5: a file export of a second window said its end there – closed by then, or
    /// left by the connection – and nobody saw it.
    /// </summary>
    [Theory]
    [InlineData("before the click", false)]
    [InlineData("in the dialog", false)]
    [InlineData("while writing", false)]
    [InlineData("while writing", true)]
    public async Task What_became_of_an_export_is_said_in_the_window_the_connection_is_in_by_then(string moves, bool fails)
    {
        await using var app = new TestApp();
        var other = app.OpenWindow();
        var scope = await app.OpenInAsync(other.Window, TestApp.Profile("Test"));
        var actions = new ExportActions(other.State, new DomModule(Substitute.For<IJSRuntime>()), _clipboard, _files, 0, () => Task.CompletedTask, new ListLogger(), scope.Active);
        void Move(string now)
        {
            if (now == moves)
            {
                app.Hub.CloseWindow(other.Window); // its connections go to the main window
                other.Dispose();
            }
        }

        _files.AskPathAsync(default!, default!).ReturnsForAnyArgs(_ =>
        {
            Move("in the dialog");
            return _folder.Combine("KUNDEN.csv");
        });

        Move("before the click");
        await actions.SaveAllRowsAsync("KUNDEN.csv", "CSV", null, scope.Workspaces.Active!.Id, (stream, _, ct) =>
        {
            Move("while writing");
            return fails ? throw new DatabaseException("Snapshot zu alt", "ORA-01555") : WriteAsync(stream, "a", ct);
        });

        Assert.Equal((fails ? "ORA-01555" : null, !fails), (app.Shell.ErrorDetails?.ErrorCode, app.Shell.Notice is not null));
        Assert.Null(other.State.Notice);
        Assert.Null(other.State.ErrorDetails);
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
        export.Cancel(); // and the button, before the status bar drew again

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
