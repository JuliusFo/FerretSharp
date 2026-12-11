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
        var name = ShrinkOf(".col-item-name");
        var clr = ShrinkOf(".col-item-clr");
        var type = ShrinkOf(".col-item-type");

        Assert.True(name >= 1, $"the column name must shrink at all (an over-long one), has {name}");
        Assert.True(clr >= name * Apart, $"the C# name ({clr}) must give way long before the column name ({name})");
        Assert.True(type >= clr * Apart, $"the type ({type}) must give way long before the C# name ({clr})");
    }

    /// <summary>The flex-shrink of the one rule for <paramref name="selector"/>, from <c>flex</c> or <c>flex-shrink</c>.</summary>
    private static double ShrinkOf(string selector)
    {
        var rule = Assert.Single(CssRules.Read(), r => r.Selectors.Contains(selector));
        foreach (var declaration in rule.Declarations)
        {
            if (FlexShorthand().Match(declaration) is { Success: true } flex)
            {
                return double.Parse(flex.Groups[1].Value, CultureInfo.InvariantCulture);
            }

            if (FlexShrink().Match(declaration) is { Success: true } shrink)
            {
                return double.Parse(shrink.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }

        Assert.Fail($"{selector} sets no flex-shrink");
        return 0;
    }

    /// <summary><c>flex: grow shrink basis</c>.</summary>
    [GeneratedRegex(@"^flex: \S+ (\S+) \S+$")]
    private static partial Regex FlexShorthand();

    [GeneratedRegex(@"^flex-shrink: (\S+)$")]
    private static partial Regex FlexShrink();
}
