using NSubstitute;
using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Compare;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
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

    public ShellTests()
    {
        var connector = App.Services.GetRequiredService<IDatabaseConnector>();
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConnectionKeepAlive(App.Hub, App.Settings, App.Time));
        Services.AddSingleton(new ExitGuard());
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
        Services.AddSingleton(new SinceLastVisitService(
            schemaStates, loader, new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")), NullLogger<SinceLastVisitService>.Instance, App.Time));
        Services.AddSingleton(new SchemaCompareService(
            new ComparisonStore(_folder.Combine("comparisons.json")), loader, App.Connections, App.Settings, NullLogger<SchemaCompareService>.Instance));

        // Every child of the shell is stubbed but the scope view (it only cascades a connection's services); the tab bar is a
        // probe that keeps the shell's state it gets.
        ComponentFactories.Add(new TabBarProbe.Factory(_seen));
        ComponentFactories.AddStub(type => type.Namespace?.StartsWith("FerretSharp.UI.Components", StringComparison.Ordinal) == true
                                           && type != typeof(ConnectionScopeView) && type != typeof(TabBar));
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
}
