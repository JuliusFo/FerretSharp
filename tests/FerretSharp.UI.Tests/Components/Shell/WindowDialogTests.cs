using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Links;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Components.Common;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>Which connection and window the dialogs and menus act on and name (review 3.83.0 windows).</summary>
public sealed class WindowDialogTests : ComponentTest
{
    public WindowDialogTests()
    {
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.AddSingleton(App.Shell.Work); // ModalFrame asks the provider itself, which knows no fallback
        Services.AddSingleton(App.Hub);
    }

    /// <summary>Review 3.83.0 windows, C7.</summary>
    [Fact]
    public async Task The_menu_of_a_connection_disconnects_that_one_not_the_one_shown()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        var dev = await App.OpenAsync(TestApp.Profile("Dev")); // shown
        var menu = Render<ConnectionMenuBody>(p => p
            .AddCascadingValue(App.Window).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(m => m.Profile, test.Profile!));

        await menu.Find($"button[aria-label='{ConnectionViewText.Connection_Disconnect}']").ClickAsync(new());

        Assert.Null(App.Hub.Find(test.Id));
        Assert.Same(dev, App.Hub.Find(dev.Id));
    }

    /// <summary>Review 3.83.0, A18: the menu and the connections page went on with "connected" after the connection was lost.</summary>
    [Fact]
    public async Task The_menu_of_a_lost_connection_says_so()
    {
        var test = await App.OpenAsync(TestApp.Profile("Test"));
        var menu = Render<ConnectionMenuBody>(p => p
            .AddCascadingValue(App.Window).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(m => m.Profile, test.Profile!));
        Assert.Equal(ConnectionViewText.Connection_TagShown, menu.Find(".ctx-fact.fk").TextContent);

        test.Active.ReportLost(TestApp.LostError());
        menu.Render();

        Assert.Equal(ConnectionViewText.Connection_Lost, menu.Find(".ctx-fact.bad").TextContent);
        Assert.Empty(menu.FindAll(".ctx-fact.fk"));
    }

    /// <summary>Review 3.83.0 windows, C10.</summary>
    [Fact]
    public async Task A_link_handed_to_another_window_does_not_open_here_as_well()
    {
        var other = App.OpenWindow();
        await App.OpenAsync(TestApp.Profile("Dev"));
        var test = TestApp.Profile("Test");
        await App.Connections.SaveAsync(test, "pw", Ct);
        App.Secrets.SetPassword(test.Id, "pw");
        App.Hub.LastFocused = other.Window;
        var link = new TableLink("Test", null, "APP_USER", "KUNDEN", [], [], TabMode.Data);
        var dialog = Render<LinkOpenDialog>(p => p
            .AddCascadingValue(App.Shell)
            .Add(d => d.Request, new IncomingLink(link, null, new LinkConnectionMatch(test, [])))
            .Add(d => d.Lifecycle, App.Lifecycle));

        await dialog.Find("footer button.primary").ClickAsync(new());
        await Wait.UntilAsync(() => { App.Pump(); return other.State.Tabs.OfType<TableTab>().Any(); }, "the link's tab");

        Assert.Same(other.Window, App.Hub.WindowOf(test.Id));
        Assert.Single(App.WorkspaceOf(App.Hub.Find(test.Id)!).Tabs);
    }

    /// <summary>Review 3.83.0 windows, C7.</summary>
    [Fact]
    public async Task The_unlock_dialog_never_names_another_connection_than_the_one_it_unlocks()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        App.Lifecycle.RequestUnlock(prod.Workspaces.Active!.Id);
        var dev = await App.OpenAsync(TestApp.Profile("Spielwiese")); // the user went on

        var host = Render<DialogHost>(p => p.AddCascadingValue(dev.Active).AddCascadingValue(App.Shell).Add(d => d.Lifecycle, App.Lifecycle));

        Assert.Empty(host.FindAll(".modal"));
    }

    /// <summary>Review 3.83.0 windows, C7.</summary>
    [Theory]
    [InlineData("button.primary", true)]
    [InlineData("button.danger-solid", false)]
    public async Task The_leave_dialog_commits_or_discards_as_its_button_says(string button, bool commits)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        App.AddPendingWork(scope);
        var committed = false;
        App.OnCommit = () => { committed = true; return Task.CompletedTask; };
        await App.Lifecycle.DisconnectAsync(scope);
        var host = Render<DialogHost>(p => p.AddCascadingValue(scope.Active).AddCascadingValue(App.Shell).Add(d => d.Lifecycle, App.Lifecycle));

        await host.Find($".modal {button}").ClickAsync(new());

        Assert.Equal(commits, committed);
        Assert.Null(App.Hub.Find(scope.Id));
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dialog_asked_for_in_a_tab_window_brings_the_window_that_shows_it_forward(bool focused)
    {
        await App.OpenAsync(TestApp.Profile("Test"));
        App.Shell.ShowInOwnWindow(App.Shell.OpenSql()!)!.Focused = focused;
        ShellWindow? forward = null;
        App.Hub.FocusRequested += w => forward = w;

        Render<ModalFrame>(p => p.AddCascadingValue(App.Window).Add(m => m.Label, "x").AddChildContent("y"));

        Assert.Same(focused ? App.Window : null, forward);
    }

    /// <summary>Review 3.83.0 windows, C6.</summary>
    [Fact]
    public async Task The_close_button_of_a_tab_asks_the_page_whether_a_value_is_being_typed()
    {
        var shortcuts = JSInterop.SetupModule("./_content/FerretSharp.UI/js/shortcuts.js");
        shortcuts.Setup<bool>("typing").SetResult(true);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        var bar = Render<TabBar>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Presentations).AddCascadingValue(scope.Models).AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope).AddCascadingValue(App.Shell).Add(b => b.Lifecycle, App.Lifecycle));

        await bar.Find("button.tab-close").ClickAsync(new());

        Assert.Equal(new CloseTabQuestion(tab, CloseTabLoss.TypedValue), App.Lifecycle.ConfirmCloseTab);
    }

    /// <summary>Review 3.83.0 windows, C13.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_password_dialog_shows_the_explorer_only_if_connecting_was_meant_to(bool show)
    {
        var profile = TestApp.Profile("Test");
        App.Shell.ShowSettings();
        App.Shell.RequestPassword(profile, show ? ShellPage.Settings : null);
        var dialog = Render<PasswordDialog>(p => p
            .AddCascadingValue(App.Shell).Add(d => d.Request, App.Shell.PendingPassword!).Add(d => d.Lifecycle, App.Lifecycle));

        await dialog.Find("input[type=password]").InputAsync(new ChangeEventArgs { Value = "pw" });
        await dialog.Find("button.primary").ClickAsync(new());
        App.Pump();

        Assert.Equal(show ? ShellPage.Explorer : ShellPage.Settings, App.Shell.Page);
        await Wait.UntilAsync(() => App.Hub.Find(profile.Id) is { Active.IsConnected: true }, "connected");
    }

    private IRenderedComponent<DialogHost> Dialogs(ConnectionScope shown) =>
        Render<DialogHost>(p => p.AddCascadingValue(shown.Active).AddCascadingValue(App.Shell).Add(d => d.Lifecycle, App.Lifecycle));

    /// <summary>
    /// Review 3.83.0 windows, A16 (decision of the user): quitting asked about "Workspace 1" with the usual button, and committed
    /// on production in another window. Now as the commit's own confirmation: connection, mark, the writes, a red button.
    /// </summary>
    [Fact]
    public async Task The_leave_dialog_says_what_it_commits_on_production()
    {
        var other = App.OpenWindow();
        var dev = await App.OpenAsync(TestApp.Profile("Spielwiese"));
        var prod = await App.OpenInAsync(other.Window, TestApp.Profile("Kasse", ConnectionKind.Prod));
        await prod.Workspaces.UnlockAsync(prod.Workspaces.Active!.Id, Ct);
        var write = await App.WriteAsync(prod);
        await App.Lifecycle.RequestExitAsync(() => { });

        var dialog = Dialogs(dev).Find(".modal");

        Assert.Contains("Kasse › Workspace 1", dialog.TextContent, StringComparison.Ordinal);
        Assert.NotNull(dialog.QuerySelector(".env-prod .kind-badge"));
        Assert.Contains(write.Display, dialog.QuerySelector(".commit-list")!.TextContent, StringComparison.Ordinal);
        Assert.Equal(ShellText.Dialogs_CommitProdTitle, dialog.QuerySelector("button.danger-solid")!.TextContent);
        Assert.Null(dialog.QuerySelector("button.primary"));
    }

    /// <summary>A6: it waits for running DDL; that has ended and left nothing, there is only "Continue".</summary>
    [Fact]
    public async Task The_leave_dialog_waits_for_running_ddl()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        using var run = App.Editing.TryBegin(scope.Workspaces.Active!.Id, WorkKind.Ddl).Run!;
        await App.Lifecycle.DisconnectAsync(scope);

        Assert.True(Dialogs(scope).Find(".modal button.primary").HasAttribute("disabled"));
        run.Dispose();
        var host = Dialogs(scope);
        Assert.Empty(host.FindAll(".modal button.danger-solid"));
        await host.Find(".modal button.primary").ClickAsync(new());

        Assert.Null(App.Hub.Find(scope.Id));
    }

    /// <summary>
    /// Code review R14, 1: "Continue" went the way of "Commit" – a cell changed in another window since, which this dialog did
    /// not hear of, was committed on production without a question.
    /// </summary>
    [Fact]
    public async Task Continue_commits_nothing_and_asks_about_what_came_up()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        await prod.Workspaces.UnlockAsync(prod.Workspaces.Active!.Id, Ct);
        var committed = false;
        App.OnCommit = () => { committed = true; return Task.CompletedTask; };
        var run = App.Editing.TryBegin(prod.Workspaces.Active!.Id, WorkKind.Ddl).Run!;
        await App.Lifecycle.DisconnectAsync(prod);
        run.Dispose();
        var host = Dialogs(prod);

        App.AddPendingWork(prod);
        await host.Find(".modal button.primary").ClickAsync(new());

        Assert.False(committed);
        Assert.NotNull(App.Hub.Find(prod.Id));
        Assert.Contains(ShellText.Leave_Again, Dialogs(prod).Find(".modal").TextContent, StringComparison.Ordinal);
    }

    /// <summary>Code review R14, 5: the UPDATE the question waited for is listed once it has ended, and can be committed.</summary>
    [Fact]
    public async Task A_statement_the_leave_dialog_waited_for_can_be_committed_on_production()
    {
        var prod = await App.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Prod));
        await prod.Workspaces.UnlockAsync(prod.Workspaces.Active!.Id, Ct);
        var run = App.Editing.TryBegin(prod.Workspaces.Active!.Id, WorkKind.Statement).Run!;
        await App.Lifecycle.DisconnectAsync(prod);
        var write = await App.WriteAsync(prod);
        run.Dispose();
        var host = Dialogs(prod);

        Assert.Contains(write.Display, host.Find(".commit-list").TextContent, StringComparison.Ordinal);
        await host.Find(".modal button.danger-solid").ClickAsync(new());

        Assert.Null(App.Hub.Find(prod.Id));
    }

    /// <summary>A16: a rollback is final – the question stood over another connection's page and named only "Workspace 1".</summary>
    [Fact]
    public async Task The_rollback_question_names_its_connection()
    {
        var test = await App.OpenAsync(TestApp.Profile("Kasse"));
        await App.WriteAsync(test);
        App.Lifecycle.RequestRollback(App.WorkspaceOf(test));
        var dev = await App.OpenAsync(TestApp.Profile("Spielwiese"));

        Assert.Contains("Kasse", Dialogs(dev).Find(".modal").TextContent, StringComparison.Ordinal);
    }
}
