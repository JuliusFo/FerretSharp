using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>The dialog of "Copy to another connection" (deep review 3.83.0 copy-export-restore, C12): reading, writing and the ways out of both.</summary>
public sealed class SubgraphCopyDialogTests : ComponentTest
{
    private static readonly RowKey Key = new RowKey.PrimaryKey([1m]);

    private ConnectionScope _source = null!;
    private ConnectionScope _target = null!;
    private bool _closed;

    private RowData Row(object? name) => new(Key, [.. App.KundenDetails.Columns.Select((_, i) => i == 0 ? 1m : name)]);

    /// <param name="existing">The target has the row already, with other values.</param>
    private async Task<IRenderedComponent<SubgraphCopyDialog>> RenderAsync(bool existing = false, bool fromProd = false)
    {
        var name = new ColumnInfo("NAME", "VARCHAR2", 50, false, null, null, true, false, null, 2);
        App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0], name], PrimaryKey = [App.KundenDetails.Columns[0].Name] };
        _source = await App.OpenAsync(fromProd ? TestApp.Profile("Quelle", ConnectionKind.Prod) : TestApp.Profile("Quelle"));
        _target = await App.OpenAsync(TestApp.Profile("Ziel"));
        var reads = 0;
        App.ByKeys = (_, _, _) => reads++ % 2 == 0 ? [Row("neu")] : existing ? [Row("alt")] : [];
        var draft = CopyTargets.Draft(App.Hub, _source.Active, App.Settings.Current, _source.Workspaces, _source.Workspaces.Active!.Id, App.KundenDetails, [Key], pending: 1)!;
        return Render<SubgraphCopyDialog>(p => p
            .AddCascadingValue(_source.Active).AddCascadingValue(_source.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .AddCascadingValue(App.Window)
            .Add(d => d.Draft, draft).Add(d => d.OnClose, () => _closed = true));
    }

    private static Task ClickAsync(IRenderedComponent<SubgraphCopyDialog> dialog, string within, string text) =>
        dialog.InvokeAsync(() => dialog.FindAll(within + " button").Single(b => b.TextContent.Trim() == text).ClickAsync());

    private static async Task ReadAsync(IRenderedComponent<SubgraphCopyDialog> dialog)
    {
        await ClickAsync(dialog, "footer", CopyViewText.Read);
        await dialog.WaitForAssertionAsync(() => Assert.Equal(CopyStage.Planned, dialog.Instance.Draft.Stage));
    }

    [Fact]
    public async Task What_the_target_has_with_other_values_and_what_is_not_written_yet_is_said()
    {
        var dialog = await RenderAsync(existing: true);
        Assert.Contains(TextFormat.Plural(1, CopyViewText.PendingRowsOne, CopyViewText.PendingRowsOther), dialog.Markup, StringComparison.Ordinal);

        await ReadAsync(dialog);

        Assert.Contains(TextFormat.Format(CopyViewText.ExistingDiffer, 1, 1), dialog.Find("td.warn-text").TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// A27: "Cancel" in the footer, × and Esc closed the dialog, the rows went in all the same and the only cancel was gone. Now they
    /// cancel, the dialog stays until the write has ended; a second click on "Copy" starts nothing.
    /// </summary>
    [Fact]
    public async Task Cancel_ends_a_copy_that_waits_and_the_dialog_stays()
    {
        var dialog = await RenderAsync();
        await ReadAsync(dialog);
        var editor = (FakeDataEditor)await _target.Workspaces.GetEditorAsync(_target.Workspaces.Active!.Id, Ct);
        var waits = 0;
        editor.HoldCopy = async ct =>
        {
            Interlocked.Increment(ref waits);
            await Task.Delay(Timeout.Infinite, ct);
        };

        var copying = ClickAsync(dialog, "footer", CopyViewText.Copy);
        await Wait.UntilAsync(() => Volatile.Read(ref waits) == 1, "the copy waiting for a key");
        Assert.True(dialog.FindAll("footer button").Single(b => b.TextContent.Trim() == CopyViewText.Copy).HasAttribute("disabled"));
        await ClickAsync(dialog, "footer", CommonText.Cancel);
        await copying.WaitAsync(Wait.Limit, Ct);

        Assert.False(_closed);
        Assert.Equal(1, waits);
        Assert.Empty(editor.Copies);
        await ClickAsync(dialog, "footer", CommonText.Cancel);
        Assert.True(_closed);
    }

    /// <summary>The copy reads the target's grids anew: it waits for a value typed in a tab's own window there.</summary>
    [Fact]
    public async Task A_copy_waits_for_a_value_typed_in_a_window_of_the_target()
    {
        var dialog = await RenderAsync();
        await ReadAsync(dialog);
        var typing = true;
        App.Shell.ShowInOwnWindow(App.AddPendingWork(_target))!.Typing = () => Task.FromResult(typing);

        await ClickAsync(dialog, "footer", CopyViewText.Copy);
        Assert.False(_closed);
        Assert.Empty(_target.Workspaces.ActionsOf(_target.Workspaces.Active!.Id));

        typing = false;
        await ClickAsync(dialog, "footer", CopyViewText.Copy);
        Assert.True(_closed);
    }

    [Fact]
    public async Task A_written_copy_says_so_and_closes()
    {
        var dialog = await RenderAsync();
        await ReadAsync(dialog);

        await ClickAsync(dialog, "footer", CopyViewText.Copy);

        Assert.True(_closed);
        Assert.Single(_target.Workspaces.ActionsOf(_target.Workspaces.Active!.Id));
        Assert.Equal(_target.Id, App.Shell.Work.Notices.Entries[0].Connection?.Id);
    }

    /// <summary>
    /// A29: over a silent VPN "Cancel" did nothing for the user to see, and cancelled between the two steps the dialog stayed at
    /// "Reading". Reading shows the step's own session, and ends in the choice; gone with its tab, it stops.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_can_be_cancelled_and_leaves_the_choice_open(bool dispose)
    {
        var dialog = await RenderAsync();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        App.ByKeys = (_, _, _) =>
        {
            entered.TrySetResult();
            release.Wait(Wait.Limit);
            return [Row("neu")];
        };

        var reading = ClickAsync(dialog, "footer", CopyViewText.Read);
        await entered.Task.WaitAsync(Wait.Limit, Ct);
        await dialog.WaitForAssertionAsync(() => dialog.Find(".run-progress"));
        if (dispose)
        {
            await dialog.InvokeAsync(dialog.Instance.Dispose);
        }
        else
        {
            await ClickAsync(dialog, ".run-progress", CommonText.Cancel);
        }

        release.Set();
        await reading.WaitAsync(Wait.Limit, Ct);

        Assert.Equal(CopyStage.Choosing, dialog.Instance.Draft.Stage);
        Assert.Null(dialog.Instance.Draft.Plan);
    }

    /// <summary>A14, C11: the check in the target carries keys of Prod; the target masks nothing.</summary>
    [Fact]
    public async Task A_check_that_fails_in_the_target_shows_nothing_of_prod()
    {
        var dialog = await RenderAsync(fromProd: true);
        var reads = 0;
        App.ByKeys = (_, _, _) => reads++ == 0 ? [Row("neu")] : throw new DatabaseException("lost", "ORA-03113")
        {
            Statement = new QuerySpec("SELECT :k0 FROM dual", [new QueryParameter("k0", "geheim", OracleTypeHint.Varchar2)]),
        };

        await ClickAsync(dialog, "footer", CopyViewText.Read);
        await dialog.WaitForAssertionAsync(() => Assert.NotNull(App.Shell.ErrorDetails));

        Assert.True(App.Shell.ErrorMasked);
        Assert.NotNull(_target.Active.Lost); // its own banner, not the source's
        Assert.Null(_source.Active.Lost);
    }
}
