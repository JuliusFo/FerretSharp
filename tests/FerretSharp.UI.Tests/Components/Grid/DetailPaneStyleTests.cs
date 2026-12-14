using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>
/// The detail pane's own filter bar (code review of small-detail-pane-filters, found in the E2E): at the default height
/// four rows left the pane's grid 39 px – its header only –, a fifth none, and the column list opened below the pane, cut
/// off by the window's edge. The pane grows with its open bar instead (min-height: auto stops at a set height in a flex
/// column, min-content does not) while its grid keeps a few rows – and the tab's grid keeps a row too, it holds the row the
/// pane follows (second pass) –, and the bar's popovers open upwards. The bar may not
/// scroll: a scroll container cuts off its popovers.
/// </summary>
public sealed class DetailPaneStyleTests
{
    [Theory]
    [InlineData(".detail-pane:has(> .filterbar)", "min-height: min-content")]
    [InlineData(".detail-pane:has(> .filterbar) > .detail-body", "min-height: 120px")]
    [InlineData(".tab-data:has(> .detail-pane > .filterbar) > .grid-split", "min-height: 90px")]
    [InlineData(".detail-pane > .filterbar .colpick-pop", "bottom: calc(100% + 6px)")]
    [InlineData(".detail-pane > .filterbar .valpick-pop", "bottom: calc(100% + 6px)")]
    public void The_open_filter_bar_grows_the_pane_and_its_popovers_open_upwards(string selector, string declaration)
    {
        var rules = CssRules.Read();
        var pane = rules.Last(r => r.Selectors.Contains(".detail-pane"));

        var own = rules.Where(r => r.Selectors.Contains(selector) && r.Position > pane.Position).SelectMany(r => r.Declarations).ToList();

        Assert.Contains(declaration, own);
        Assert.DoesNotContain(rules.Where(r => r.Selectors.Contains(".detail-pane > .filterbar")).SelectMany(r => r.Declarations),
            d => d.StartsWith("overflow", StringComparison.Ordinal));
    }

    /// <summary>
    /// What runs out past that (some eight rows on a laptop) may not move the app: with <c>overflow: hidden</c> the body is
    /// a scroll container that code may scroll, and the focus of a new row shifted the app up, header and all (E2E of the
    /// second pass). The body clips; html keeps <c>hidden</c>, else the body's value would go to the viewport. A clip at the
    /// tab instead cut off the lists opening upwards from the bar's top rows (third pass) – no overflow rule there.
    /// </summary>
    [Fact]
    public void The_body_clips_and_the_tab_does_not()
    {
        var rules = CssRules.Read();
        var both = Assert.Single(rules, r => r.Selectors.Contains("html") && r.Selectors.Contains("body"));
        Assert.Contains("overflow: hidden", both.Declarations);

        var body = rules.Where(r => r.Selectors.SequenceEqual(["body"]) && r.Position > both.Position).SelectMany(r => r.Declarations);

        Assert.Contains("overflow: clip", body);
        Assert.DoesNotContain(rules.Where(r => r.Selectors.Any(IsTheTab)).SelectMany(r => r.Declarations),
            d => d.StartsWith("overflow", StringComparison.Ordinal));
    }

    /// <summary>A selector for the tab's area itself (<c>.tab-data</c>, <c>.tab-data:has(…)</c>), not for something in it.</summary>
    private static bool IsTheTab(string selector) =>
        Regex.IsMatch(Regex.Replace(selector, @":has\([^)]*\)", ""), @"^\.tab-data(\.[\w-]+|:[\w-]+)*$");
}
