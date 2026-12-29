using NSubstitute;
using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Connections;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>
/// The shell itself, its children stubbed: what it decides on starting. fix-crash-reload-tabs (review 3.75.0, C6): after the
/// page was loaded anew, the connections are still open in the singleton hub and report no change – the new shell takes
/// them over on starting, or "+ SQL" and opening a table did nothing.
/// </summary>
public sealed class ShellTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private readonly TabBarProbe.Seen _seen = new();
    private readonly ExitGuard _guard = new();
    private readonly UnfinishedExit _lastExit;
    private readonly SchemaCompareService _compare;
    private readonly BunitJSModuleInterop _shortcuts;

    public ShellTests()
    {
        var connector = App.Services.GetRequiredService<IDatabaseConnector>();
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConnectionKeepAlive(App.Hub, App.Settings, App.Time));
        Services.AddSingleton(_guard);
        Services.AddSingleton(_lastExit = new UnfinishedExit(_folder.Combine("unfinished-exit.json")));
        Services.AddSingleton(new SqlHistoryStore(_folder.Combine("sql-history")));
        Services.AddSingleton(new ConditionHistoryStore(_folder.Combine("condition-history")));
        var recentObjects = new RecentObjectStore(_folder.Combine("recent-objects"));
        Services.AddSingleton(recentObjects);
        Services.AddSingleton(new RecentObjects(recentObjects, NullLogger<RecentObjects>.Instance, App.Time));
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.AddSingleton(new LinkInbox());
        Services.AddSingleton(new AgentUiInbox(App.Time));
        var schemaStates = new SchemaStateStore(_folder.Combine("schema-cache"), App.Settings);
        Services.AddSingleton(schemaStates);
        var loader = new SchemaCompareLoader(App.Connections, connector, App.Time);
        var schemaHistory = new SchemaHistoryStore(_folder.Combine("schema-history"));
        Services.AddSingleton(schemaHistory);
        var visits = new SinceLastVisitService(
            schemaStates, schemaHistory, loader, new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")), NullLogger<SinceLastVisitService>.Instance, App.Time);
        Services.AddSingleton(visits);
        Services.AddSingleton(new SchemaWatch(App.Hub, visits, App.Settings, NullLogger<SchemaWatch>.Instance, App.Time));
        _compare = new SchemaCompareService(
            new ComparisonStore(_folder.Combine("comparisons.json")), loader, App.Connections, App.Settings, NullLogger<SchemaCompareService>.Instance);
        Services.AddSingleton(_compare);
        _shortcuts = JSInterop.SetupModule("./_content/FerretSharp.UI/js/shortcuts.js");
        _shortcuts.Mode = JSRuntimeMode.Loose;

        // Every child of the shell is stubbed but the scope view (it only cascades a connection's services); the tab bar is a
        // probe that keeps the shell's state it gets.
        ComponentFactories.Add(new TabBarProbe.Factory(_seen));
        ComponentFactories.AddStub(type => type.Namespace?.StartsWith("FerretSharp.UI.Components", StringComparison.Ordinal) == true
                                           && type != typeof(ConnectionScopeView) && type != typeof(TabBar)
                                           && type != typeof(FerretSharp.UI.Components.Common.EmptyState));
    }

    [Fact]
    public async Task A_shell_started_while_a_connection_is_open_takes_it_over_with_its_workspace()
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));

        Render<FerretSharp.UI.Shell>();

        var state = _seen.State ?? throw new Xunit.Sdk.XunitException("The tab bar was not rendered: the shell took no connection over.");
        Assert.Equal(scope.Workspaces.Active!.Id, state.ActiveWorkspace?.WorkspaceId);
        Assert.Equal(ShellPage.Explorer, state.Page);
    }

    /// <summary>
    /// Review WP-112: the page of a window that has closed, loaded again after a crash of its renderer, would have acted as
    /// the main window's shell (exit question, links) in a page nobody sees.
    /// </summary>
    [Fact]
    public void A_shell_for_a_window_that_is_not_open_starts_nothing()
    {
        var exit = Services.GetRequiredService<ExitGuard>();

        var cut = Render<FerretSharp.UI.Shell>(p => p.Add(s => s.WindowId, Guid.NewGuid()));

        Assert.Empty(cut.Markup.Trim());
        Assert.Null(exit.CanExit);
        Assert.Null(_seen.State);
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public void Only_the_main_windows_shell_reads_the_connections_file()
    {
        var store = App.Services.GetRequiredService<IConnectionStore>();
        var other = App.Hub.OpenWindow();
        store.ClearReceivedCalls();

        Render<FerretSharp.UI.Shell>(p => p.Add(s => s.WindowId, other.Id));

        Assert.Empty(store.ReceivedCalls());
        Assert.Null(_guard.CanExit);
    }

    /// <summary>Review 3.83.0 windows, C6.</summary>
    [Fact]
    public async Task The_shell_tells_that_a_value_is_being_typed_so_its_window_stays_open()
    {
        _shortcuts.Setup<bool>("typing").SetResult(true);
        var other = App.Hub.OpenWindow();
        Render<FerretSharp.UI.Shell>(p => p.Add(s => s.WindowId, other.Id));

        Assert.True(await other.Controller!.Lifecycle.CloseRefusedAsync());
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_does_nothing_behind_a_dialog(bool modalOpen)
    {
        await App.Shortcuts.SetAsync(ShortcutAction.CloseTab, KeyChord.Parse("ctrl+w"));
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenSql()!;
        var shell = Render<FerretSharp.UI.Shell>();

        await shell.InvokeAsync(() => shell.Instance.OnShortcut("ctrl+w", modalOpen, cellEditing: false));

        Assert.Equal(modalOpen, App.WorkspaceOf(scope).Tabs.Contains(tab));
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public async Task A_shell_that_ended_no_longer_answers_for_its_window()
    {
        await App.OpenAsync(TestApp.Profile("Test"));
        var shell = Render<FerretSharp.UI.Shell>();
        Assert.NotNull(_guard.CanExit);

        await shell.InvokeAsync(async () => await shell.Instance.DisposeAsync());

        Assert.Null(App.Window.Controller);
        Assert.Null(_guard.Shell); // the host asks itself until the next page has started (A9)
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public void Quitting_waits_while_the_ddl_of_a_comparison_runs()
    {
        Render<FerretSharp.UI.Shell>();
        Assert.True(_guard.CanExit!());

        typeof(SchemaCompareService).GetProperty(nameof(SchemaCompareService.DdlRunning))!.SetValue(_compare, true);

        Assert.False(_guard.CanExit());
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public async Task A_shell_that_ended_while_it_still_started_takes_no_links()
    {
        var reading = new TaskCompletionSource<ConnectionsFile>();
        App.Services.GetRequiredService<IConnectionStore>().LoadAsync(Arg.Any<CancellationToken>()).Returns(reading.Task);
        var shell = Render<FerretSharp.UI.Shell>();
        await shell.InvokeAsync(async () => await shell.Instance.DisposeAsync());
        reading.SetResult(new ConnectionsFile([]));
        await Task.Delay(200, Ct);
        var inbox = Services.GetRequiredService<LinkInbox>();

        inbox.Post("ferretsharp://open?v=1&s=APP&t=A");
        await Task.Delay(200, Ct);

        Assert.True(inbox.TryTake(out _));
    }

    /// <summary>Review 3.83.0 windows, C12.</summary>
    [Fact]
    public async Task Closing_the_tabs_after_an_error_of_the_bar_asks_about_their_changes()
    {
        ComponentFactories.Add(new BrokenBar.Factory());
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        App.AddPendingWork(scope);
        var shell = Render<FerretSharp.UI.Shell>();

        await shell.FindAll(".button-row button")[1].ClickAsync(new());

        Assert.NotNull(App.Window.Controller!.Lifecycle.ConfirmDrop);
        Assert.Single(App.WorkspaceOf(scope).Tabs);
    }

    private sealed class BrokenBar : Microsoft.AspNetCore.Components.ComponentBase
    {
        [Microsoft.AspNetCore.Components.Parameter]
        public WorkspaceLifecycle? Lifecycle { get; set; }

        protected override void OnParametersSet() => throw new InvalidOperationException("broken");

        public sealed class Factory : IComponentFactory
        {
            public bool CanCreate(Type componentType) => componentType == typeof(FerretSharp.UI.Components.Shell.TabBar);

            public Microsoft.AspNetCore.Components.IComponent Create(Type componentType) => new BrokenBar();
        }
    }

    /// <summary>A3: Windows ended the session by force while the question was open – the next start says what is gone, once.</summary>
    [Fact]
    public async Task The_next_start_says_what_a_forced_end_of_the_session_took()
    {
        await _lastExit.NoteAsync(new UnfinishedWork(DateTimeOffset.Now, ["Kasse › Workspace 1: 3 geschrieben"]), Ct);

        Render<FerretSharp.UI.Shell>();

        await Wait.UntilAsync(() => App.Window.Controller?.State.Notice is not null, "the notice");
        Assert.Equal(["Kasse › Workspace 1: 3 geschrieben"], App.Window.Controller!.State.Notice!.Warnings);
        Assert.Null(await _lastExit.TakeAsync(Ct));
    }

    /// <summary>A27: read again, a file locked for a moment emptied the lists of every window.</summary>
    [Fact]
    public async Task A_page_loaded_anew_does_not_read_the_connections_again()
    {
        await App.Connections.LoadAsync(Ct);
        var store = App.Services.GetRequiredService<IConnectionStore>();
        store.ClearReceivedCalls();

        Render<FerretSharp.UI.Shell>();

        Assert.Empty(store.ReceivedCalls());
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }

    /// <summary>Stands in for the tab bar: keeps the shell's state it is given.</summary>
    private sealed class TabBarProbe : ComponentBase
    {
        [CascadingParameter]
        public ShellState? Shell { get; set; }

        [Parameter]
        public WorkspaceLifecycle? Lifecycle { get; set; }

        public Seen? Into { get; set; }

        protected override void OnParametersSet() => Into!.State = Shell;

        public sealed class Seen
        {
            public ShellState? State { get; set; }
        }

        public sealed class Factory(Seen seen) : IComponentFactory
        {
            public bool CanCreate(Type componentType) => componentType == typeof(TabBar);

            public IComponent Create(Type componentType) => new TabBarProbe { Into = seen };
        }
    }

    /// <summary>Review 3.83.0, C2: a loss the keep-alive finds reaches the connection, and with it the banner.</summary>
    [Fact]
    public async Task A_loss_found_by_the_keep_alive_marks_the_connection()
    {
        var connector = App.Services.GetRequiredService<IDatabaseConnector>();
        connector.Opens(_ =>
        {
            var connection = FakeDatabase.Connection(FakeDatabase.Reader(TestApp.Kunden));
            connection.PingIfIdleAsync(Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<bool>(TestApp.LostError()));
            return connection;
        });
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        Render<FerretSharp.UI.Shell>();

        await Services.GetRequiredService<ConnectionKeepAlive>().TickAsync();

        await Wait.UntilAsync(() => scope.Lost is not null, "the loss reported");
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C2.</summary>
    [Fact]
    public async Task A_loss_found_by_the_schema_check_marks_the_connection()
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        Render<FerretSharp.UI.Shell>();
        App.OnStamps = _ => throw TestApp.LostError();
        App.Time.Advance(SinceLastVisitService.BetweenReads);
        await Services.GetRequiredService<SinceLastVisitService>().CheckAsync(scope, scope.Active.Schema!, Xunit.TestContext.Current.CancellationToken);
        await Wait.UntilAsync(() => scope.Lost is not null, "the loss reported");
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C2: the service lives as long as the app, a shell loaded anew does not.</summary>
    [Fact]
    public async Task A_shell_gone_hears_no_more_of_the_schema_check()
    {
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        Render<FerretSharp.UI.Shell>();
        await DisposeComponentsAsync();
        App.OnStamps = _ => throw TestApp.LostError();
        var visits = Services.GetRequiredService<SinceLastVisitService>();
        var told = false;
        visits.ConnectionLost += (_, _) => told = true;

        await visits.CheckAsync(scope, scope.Active.Schema!, Xunit.TestContext.Current.CancellationToken);
        await Renderer.Dispatcher.InvokeAsync(() => { }); // behind what a shell still listening had posted there

        Assert.True(told);
        Assert.Null(scope.Lost);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, C2: without it the schema was never looked at again, and no test noticed.</summary>
    [Fact]
    public async Task The_shell_starts_the_watch()
    {
        var asked = 0;
        var scope = await App.OpenAsync(TestApp.Profile("ERP Test"));
        Render<FerretSharp.UI.Shell>();
        await Services.GetRequiredService<SinceLastVisitService>().CheckAsync(scope, scope.Active.Schema!, Xunit.TestContext.Current.CancellationToken);
        App.OnStamps = _ => { Interlocked.Increment(ref asked); return Task.CompletedTask; };
        await Wait.UntilAsync(() => { App.Time.Advance(SchemaWatch.Tick); return Volatile.Read(ref asked) >= 3; }, "the watch asks");
    }
}
