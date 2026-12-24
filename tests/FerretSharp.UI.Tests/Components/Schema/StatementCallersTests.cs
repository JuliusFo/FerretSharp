using Bunit;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>WP-45: the places in the app's code that sent a statement.</summary>
public sealed class StatementCallersTests : ComponentTest
{
    private readonly ICodeEditorLauncher _launcher = Substitute.For<ICodeEditorLauncher>();

    public StatementCallersTests()
    {
        _launcher.OpenAsync(default, "", null, null, Ct).ReturnsForAnyArgs(new CodeOpenResult(CodeOpenOutcome.Opened));
        Services.AddSingleton(new CodeUsageOpener(_launcher, new WorkClones("unused.json"), App.Settings));
    }

    private static StatementCaller Caller(int count, params string[] methods) =>
        new([.. methods.Select((m, i) => new CodeFrame("Shop.Orders", m, typeof(StatementCallersTests).Assembly.Location, 10 + i))], count);

    private IRenderedComponent<StatementCallers> Show(IReadOnlyList<StatementCaller> callers) =>
        Render<StatementCallers>(p => p.AddCascadingValue(App.Shell).Add(c => c.Callers, callers));

    [Fact]
    public async Task A_place_unfolds_its_callers_stays_unfolded_while_it_counts_on_and_opens_its_line()
    {
        var place = Caller(3, "Load", "GetOpen");
        var view = Show([place, Caller(1, "Export")]);
        Assert.DoesNotContain("Orders.GetOpen", view.Markup, StringComparison.Ordinal);
        Assert.Single(view.FindAll("button[aria-expanded]")); // the other one has no known caller

        await view.Find("button[aria-expanded]").ClickAsync(new());
        view.Render(p => p.Add(c => c.Callers, [place with { Count = 4 }]));

        Assert.Contains("Orders.GetOpen", view.Markup, StringComparison.Ordinal);
        await view.Find("li.caller-by .link-btn").ClickAsync(new());
        await _launcher.Received(1).OpenAsync(Arg.Any<FerretSharp.Core.Settings.CodeEditor>(), place.Frames[1].Document!, 11, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Equal_places_name_their_caller_until_unfolded()
    {
        var view = Show([Caller(3, "Load", "GetOpen"), Caller(1, "Load", "Export"), Caller(1, "Save", "Import")]);
        Assert.Equal(["← Orders.GetOpen", "← Orders.Export"], view.FindAll(".caller-from").Select(e => e.TextContent.Trim()));

        await view.Find("button[aria-expanded]").ClickAsync(new());

        Assert.Equal(["← Orders.Export"], view.FindAll(".caller-from").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public async Task Many_places_are_cut_until_asked_for()
    {
        var view = Show([.. Enumerable.Range(0, CallerRows.Initial + 2).Select(i => Caller(1, $"M{i}"))]);
        Assert.Equal(CallerRows.Initial, view.FindAll("li").Count);

        await view.Find(".code-origin-more").ClickAsync(new());

        Assert.Equal(CallerRows.Initial + 2, view.FindAll("li").Count);
    }
}
