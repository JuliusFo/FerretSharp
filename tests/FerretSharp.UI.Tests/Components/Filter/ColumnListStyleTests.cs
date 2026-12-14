using System.Globalization;
using System.Text.RegularExpressions;
using FerretSharp.Testing;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>
/// A row of the column list (filter bar, Find column) gives way in a fixed order: the type first, then the C# name, the
/// column name last – it is what the row is picked by. Flex shrinks each item by its factor times its width, so factors
/// close together let the name lose a sliver as soon as the C# name shrinks, and a sliver is enough for the ellipsis:
/// with 1 : 100 the name lost its last letter while the C# name still had room (review fix-column-list-names).
/// </summary>
public sealed partial class ColumnListStyleTests
{
    /// <summary>
    /// How far apart neighbouring factors must be: a list is at most 640 px wide and a sixty-fourth of a pixel already
    /// counts, and the widths of the items differ by up to some 20 times – 640 × 64 × 20 ≈ 800 000.
    /// </summary>
    private const double Apart = 1e6;

    [Fact]
    public void A_row_gives_way_with_the_type_first_and_the_column_name_last()
    {
        // Every factor any rule gives the item (a later or more specific rule could win), so each one must keep the order.
        var name = ShrinksOf("col-item-name");
        var clr = ShrinksOf("col-item-clr");
        var type = ShrinksOf("col-item-type");

        Assert.True(name.Min() >= 1, $"the column name must shrink at all (an over-long one), has {name.Min()}");
        Assert.True(clr.Min() >= name.Max() * Apart, $"the C# name ({clr.Min()}) must give way long before the column name ({name.Max()})");
        Assert.True(type.Min() >= clr.Max() * Apart, $"the type ({type.Min()}) must give way long before the C# name ({clr.Max()})");
    }

    [Theory]
    [InlineData("col-item-name")]
    [InlineData("col-item-clr")]
    [InlineData("col-item-type")]
    public void An_item_can_shrink_below_its_text_and_ends_in_an_ellipsis(string item)
    {
        // A flex item does not shrink below its content while its overflow is visible (min-width: auto); and without the
        // ellipsis a cut name just stops mid-letter.
        var declarations = RulesOf(item).SelectMany(r => r.Declarations).ToList();

        Assert.Equal("overflow: hidden", declarations.Last(d => d.StartsWith("overflow:", StringComparison.Ordinal)));
        Assert.Equal("text-overflow: ellipsis", declarations.Last(d => d.StartsWith("text-overflow:", StringComparison.Ordinal)));
        Assert.Equal("white-space: nowrap", declarations.Last(d => d.StartsWith("white-space:", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The rules with a selector whose last element carries the class – <c>.col-item-name</c>, <c>.coljump-pop .col-item-name</c>,
    /// <c>.col-item&gt;.col-item-name</c>, <c>.col-item-name:hover</c>, <c>.col-item-name.x</c> –, in order. Not
    /// <c>.col-item-name .x</c> (an element inside it) and not <c>.col-item-name-x</c> (another class).
    /// </summary>
    private static List<CssRule> RulesOf(string item)
    {
        var last = new Regex(@"\." + Regex.Escape(item) + @"(?![\w-])[^\s>+~]*$");
        var rules = CssRules.Read().Where(r => r.Selectors.Any(last.IsMatch)).ToList();
        Assert.NotEmpty(rules);
        return rules;
    }

    /// <summary>Every flex-shrink the rules of <paramref name="item"/> set, from <c>flex</c> or <c>flex-shrink</c>.</summary>
    private static List<double> ShrinksOf(string item)
    {
        var shrinks = RulesOf(item).SelectMany(r => r.Declarations).Select(ShrinkIn).OfType<double>().ToList();
        Assert.NotEmpty(shrinks);
        return shrinks;
    }

    /// <summary>The flex-shrink a declaration sets, or null: <c>flex: none</c> is 0, <c>flex: 1</c> and <c>flex: auto</c> 1.</summary>
    private static double? ShrinkIn(string declaration)
    {
        if (FlexShrink().Match(declaration) is { Success: true } shrink)
        {
            return Number(shrink.Groups[1].Value);
        }

        if (Flex().Match(declaration) is not { Success: true } flex)
        {
            return null;
        }

        var parts = flex.Groups[1].Value.Split(' ');
        return parts switch
        {
            ["none"] => 0,
            [_] => 1,
            [_, var second] when double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) => value,
            [_, _] => 1,
            [_, var second, _] => Number(second),
            _ => throw new FormatException(declaration),
        };
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^flex: (.+)$")]
    private static partial Regex Flex();

    [GeneratedRegex(@"^flex-shrink: (\S+)$")]
    private static partial Regex FlexShrink();
}
