using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bunit;
using FerretSharp.Core.AppTrace;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>What the page says about its figures (review 3.84.0 app statements, AS1, AS2, AS13).</summary>
public sealed class AppStatementsPageTests : ComponentTest
{
    private readonly Source _source = new();
    private readonly AppTraceService _trace;

    public AppStatementsPageTests()
    {
        _trace = new AppTraceService(_source, App.Connections, NullLogger<AppTraceService>.Instance);
        Services.AddSingleton(_trace);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _trace.DisposeAsync();
    }

    private static EfEvent Event(string name, string id, string? text = null) => new(name, new Dictionary<string, string>
    {
        [EfEvents.Context] = "c:0", [EfEvents.CommandId] = id, [EfEvents.Text] = text ?? "", [EfEvents.Source] = "LinqQuery", [EfEvents.Duration] = "00:00:01",
    }, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Lost_and_cancelled_statements_are_named_and_a_long_text_is_cut_in_the_list()
    {
        await _trace.AttachAsync(new TraceableProcess(1, "Erp.Api", null, null));
        var page = Render<AppStatementsPage>(p => p.AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle));

        await _source.Events.Writer.WriteAsync(Event(EfEvents.CommandExecuting, "lost"), Ct);
        await _source.Events.Writer.WriteAsync(Event(EfEvents.CommandExecuting, "slow"), Ct);
        await _source.Events.Writer.WriteAsync(Event(EfEvents.CommandCanceled, "slow", "SELECT 1 /* " + new string('x', 30_000) + " */ FROM DUAL"), Ct);

        await page.WaitForAssertionAsync(() =>
        {
            Assert.StartsWith("1 Statement fehlt hier", page.Find(".settings-note.warn").TextContent, StringComparison.Ordinal);
            var line = page.Find(".app-trace-sql").TextContent;
            Assert.Contains("1× abgebrochen", line, StringComparison.Ordinal);
            Assert.InRange(line.Length, 400, 700);
        });
    }

    private sealed class Source : IAppTraceSource
    {
        public Channel<EfEvent> Events { get; } = Channel.CreateUnbounded<EfEvent>();

        public IReadOnlyList<TraceableProcess> ListProcesses() => [];

        public async IAsyncEnumerable<EfEvent> AttachAsync(TraceableProcess process, [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var e in Events.Reader.ReadAllAsync(ct))
            {
                yield return e;
            }
        }
    }
}
