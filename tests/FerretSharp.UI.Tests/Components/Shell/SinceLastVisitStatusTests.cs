using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>The chip "N changes since …" and its dialog (WP-47; review 3.84.0 schema-objects, OT4 and A17, A27).</summary>
public sealed class SinceLastVisitStatusTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private int _tables = 1;

    [Fact]
    public async Task Opening_the_dialog_marks_the_changes_as_seen_and_the_chip_stays_muted_until_it_is_put_away()
    {
        var profile = TestApp.Profile("ERP Test");
        var store = Substitute.For<IConnectionStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([profile]));
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(profile.Id, "pw");
        var connections = new ConnectionManager(store, secrets);
        await connections.LoadAsync(Ct);
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(Arg.Any<string>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>()).Returns(call => new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now,
            [.. Enumerable.Range(1, _tables).Select(i => new ObjectSnapshot($"T{i:000}", TableKind.Table, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], [], []))]));
        var connection = FakeDatabase.Connection(reader);
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(profile, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>()).Returns(connection);
        var visits = new SinceLastVisitService(new SchemaStateStore(_folder.Combine("schema"), App.Settings), new SchemaHistoryStore(_folder.Combine("history")), new SchemaCompareLoader(connections, connector),
            new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")), NullLogger<SinceLastVisitService>.Instance, App.Time);
        Services.AddSingleton(visits);
        var scope = await App.OpenAsync(profile);
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        _tables = 303;
        App.Time.Advance(TimeSpan.FromHours(1)); // sooner, the structure read last still counts (R35, LB3)
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        var status = Render<SinceLastVisitStatus>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));
        Assert.DoesNotContain("muted", status.Find(".visit-status").ClassList);

        await FireAsync(status, ".visit-status .status-link", b => b.ClickAsync());
        Assert.Equal(profile.Id, App.Shell.SchemaHistoryOf);
        var dialog = Render<SchemaHistoryDialog>(p => p.Add(d => d.ConnectionId, profile.Id)
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell));

        await status.WaitForAssertionAsync(() => Assert.Contains("muted", status.Find(".visit-status").ClassList));
        Assert.True(visits.ReportOf(profile.Id, scope.Active.Schema)!.Seen);
        await dialog.WaitForAssertionAsync(() => Assert.Contains("2 weitere", dialog.Find(".visit-new").TextContent, StringComparison.Ordinal)); // 302 new ones, 300 listed

        // WP-120: they are not listed twice, but a search asks the history as well – and there it says when.
        Assert.Empty(dialog.FindAll(".visit-entry"));
        await FireAsync(dialog, ".visit-tools input", i => i.InputAsync("t30"));
        await dialog.WaitForAssertionAsync(() => Assert.Equal(["T300", "T301", "T302", "T303"], dialog.FindAll(".visit-entry .visit-head .mono").Select(n => n.TextContent)));
        Assert.Equal(4, dialog.FindAll(".visit-new .visit-head .mono").Count);

        await FireAsync(status, ".visit-status .icon-btn", b => b.ClickAsync());
        await status.WaitForAssertionAsync(() => Assert.Empty(status.FindAll(".visit-status")));
    }

    /// <summary>Review 3.86.0, A16: with the setting off the dialog promised to record what changes.</summary>
    [Fact]
    public async Task With_the_setting_off_the_dialog_says_that_nothing_is_recorded_and_leads_there()
    {
        await App.Settings.UpdateAsync(s => s with { SinceLastVisit = false }, Ct);
        Services.AddSingleton(new SinceLastVisitService(new SchemaStateStore(_folder.Combine("schema"), App.Settings), new SchemaHistoryStore(_folder.Combine("history")),
            new SchemaCompareLoader(App.Connections, Substitute.For<IDatabaseConnector>()), new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")),
            NullLogger<SinceLastVisitService>.Instance, App.Time));
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));

        var dialog = Render<SchemaHistoryDialog>(p => p.Add(d => d.ConnectionId, scope.Id)
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell));

        await dialog.WaitForAssertionAsync(() => Assert.Contains("zeichnet nichts auf", dialog.Find(".visit-off").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain(FerretSharp.UI.Resources.ShellText.History_Empty, dialog.Markup, StringComparison.Ordinal);
        await FireAsync(dialog, ".visit-off .link-btn", b => b.ClickAsync());
        Assert.Equal((ShellPage.Settings, (Guid?)null), (App.Shell.Page, App.Shell.SchemaHistoryOf));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }


    private SchemaHistoryStore HistoryStore => field ??= new SchemaHistoryStore(_folder.Combine("history"));

    /// <summary>The service over a schema whose tables are <see cref="_tables"/>.</summary>
    private async Task<(SinceLastVisitService Visits, ConnectionScope Scope)> VisitsAsync()
    {
        var profile = TestApp.Profile("ERP Test");
        var store = Substitute.For<IConnectionStore>();
        store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([profile]));
        var secrets = new InMemorySecretStore();
        secrets.SetPassword(profile.Id, "pw");
        var connections = new ConnectionManager(store, secrets);
        await connections.LoadAsync(Ct);
        var reader = Substitute.For<ISchemaReader>();
        reader.ReadSnapshotAsync(Arg.Any<string>(), Arg.Any<IProgress<string>?>(), Arg.Any<CancellationToken>()).Returns(call => new SchemaSnapshot(call.Arg<string>(), DateTimeOffset.Now,
            [.. Enumerable.Range(1, _tables).Select(i => new ObjectSnapshot($"T{i:000}", TableKind.Table, [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], [], []))]));
        var connection = FakeDatabase.Connection(reader);
        var connector = Substitute.For<IDatabaseConnector>();
        connector.OpenAsync(profile, Arg.Any<string>(), SchemaCompareLoader.SessionAction, Arg.Any<CancellationToken>()).Returns(connection);
        var visits = new SinceLastVisitService(new SchemaStateStore(_folder.Combine("schema"), App.Settings), HistoryStore, new SchemaCompareLoader(connections, connector),
            new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")), NullLogger<SinceLastVisitService>.Instance, App.Time);
        Services.AddSingleton(visits);
        return (visits, await App.OpenAsync(profile));
    }

    /// <summary>A check that finds <paramref name="tables"/> tables.</summary>
    private async Task FindAsync(SinceLastVisitService visits, ConnectionScope scope, int tables)
    {
        _tables = tables;
        App.Stamps = [new ObjectStamp("T", "TABLE", "VALID", new DateTime(2026, 1, 1).AddMinutes(tables))];
        App.Time.Advance(SinceLastVisitService.BetweenReads);
        await visits.CheckAgainAsync(scope, scope.Active.Schema!, Ct);
    }

    private IRenderedComponent<SinceLastVisitStatus> Status(ConnectionScope scope) => Render<SinceLastVisitStatus>(p => p.AddCascadingValue(scope.Active).AddCascadingValue(App.Shell));

    private IRenderedComponent<SchemaHistoryDialog> Dialog(ConnectionScope scope) => Render<SchemaHistoryDialog>(p => p.Add(d => d.ConnectionId, scope.Id)
        .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell));

    private static SchemaHistoryEntry Entry(ConnectionScope scope, int minute, VisitObjectRow[] objects, params VisitUnitRow[] units) => new(scope.Active.Schema!.Owner, SchemaStateStore.SourceOf(scope.Profile!),
        new DateTimeOffset(2026, 12, 1, 8, minute, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 8, minute + 1, 0, TimeSpan.Zero), objects, units);

    private static VisitObjectRow Kunden(VisitChange change) => new(TestApp.Kunden.Name, CompareKind.Table, change, [], TestApp.Kunden.Ref);

    /// <summary>Deep review 3.86.0 schema-objects, part C: put away is what the chip showed; a check that found more at that moment leaves the rest as new.</summary>
    [Fact]
    public async Task Putting_the_chip_away_leaves_what_it_did_not_show_yet()
    {
        var (visits, scope) = await VisitsAsync();
        App.Stamps = [new ObjectStamp("T", "TABLE", "VALID", new DateTime(2026, 1, 1))];
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        await FindAsync(visits, scope, 2);
        var status = Status(scope);

        // On the dispatcher all the time: the chip cannot render what the check finds before the click.
        await status.InvokeAsync(() =>
        {
            var button = status.Find(".visit-status .icon-btn");
            Task.Run(() => FindAsync(visits, scope, 3), Ct).Wait(Wait.Limit, Ct);
            return button.ClickAsync();
        });

        Assert.Equal(["T003"], visits.ReportOf(scope.Id, scope.Active.Schema)!.Changes.Objects.Select(o => o.Name));
        Assert.False(visits.ReportOf(scope.Id, scope.Active.Schema)!.Seen);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: the setting switched off takes the chip away; put away, the changes are in the history, not on top as new.</summary>
    [Fact]
    public async Task Put_away_or_switched_off_nothing_is_shown_as_new()
    {
        var (visits, scope) = await VisitsAsync();
        App.Stamps = [new ObjectStamp("T", "TABLE", "VALID", new DateTime(2026, 1, 1))];
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        await FindAsync(visits, scope, 2);
        var status = Status(scope);
        Assert.Single(status.FindAll(".visit-status"));
        await App.Settings.UpdateAsync(s => s with { SinceLastVisit = false }, Ct);
        status.Render();
        Assert.Empty(status.FindAll(".visit-status"));

        await App.Settings.UpdateAsync(s => s with { SinceLastVisit = true }, Ct);
        await visits.DismissAsync(scope.Id);
        var dialog = Dialog(scope);

        await dialog.WaitForAssertionAsync(() => Assert.Equal(["T002"], dialog.FindAll(".visit-entry .visit-head .mono").Select(n => n.TextContent)));
        Assert.Empty(dialog.FindAll(".visit-new"));
    }

    /// <summary>
    /// Deep review 3.86.0 schema-objects, part C: a name leads only to what is there: not to a removed table or unit whose name the explorer still lists, nor into this database from
    /// an entry of another one.
    /// </summary>
    [Fact]
    public async Task Only_what_is_there_in_this_database_can_be_opened()
    {
        var (_, scope) = await VisitsAsync();
        VisitUnitRow Unit(PlSqlChangeKind change) => new(TestApp.Rechnung.Ref, change);
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 0, [Kunden(VisitChange.Changed)], Unit(PlSqlChangeKind.NowInvalid)) with { Source = "APP_USER@elsewhere" }, Ct);
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 1, [Kunden(VisitChange.Removed)], Unit(PlSqlChangeKind.Removed)), Ct);
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 2, [Kunden(VisitChange.Changed) with { Own = true }], Unit(PlSqlChangeKind.NowInvalid)), Ct);

        var dialog = Dialog(scope);

        await dialog.WaitForAssertionAsync(() => Assert.Equal([2, 0, 0], dialog.FindAll(".visit-entry").Select(e => e.QuerySelectorAll("button.link-btn").Length)));
        Assert.Equal([1, 0, 0], dialog.FindAll(".visit-entry").Select(e => e.QuerySelectorAll(".visit-own").Length)); // made here
        await FireAsync(dialog, ".visit-entry .link-btn", b => b.ClickAsync());
        Assert.Equal(TestApp.Kunden.Ref, Assert.Single(App.WorkspaceOf(scope).TableTabs).Table.Ref);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: thirty entries at a time, the rest with "Older".</summary>
    [Fact]
    public async Task Older_entries_come_on_demand()
    {
        var (_, scope) = await VisitsAsync();
        for (var i = 0; i < 31; i++)
        {
            await HistoryStore.TryAddAsync(scope.Id, Entry(scope, i, [Kunden(VisitChange.Changed)]), Ct);
        }

        var dialog = Dialog(scope);
        await dialog.WaitForAssertionAsync(() => Assert.Equal(30, dialog.FindAll(".visit-entry").Count));

        await FireAsync(dialog, ".dialog-body > .btn.ghost", b => b.ClickAsync());

        Assert.Equal(31, dialog.FindAll(".visit-entry").Count);
        Assert.Empty(dialog.FindAll(".dialog-body > .btn.ghost"));
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: a file that cannot be read is said to be so, not shown as an empty history.</summary>
    [Fact]
    public async Task A_history_that_cannot_be_read_is_not_an_empty_one()
    {
        var (_, scope) = await VisitsAsync();
        Directory.CreateDirectory(_folder.Combine("history"));
        await File.WriteAllTextAsync(Path.Combine(_folder.Combine("history"), scope.Id.ToString("D") + ".json"), """{ "version": 99, "entries": [] }""", Ct);

        var dialog = Dialog(scope);

        await dialog.WaitForAssertionAsync(() => Assert.Contains(FerretSharp.UI.Resources.ShellText.History_NotReadable, dialog.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(FerretSharp.UI.Resources.ShellText.History_Empty, dialog.Markup, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.86.0 schema-objects, part C: open, the dialog follows the checks; closed, it no longer listens (it held the connection's schema).</summary>
    [Fact]
    public async Task The_open_dialog_follows_a_check_and_a_closed_one_lets_go()
    {
        var (visits, scope) = await VisitsAsync();
        App.Stamps = [new ObjectStamp("T", "TABLE", "VALID", new DateTime(2026, 1, 1))];
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        var dialog = Dialog(scope);
        await dialog.WaitForAssertionAsync(() => Assert.Contains(FerretSharp.UI.Resources.ShellText.History_Empty, dialog.Markup, StringComparison.Ordinal));

        await FindAsync(visits, scope, 2);
        await dialog.WaitForAssertionAsync(() => Assert.Equal(["T002"], dialog.FindAll(".visit-entry .visit-head .mono").Select(n => n.TextContent)));

        await DisposeComponentsAsync();
        Assert.Null(typeof(SinceLastVisitService).GetField(nameof(SinceLastVisitService.Changed), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(visits));
    }

    private static VisitObjectRow Table(string name, int lines, int more = 0) => new(name, CompareKind.Table, VisitChange.Changed,
        [.. Enumerable.Range(0, lines).Select(i => new VisitChangeLine(CompareKind.Column, $"C{i}", VisitChange.Added, null, "NUMBER(10)"))], new TableRef("APP_USER", name)) { MoreLines = more };

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A1, A6, A16: an entry of a login that sees only a part says that "removed" may be a right; lines left out are counted, and a search says
    /// that it cannot find them.
    /// </summary>
    [Fact]
    public async Task An_entry_says_what_it_does_not_know()
    {
        var (_, scope) = await VisitsAsync();
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 0, [Kunden(VisitChange.Removed)]) with { Partial = true }, Ct);
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 1, [Kunden(VisitChange.Changed)]) with { Partial = true }, Ct); // nothing came or went
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 2, [Table("VIELE", SchemaHistoryEntry.MaxLines, more: 7)]), Ct);
        var dialog = Dialog(scope);

        await dialog.WaitForAssertionAsync(() => Assert.Equal([false, false, true],
            dialog.FindAll(".visit-entry").Select(e => e.TextContent.Contains("ihm ein Recht fehlt", StringComparison.Ordinal))));
        Assert.Contains("7 weitere", dialog.Find(".visit-entry").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(FerretSharp.UI.Resources.ShellText.History_SearchIncomplete, dialog.Markup, StringComparison.Ordinal);

        await FireAsync(dialog, ".visit-tools input", i => i.InputAsync("gibt_es_nicht"));
        await dialog.WaitForAssertionAsync(() => Assert.Contains(FerretSharp.UI.Resources.ShellText.History_SearchIncomplete, dialog.Markup, StringComparison.Ordinal));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A6: a page ends with the rows drawn, not only with the number of entries.</summary>
    [Fact]
    public async Task A_page_of_long_entries_is_shorter()
    {
        var (_, scope) = await VisitsAsync();
        for (var i = 0; i < 4; i++)
        {
            await HistoryStore.TryAddAsync(scope.Id, Entry(scope, i, [.. Enumerable.Range(0, 20).Select(t => Table($"T{i}_{t}", SchemaHistoryEntry.MaxLines))]), Ct);
        }

        var dialog = Dialog(scope);
        await dialog.WaitForAssertionAsync(() => Assert.Single(dialog.FindAll(".visit-entry"))); // 1,020 rows each, 2,000 a page
        await FireAsync(dialog, ".dialog-body > .btn.ghost", b => b.ClickAsync());

        Assert.Equal(2, dialog.FindAll(".visit-entry").Count);
        Assert.Single(dialog.FindAll(".dialog-body > .btn.ghost"));
    }

    /// <summary>Deep review 3.86.0 schema-objects, A20: opened, the dialog read the file twice, and once more with each look at any report. Now once, and again for a new entry.</summary>
    [Fact]
    public async Task The_dialog_reads_the_history_again_only_for_a_new_entry()
    {
        var (visits, scope) = await VisitsAsync();
        App.Stamps = [new ObjectStamp("T", "TABLE", "VALID", new DateTime(2026, 1, 1))];
        await visits.CheckAsync(scope, scope.Active.Schema!, Ct);
        await FindAsync(visits, scope, 2);
        var dialog = Dialog(scope); // marks the report as looked at: a change that is no entry
        await FireAsync(dialog, ".visit-tools input", i => i.InputAsync("t002"));
        await dialog.WaitForAssertionAsync(() => Assert.Single(dialog.FindAll(".visit-entry"))); // the file is read; the changes above are there before
        await HistoryStore.TryAddAsync(scope.Id, Entry(scope, 0, [Kunden(VisitChange.Changed)]), Ct); // in the file only: seen if it is read again

        await visits.DismissAsync(scope.Id);
        await Task.Delay(100, Ct); // a read would be on its way
        await FireAsync(dialog, ".visit-tools input", i => i.InputAsync("kunden"));
        Assert.DoesNotContain("KUNDEN", dialog.Markup, StringComparison.Ordinal);

        await FindAsync(visits, scope, 3);
        await dialog.WaitForAssertionAsync(() => Assert.Contains("KUNDEN", dialog.Markup, StringComparison.Ordinal));
    }
}
