using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// Review 3.83.0 windows, A7: only the dialog knew of a changed LOB. Closing the window or tab window, disconnecting and quitting
/// dropped a long text without a word, although Escape in the dialog protects it.
/// </summary>
public sealed class LobEditorDialogTests : ComponentTest
{
    public LobEditorDialogTests()
    {
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        Services.AddSingleton(Substitute.For<IFileOpenService>());
    }

    /// <summary>Review 3.83.0, A6: the read went on in the workspace's session after the dialog was closed, and everything waited for it.</summary>
    [Fact]
    public async Task Closing_the_dialog_ends_the_read_of_a_large_value()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.AddPendingWork(scope);
        var details = new TableDetails(TestApp.Kunden, [new ColumnInfo("BILD", "BLOB", null, true, null, null, true, false, null, 1)], [], [], false);
        var token = new TaskCompletionSource<CancellationToken>();
        App.ReadLob = async ct =>
        {
            token.TrySetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return new LobRead(true, null);
        };
        var dialog = Render<LobEditorDialog>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell)
            .Add(d => d.Request, new FerretGrid.LobRequest(new RowData(new RowKey.RowId("AAA"), [new LobValue(null, 50_000_000)]), null, 0))
            .Add(d => d.Details, details).Add(d => d.Tab, tab).Add(d => d.CanEdit, true));
        var read = await token.Task.WaitAsync(Wait.Limit, Ct);

        dialog.Instance.Dispose();

        await Wait.UntilAsync(() => read.IsCancellationRequested, "the read is cancelled");
    }

    [Fact]
    public async Task A_changed_value_counts_like_one_typed_in_the_form_until_the_dialog_closes()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.AddPendingWork(scope);
        var details = new TableDetails(TestApp.Kunden, [new ColumnInfo("NOTIZ", "CLOB", null, false, null, null, true, false, null, 1)], [], [], false);
        var added = new ChangeTracker(details).AddRow();
        tab.Changes!.Clear();
        Assert.True(App.Lifecycle.CanExit);
        var dialog = Render<LobEditorDialog>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell)
            .Add(d => d.Request, new FerretGrid.LobRequest(null, added, 0)).Add(d => d.Details, details).Add(d => d.Tab, tab).Add(d => d.CanEdit, true));
        Assert.False(App.Shell.HasTypedValues(tab));

        await dialog.Find(".lob-null .link-btn").ClickAsync(new()); // a text for the NULL value

        Assert.True(App.Shell.HasTypedValues(tab));
        Assert.Contains("NOTIZ", App.Shell.PrepareWrite(tab.WorkspaceId), StringComparison.Ordinal); // a write, a move
        Assert.False(App.Lifecycle.CanExit);
        dialog.Instance.Dispose();
        Assert.True(App.Lifecycle.CanExit);
    }

    /// <summary>Second code review R24, N2: opened before the rows came back after a write, the LOB is read under the key the row has now.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_lob_is_read_under_the_key_the_row_has_now(bool deleted)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var details = new TableDetails(TestApp.Kunden,
            [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new ColumnInfo("NOTIZ", "CLOB", null, false, null, null, true, false, null, 2)], ["ID"], [], false);
        var tab = new TableTab(App.WorkspaceOf(scope).WorkspaceId, TestApp.Kunden);
        App.WorkspaceOf(scope).Add(tab);
        var tracker = tab.TrackerFor(details, App.Editing.GateOf(tab.WorkspaceId))!;
        var row = new RowData(new RowKey.PrimaryKey([1m]), [1m, new LobValue("alt", 3)]);
        var shown = ChangeTracker.Now;
        if (deleted)
        {
            tracker.Delete(row);
        }
        else
        {
            tracker.SetValue(row, 0, "5");
        }

        var change = Assert.Single(tracker.Changes);
        tracker.MarkFlushed(tracker.PendingOperations(), deleted ? [] : new Dictionary<Guid, RowKey> { [change.Id] = new RowKey.PrimaryKey([5m]) });
        var data = await scope.Workspaces.GetDataAsync(tab.WorkspaceId, Ct);

        var dialog = Render<LobEditorDialog>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell)
            .Add(d => d.Request, new FerretGrid.LobRequest(row, null, 1) { Shown = shown }).Add(d => d.Details, details).Add(d => d.Tab, tab).Add(d => d.CanEdit, true));

        await dialog.WaitForAssertionAsync(() => Assert.Equal(deleted ? [] : [new RowKey.PrimaryKey([5m])],
            data.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(IDataAccess.ReadLobAsync)).Select(call => (RowKey)call.GetArguments()[1]!)));
    }
}
