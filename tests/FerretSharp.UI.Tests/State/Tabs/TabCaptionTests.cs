using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// R5b (review 3.31.0, B12): one name for a tab – in the tab bar, the dialogs and the change overview, which named PL/SQL tabs
/// with nothing. Review 3.76.0 structure, A9/B21: every kind of tab, not five of nine, and every kind that is saved comes back
/// as itself – a new kind that the list below or the restore forgets fails here.
/// </summary>
public sealed class TabCaptionTests : IAsyncDisposable
{
    private static readonly Guid Workspace = Guid.NewGuid();

    private readonly TestApp _app = new();

    /// <summary>One tab of every kind with its name.</summary>
    private static IEnumerable<(WorkspaceTab Tab, string Caption)> Kinds()
    {
        yield return (new TableTab(Workspace, TestApp.Kunden), "KUNDEN");
        yield return (new PlSqlTab(Workspace, TestApp.Rechnung), "PKG_RECHNUNG");
        yield return (new SqlTab(Workspace, "SQL 1"), "SQL 1");
        yield return (new LinqTab(Workspace, "Kunden suchen"), "Kunden suchen");
        yield return (new NewTableTab(Workspace, "APP_USER"), "Neue Tabelle");
        yield return (new NewTableTab(Workspace, "APP_USER") { Name = "RECHNUNG" }, "RECHNUNG");
        yield return (new RecordTab(Workspace, TestApp.Kunden, new RecordDiagramState(TestApp.Kunden.Ref, false, [["4711"]], null)), "KUNDEN 4711");
        yield return (new SynonymListTab(Workspace), SchemaViewText.SynonymList_Title);
        yield return (new GrantListTab(Workspace), SchemaViewText.GrantList_Title);
        yield return (new DataDiffTab(Workspace), ShellText.DataDiff_Title);
    }

    [Fact]
    public void Every_kind_of_tab_has_its_name()
    {
        Assert.All(Kinds(), kind => Assert.Equal(kind.Caption, kind.Tab.Caption));

        var kinds = typeof(WorkspaceTab).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(WorkspaceTab)) && !t.IsAbstract);
        Assert.Equal(kinds.OrderBy(t => t.Name), Kinds().Select(k => k.Tab.GetType()).Distinct().OrderBy(t => t.Name));
    }

    [Fact]
    public async Task Every_kind_of_tab_that_is_saved_comes_back_as_itself()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var schema = scope.Active.Schema!;

        foreach (var (tab, caption) in Kinds().Where(k => k.Tab.IsSaved))
        {
            var restored = ShellState.RestoreTab(Workspace, tab.Save([tab]), schema);

            Assert.IsType(tab.GetType(), restored);
            Assert.Equal(caption, restored.Caption);
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
