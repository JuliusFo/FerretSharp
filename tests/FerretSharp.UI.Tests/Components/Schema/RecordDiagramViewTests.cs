using System.Globalization;
using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>The tab of a record diagram (deep review 3.84.0 relations): which session it reads on, what it says about what it could not read.</summary>
public sealed class RecordDiagramViewTests : ComponentTest
{
    private static readonly TableSummary Auftrag = new("APP_USER", "AUFTRAG", TableKind.Table);

    private static readonly TableDetails AuftragDetails = new(Auftrag,
        [new("ID", "NUMBER", null, false, 10, 0, false, false, null, 1), new("KUNDE_ID", "NUMBER", null, false, 10, 0, true, false, null, 2)], ["ID"], [], false);

    private readonly TestFolder _folder = new();

    public RecordDiagramViewTests()
    {
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
        App.Tables = [TestApp.Kunden, Auftrag];
        App.OtherDetails["AUFTRAG"] = AuftragDetails;
        App.ForeignKeys = [new("FK_AUFTRAG_KUNDE", Auftrag.Ref, ["KUNDE_ID"], TestApp.Kunden.Ref, ["ID"], FkSource.Declared)];
        App.ByKeys = (_, table, _) => table.Table.Name == "AUFTRAG"
            ? [new RowData(new RowKey.PrimaryKey([1m]), [1m, 7m])]
            : throw new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942");
    }

    private async Task<(IRenderedComponent<TabHost> View, RecordTab Tab, ConnectionScope Scope)> OpenAsync(params string[] keys)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenRecords(Auftrag, AuftragDetails, [.. keys.Select(k => decimal.Parse(k, CultureInfo.InvariantCulture)).Select(k => new RowData(new RowKey.PrimaryKey([k]), [k, 7m]))])!;
        var view = Render<TabHost>(p => p.Add(h => h.Scope, scope).Add(h => h.Shell, App.Shell).Add(h => h.Lifecycle, App.Lifecycle).Add(h => h.Tab, tab));
        return (view, tab, scope);
    }

    [Fact]
    public async Task A_table_that_cannot_be_read_and_a_missing_start_row_are_said_above_the_diagram()
    {
        var (view, _, _) = await OpenAsync("1", "2");

        view.WaitForAssertion(() => Assert.Equal(2, view.FindAll(".records-problems li").Count));

        Assert.Single(view.FindAll(".relations-node.record"));
        Assert.Contains("ORA-00942", view.Find(".records-problems").TextContent, StringComparison.Ordinal);
        Assert.Contains("1 der Zeilen", view.Find(".records-problems").TextContent, StringComparison.Ordinal);
    }

    /// <summary>A7: after "Disconnect session" a click on "+" read on the closed one – for good.</summary>
    [Fact]
    public async Task Expanding_after_the_session_was_disconnected_reads_on_the_new_one()
    {
        App.ByKeys = (_, table, _) => table.Table.Name == "AUFTRAG" ? [new RowData(new RowKey.PrimaryKey([1m]), [1m, 7m])] : [new RowData(new RowKey.PrimaryKey([7m]), [7m])];
        var (view, tab, scope) = await OpenAsync("1");
        view.WaitForAssertion(() => Assert.Equal(2, view.FindAll(".relations-node.record").Count));
        await view.InvokeAsync(() => App.Lifecycle.ResetSessionAsync(tab.WorkspaceId));

        await FireAsync(view, ".relations-handle.right", b => b.ClickAsync());

        var now = await scope.Workspaces.GetDataAsync(tab.WorkspaceId, Ct);
        await view.WaitForAssertionAsync(() => Assert.Contains(now.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(IDataAccess.ReadByKeysAsync)));
    }

    /// <summary>A8: in a locked workspace F5 read in the snapshot of then.</summary>
    [Fact]
    public async Task Loading_again_begins_a_new_snapshot()
    {
        var (view, tab, scope) = await OpenAsync("1");
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".relations-node.record")));
        var first = await scope.Workspaces.GetDataAsync(tab.WorkspaceId, Ct);
        await first.Received(1).RefreshSnapshotAsync(Arg.Any<CancellationToken>());

        await view.InvokeAsync(() => App.Shell.RequestTabCommand(tab, TabCommand.Refresh));

        view.WaitForAssertion(() => Assert.Equal(2, first.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDataAccess.RefreshSnapshotAsync))));
    }

    /// <summary>A12: the C# model right after connecting came while the diagram read, and its relationships were missing until F5.</summary>
    [Fact]
    public async Task Relationships_that_come_while_it_reads_are_followed_afterwards()
    {
        var hold = new TaskCompletionSource();
        var asked = 0;
        App.OnDetails = () => ++asked == 1 ? Task.CompletedTask : hold.Task; // the start table, then the referenced one: the relationships are taken
        var (view, tab, scope) = await OpenAsync("1");
        view.WaitForAssertion(() => Assert.Equal(2, asked));
        await view.InvokeAsync(() =>
        {
            scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [new("Auftrag.Zweiter", Auftrag.Ref, ["ID"], TestApp.Kunden.Ref, ["ID"], FkSource.ClrModel)]);
        });

        hold.SetResult();

        view.WaitForAssertion(() => Assert.Contains(tab.Diagram.Diagram!.Problems, p => p.Relation.Name == "Auftrag.Zweiter"));
    }

    /// <summary>N2: cancelled while the C# model came, it began again with the next notice.</summary>
    [Fact]
    public async Task A_cancelled_load_does_not_begin_again_by_itself()
    {
        var asked = 0;
        App.OnDetails = () => Interlocked.Increment(ref asked) == 1 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, Ct);
        var (view, _, scope) = await OpenAsync("1");
        await Wait.UntilAsync(() => Volatile.Read(ref asked) == 2, "it reads the referenced table");
        await view.InvokeAsync(() =>
            scope.Active.Schema!.SetForeignKeys(FkSource.ClrModel, [new("Auftrag.Zweiter", Auftrag.Ref, ["ID"], TestApp.Kunden.Ref, ["ID"], FkSource.ClrModel)]));

        await FireAsync(view, ".records-loading button", b => b.ClickAsync());
        await view.WaitForAssertionAsync(() => Assert.Empty(view.FindAll(".records-loading")));
        await view.InvokeAsync(() => App.Shell.Notify("etwas anderes"));

        Assert.Empty(view.FindAll(".records-loading"));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        _folder.Dispose();
    }
}
