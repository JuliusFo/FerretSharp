using Bunit;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.Connections;
using FerretSharp.Core.ServerLoad;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>What the page says about itself and its lists (review 3.84.0 app statements, AS7, AS8).</summary>
public sealed class ServerLoadPageTests : ComponentTest
{
    private static readonly DateTime T0 = new(2026, 12, 26, 10, 0, 0);

    private readonly IServerLoadReader _reader = Substitute.For<IServerLoadReader>();
    private readonly ServerLoadService _load;
    private readonly AppTraceService _trace;

    public ServerLoadPageTests()
    {
        _reader.ReadEnvironmentAsync(default).ReturnsForAnyArgs(new ServerEnvironment(0, 1, 4));
        _reader.ReadCountersAsync(default).ReturnsForAnyArgs(new LoadCounters(T0, T0, 4, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, long>()));
        _reader.ReadStatementsAsync(default, default).ReturnsForAnyArgs([]);
        _reader.ReadActiveSessionsAsync(default).ReturnsForAnyArgs([]);
        _reader.ReadTopSinceLoadAsync(default, StatementFilter.None, default, default).ReturnsForAnyArgs(
            [new StatementRow("abc", 1, default, new StatementInfo("abc", "SELECT 1 FROM DUAL", null, "APP"), null)]);
        var connection = FakeDatabase.Connection();
        connection.ServerLoad.Returns(_reader);
        _load = new ServerLoadService(App.Connections, FakeDatabase.Connector(_ => connection), NullLogger<ServerLoadService>.Instance, App.Time);
        _trace = new AppTraceService(Substitute.For<IAppTraceSource>(), App.Connections, NullLogger<AppTraceService>.Instance);
        Services.AddSingleton(_load);
        Services.AddSingleton(_trace);
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        Services.AddSingleton(Substitute.For<IClipboardService>());
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _load.DisposeAsync();
        await _trace.DisposeAsync();
    }

    private async Task<(IRenderedComponent<ServerLoadPage> Page, ConnectionProfile Profile)> ShowAsync()
    {
        var profile = TestApp.Profile("Test");
        var scope = await App.OpenAsync(profile);
        return (Render<ServerLoadPage>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Window).AddCascadingValue(scope.Active).Add(l => l.Profile, profile)), profile);
    }

    [Fact]
    public async Task The_list_since_loading_says_when_it_was_read()
    {
        var (page, profile) = await ShowAsync();
        await page.WaitForAssertionAsync(() => Assert.Equal(ServerLoadStatus.Watching, _load.For(profile.Id).Status));
        Assert.Empty(page.FindAll(".load-read-at"));

        await FireAsync(page, ".load-toolbar .seg:nth-child(2)", seg => seg.ClickAsync(new()));

        await page.WaitForAssertionAsync(() =>
        {
            Assert.StartsWith("Liste gelesen um", page.Find(".load-read-at").TextContent, StringComparison.Ordinal);
            Assert.Contains("SELECT 1 FROM DUAL", page.Find(".load-sql").TextContent, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_look_that_failed_unexpectedly_no_longer_says_every_thirty_seconds()
    {
        _reader.ReadStatementsAsync(default, Ct).ReturnsForAnyArgs(Task.FromException<IReadOnlyList<StatementCounters>>(new OverflowException("zu groß")));

        var (page, _) = await ShowAsync();

        // Both in one: the error is set just before "stopped", and a render between them still promised the next look.
        await page.WaitForAssertionAsync(() =>
        {
            Assert.Contains("zu groß", page.Find(".test-result.error").TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("alle 30", page.Markup, StringComparison.Ordinal);
        });
    }
}
