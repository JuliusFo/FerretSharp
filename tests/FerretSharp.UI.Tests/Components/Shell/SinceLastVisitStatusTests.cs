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
}
