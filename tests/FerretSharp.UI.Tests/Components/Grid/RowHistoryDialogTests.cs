using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>What the dialog says of a row's versions (WP-124) – above all what it does not know.</summary>
public sealed class RowHistoryDialogTests : ComponentTest
{
    private static ColumnInfo Col(string name, string type) => new(name, type, 50, false, null, null, true, false, null, 1);

    private static readonly TableDetails Kunden = new(TestApp.Kunden, [Col("ID", "NUMBER"), Col("NAME", "VARCHAR2"), Col("ORT", "VARCHAR2"), Col("ALT", "LONG"), Col("TEXT", "CLOB")], ["ID"], [], false);
    private static readonly RowKey.PrimaryKey Key = new([7m]);

    private static RowVersion Version(RowVersionKind kind, long? scn, string name) =>
        new(kind, scn, scn is null ? null : DateTimeOffset.Now, new RowData(Key, [7m, name, "Ulm", null, null]));

    private async Task<IRenderedComponent<RowHistoryDialog>> RenderAsync(Func<CancellationToken, Task<RowVersionsRead>> read, bool prod = false)
    {
        App.ReadRowVersions = (_, _, token) => read(token);
        var scope = await App.OpenAsync(prod ? TestApp.Profile("Prod", ConnectionKind.Prod) : TestApp.Profile("Test"));
        return Render<RowHistoryDialog>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Presentations).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(d => d.WorkspaceId, scope.Workspaces.Active!.Id).Add(d => d.Table, Kunden).Add(d => d.Key, Key));
    }

    private static Func<CancellationToken, Task<RowVersionsRead>> Versions(params RowVersion[] versions) => _ => Task.FromResult(new RowVersionsRead(versions, false));

    [Fact]
    public async Task The_newest_version_is_on_top_with_the_changed_column_alone_and_its_value_before()
    {
        var dialog = await RenderAsync(Versions(Version(RowVersionKind.Existing, null, "alt"), Version(RowVersionKind.Deleted, 9, "neu"), Version(RowVersionKind.Changed, 8, "neu")));

        await dialog.WaitForAssertionAsync(() => Assert.Equal([GridText.RowHistory_Deleted, GridText.RowHistory_Changed, GridText.RowHistory_Existing],
            dialog.FindAll("tbody .change-kind").Select(e => e.TextContent)));
        Assert.Equal("ID 7", dialog.Find(".row-history-key").TextContent);
        Assert.Equal([GridText.RowHistory_Version, "NAME"], dialog.FindAll("th").Select(e => e.TextContent));
        Assert.Equal(TextFormat.Format(GridText.RowHistory_BeforeValue, "alt"), dialog.Find("td.cell-changed").GetAttribute("title"));
        Assert.Equal([TextFormat.Format(GridText.RowHistory_NotCompared, "ALT"), TextFormat.Format(GridText.RowHistory_PartlyCompared, "TEXT")],
            dialog.FindAll(".diff-notice:not(.row-history-since)").Select(e => e.TextContent));

        await FireAsync(dialog, "input[type=checkbox]", e => e.ChangeAsync(false));
        Assert.Equal([GridText.RowHistory_Version, "ID", "NAME", "ORT", "ALT", "TEXT"], dialog.FindAll("th").Select(e => e.TextContent));
    }

    /// <summary>Review of WP-124, 6: "changed" stood there without a marked cell and without a word.</summary>
    [Fact]
    public async Task A_row_that_took_the_key_is_named_so_with_the_reason()
    {
        var dialog = await RenderAsync(Versions(Version(RowVersionKind.Changed, 8, "neu")));

        await dialog.WaitForAssertionAsync(() => Assert.Equal(GridText.RowHistory_KeyChanged, dialog.Find("tbody .change-kind").TextContent));
        Assert.StartsWith(GridText.RowHistory_KeyChangedTitle, dialog.Find("tbody td.diff-status").GetAttribute("title"), StringComparison.Ordinal);
    }

    /// <summary>Nothing happened: said for the period read, with the row as it is – never "not changed" without a time.</summary>
    [Fact]
    public async Task An_unchanged_row_is_shown_with_the_time_since_when()
    {
        var dialog = await RenderAsync(Versions(Version(RowVersionKind.Existing, null, "alt")));

        var since = TimeText.Exact(App.Time.GetUtcNow() - RowHistory.Longest);
        await dialog.WaitForAssertionAsync(() => Assert.Equal(TextFormat.Format(GridText.RowHistory_Unchanged, since), dialog.Find(".row-history-none").TextContent));
        Assert.Equal(6, dialog.FindAll("th").Count); // all columns, and no switch that would change nothing
        Assert.Empty(dialog.FindAll("input[type=checkbox]"));
    }

    [Fact]
    public async Task A_refusal_of_the_database_is_explained_and_its_details_hide_the_values_on_prod()
    {
        var dialog = await RenderAsync(_ => Task.FromException<RowVersionsRead>(new DatabaseException("missing privilege", "ORA-41900")), prod: true);

        await dialog.WaitForAssertionAsync(() => Assert.Contains("GRANT FLASHBACK", dialog.Find(".diff-error p").TextContent, StringComparison.Ordinal));
        await FireAsync(dialog, ".diff-error .link-btn", e => e.ClickAsync());
        Assert.True(App.Shell.ErrorMasked);
    }

    [Fact]
    public async Task Reading_can_be_cancelled_and_started_again()
    {
        // Cancelled only once the read is under way: before, the second one would be the first here and wait without end.
        var underWay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = await RenderAsync(async token =>
        {
            if (underWay.TrySetResult())
            {
                await Task.Delay(Timeout.Infinite, token);
            }

            return new([], false);
        });
        await underWay.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await dialog.WaitForElementAsync(".spinner");

        await FireAsync(dialog, "footer .btn", e => e.ClickAsync());
        await dialog.WaitForAssertionAsync(() => Assert.Equal(GridText.RowHistory_Cancelled, dialog.Find(".diff-error p").TextContent));

        await FireAsync(dialog, "footer .btn", e => e.ClickAsync());
        await dialog.WaitForAssertionAsync(() => Assert.Contains("keine committete Zeile", dialog.Find(".row-history-none").TextContent, StringComparison.Ordinal));
    }
}
