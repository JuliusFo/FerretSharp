using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// WP-92 (ADR 0052): the dock on the right shows one panel at a time for the whole window (decisions of the user); form
/// and inspector show only beside a tab with a grid, the change overview and the help beside any.
/// </summary>
public sealed class DockTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    [Fact]
    public void A_panel_opens_replaces_the_open_one_and_closes_by_its_own_button_only()
    {
        var shell = _app.Shell;
        var changed = new List<DockPanel>();
        shell.DockChanged += changed.Add;

        shell.ToggleDock(DockPanel.Form);
        shell.ShowDock(DockPanel.Changes); // one at a time: the form goes
        shell.CloseDock(DockPanel.Form); // the form's ✕ from a view not re-rendered yet: the changes stay
        shell.ShowDock(DockPanel.Changes); // nothing new: no event, nothing saved
        shell.ToggleDock(DockPanel.Changes);

        Assert.Equal([DockPanel.Form, DockPanel.Changes, DockPanel.None], changed);
        Assert.Equal(DockPanel.None, shell.Dock);
        Assert.False(shell.ChangesOpen);
    }

    /// <summary>The settings of a newer version may name a panel this one does not know: the dock starts closed.</summary>
    [Theory]
    [InlineData(DockPanel.Inspector, DockPanel.Inspector)]
    [InlineData((DockPanel)42, DockPanel.None)]
    public void The_dock_starts_as_it_was_left(DockPanel saved, DockPanel shown)
    {
        _app.Shell.RestoreDock(saved);

        Assert.Equal(shown, _app.Shell.Dock);
    }

    /// <summary>
    /// Decision of the user 2026-12-04 (review of the help on agents): beside a page the help shows only where it was opened
    /// and while the work area is hidden – a help left open in the explorer takes no room from another page or, after a
    /// restart, from the start page. In the work area it shows as before; a link in the help takes it along (second review).
    /// </summary>
    [Theory]
    [InlineData("opened on the settings", false, true)]
    [InlineData("opened on the settings, then the explorer with its tabs", true, false)]
    [InlineData("opened in the explorer, then the connection lost", false, true)]
    [InlineData("opened in the explorer, then the server load", false, false)]
    [InlineData("opened in the explorer, then the settings it never saw", false, false)]
    [InlineData("opened in the explorer, then its own link to the settings", false, true)]
    [InlineData("opened on the settings, closed, opened from the bar in the explorer, then the settings", false, false)]
    [InlineData("restored at the start", false, false)]
    public void The_help_stands_beside_a_page_only_where_it_was_opened(string how, bool workareaShown, bool besidePage)
    {
        var shell = _app.Shell;
        switch (how)
        {
            case "opened on the settings":
                shell.ShowSettings();
                shell.ShowAgentHelp();
                break;
            case "opened on the settings, then the explorer with its tabs":
                shell.ShowSettings();
                shell.ShowAgentHelp();
                shell.ShowExplorer();
                break;
            case "opened in the explorer, then the connection lost":
                shell.ShowExplorer();
                shell.ShowAgentHelp();
                break;
            case "opened in the explorer, then the server load":
                shell.ShowExplorer();
                shell.ShowAgentHelp();
                shell.ShowServerLoad();
                break;
            case "opened in the explorer, then the settings it never saw":
                shell.ShowExplorer();
                shell.ShowPlSqlHelp();
                shell.ShowSettings();
                break;
            case "opened in the explorer, then its own link to the settings":
                shell.ShowExplorer();
                shell.ShowScriptHelp();
                shell.ShowSettingsFromHelp(SettingsPart.Scripts);
                break;
            case "opened on the settings, closed, opened from the bar in the explorer, then the settings":
                shell.ShowSettings();
                shell.ShowAgentHelp();
                shell.CloseDock(DockPanel.Help);
                shell.ShowExplorer();
                shell.ToggleDock(DockPanel.Help);
                shell.ShowSettings();
                break;
            case "restored at the start":
                shell.RestoreDock(DockPanel.Help);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }

        Assert.Equal(DockPanel.Help, shell.Dock);
        Assert.Equal(besidePage, shell.HelpBesidePage(workareaShown));
    }

    [Theory]
    [InlineData("data", DockPanel.Inspector, true)]
    [InlineData("data", DockPanel.Form, true)]
    [InlineData("columns", DockPanel.Inspector, false)] // a table's other views have no grid beside them
    [InlineData("columns", DockPanel.Form, false)]
    [InlineData("sql", DockPanel.Form, false)] // only beside a query's rows: a new SQL tab has none (E2E WP-92)
    [InlineData("sql", DockPanel.Inspector, false)]
    [InlineData("plsql", DockPanel.Form, false)]
    [InlineData("plsql", DockPanel.Changes, true)]
    [InlineData("none", DockPanel.Help, true)]
    [InlineData("none", DockPanel.Form, false)]
    public void Form_and_inspector_show_only_beside_a_grid_the_other_panels_beside_any_tab(string tab, DockPanel panel, bool shows)
    {
        var workspace = Guid.NewGuid();
        WorkspaceTab? active = tab switch
        {
            "data" => new TableTab(workspace, TestApp.Kunden),
            "columns" => new TableTab(workspace, TestApp.Kunden) { Mode = TabMode.Structure },
            "sql" => new SqlTab(workspace, "SQL 1"),
            "plsql" => new PlSqlTab(workspace, new PlSqlObjectSummary("APP_USER", "PKG_KUNDEN", PlSqlKind.Package, "VALID")),
            _ => null,
        };

        Assert.Equal(shows, DockPanels.ShowsIn(panel, active));
    }

    /// <summary>WP-99: the agents' button only while the MCP server is on – or while their panel is open, to close it.</summary>
    [Theory]
    [InlineData(true, DockPanel.None, true)]
    [InlineData(false, DockPanel.None, false)]
    [InlineData(false, DockPanel.Agents, true)]
    public void The_bar_shows_the_agents_while_the_server_is_on_or_their_panel_is_open(bool server, DockPanel open, bool shows) =>
        Assert.Equal(shows, DockPanels.InBar(server, open).Contains(DockPanel.Agents));

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
