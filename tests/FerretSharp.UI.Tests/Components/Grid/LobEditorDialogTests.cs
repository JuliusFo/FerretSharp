using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;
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
            .Add(d => d.Request, new FerretGrid.LobRequest(-1, null, added, 0)).Add(d => d.Details, details).Add(d => d.Tab, tab).Add(d => d.CanEdit, true));
        Assert.False(App.Shell.HasTypedValues(tab));

        await dialog.Find(".lob-null .link-btn").ClickAsync(new()); // a text for the NULL value

        Assert.True(App.Shell.HasTypedValues(tab));
        Assert.Contains("NOTIZ", App.Shell.PrepareWrite(tab.WorkspaceId), StringComparison.Ordinal); // a write, a move
        Assert.False(App.Lifecycle.CanExit);
        dialog.Instance.Dispose();
        Assert.True(App.Lifecycle.CanExit);
    }
}
