using FerretSharp.Core.Settings;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// The shell's wiring outside the component (review 3.76.0 structure, A14, A18): a global action runs through the same table
/// that decides whether it can, and the side pages go back where they were opened from.
/// </summary>
public sealed class ShellControllerTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    /// <summary>An action that cannot run now does nothing; one that can runs – also with the quick open box in front.</summary>
    [Fact]
    public async Task An_action_runs_only_where_its_rule_lets_it()
    {
        await _app.OpenAsync(TestApp.Profile("Test"));

        _app.Controller.RunAction(ShortcutAction.NewSql); // the connections page is shown, not the explorer
        Assert.Null(_app.Shell.ActiveTab);

        _app.Shell.ShowExplorer();
        _app.Shell.TogglePalette(commands: false);
        _app.Controller.RunAction(ShortcutAction.NewSql);

        Assert.IsType<SqlTab>(_app.Shell.ActiveTab);
        Assert.Null(_app.Shell.Palette);
    }

    [Fact]
    public async Task A_side_page_goes_back_where_it_was_opened_from_and_its_button_toggles_it()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        _app.Shell.ShowExplorer();

        _app.Shell.ToggleSidePage(ShellPage.Settings, scope.Active);
        _app.Shell.ToggleSidePage(ShellPage.Report, scope.Active); // from one side page to another
        _app.Shell.ToggleSidePage(ShellPage.Report, scope.Active);
        Assert.Equal(ShellPage.Explorer, _app.Shell.Page);

        _app.Shell.ShowModel();
        _app.Shell.ToggleSidePage(ShellPage.Compare, scope.Active);
        await scope.Active.DisconnectAsync();
        _app.Shell.LeaveSidePage(scope.Active);
        Assert.Equal(ShellPage.Connections, _app.Shell.Page); // the model page only while connected
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
