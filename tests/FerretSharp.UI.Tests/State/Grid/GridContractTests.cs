using System.Reflection;
using System.Text.RegularExpressions;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Components.Sql;
using FerretSharp.UI.State;
using Microsoft.JSInterop;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.76.0 structure, A1: what grid.js calls in .NET, by the capability of <see cref="GridOptions"/> that switches it
/// on. A grid whose options switch a capability on has a <c>[JSInvokable]</c> for each of its calls – a missing one failed
/// silently before (<c>callFailed</c> only writes to the console).
/// </summary>
public sealed partial class GridContractTests
{
    /// <summary>The calls of grid.js by capability; "" for those every grid answers.</summary>
    private static readonly Dictionary<string, string[]> s_calls = new()
    {
        [""] = ["GetRows", "OnCopy", "OnCopyCells", "OnCopyColumn", "OnCopyRowsAsTable", "OnCopyMarkedNumber", "OnCellContextMenu", "OnSelectionChanged"],
        [nameof(GridOptions.Form)] = ["OnFocused", "OnFormKey"],
        [nameof(GridOptions.HeaderMenu)] = ["OnHeaderContextMenu"],
        [nameof(GridOptions.Pinning)] = ["OnPinnedChanged"],
        [nameof(GridOptions.SortReport)] = ["OnSortChanged"],
        [nameof(GridOptions.ScrollReport)] = ["OnScrolled"],
        [nameof(GridOptions.RetryFailed)] = ["OnFailedShown"],
        // Keys that change rows, and the cell editors – columns are editable only in a grid that edits.
        [nameof(GridOptions.Edit)] =
        [
            "OnPaste", "OnClearMarks", "OnDeleteKey", "OnFillDown", "OnEditHistoryKey", "OnFillValue", "OnCopyNewRow", "ValidateEdit",
            "GetEditText", "GetFlagsEdit", "GetFlagsEditOf", "OnCellEdit", "OnLobCell", "OnEditMoved", "OnEditValueChanged",
        ],
    };

    /// <summary>Each grid with the options it builds, every optional capability switched on.</summary>
    public static TheoryData<string> Grids => [nameof(FerretGrid), nameof(SqlResultGrid)];

    private static (Type Type, GridOptions Options) Grid(string name) => name == nameof(FerretGrid)
        ? (typeof(FerretGrid), GridOptions.ForTable([], 0, editable: true, headerHeight: null))
        : (typeof(SqlResultGrid), GridOptions.ForResult(headerHeight: null, headerMenu: true, pinning: true));

    [GeneratedRegex(@"invokeMethodAsync\('(\w+)'")]
    private static partial Regex CallPattern();

    [Fact]
    public void Every_call_of_grid_js_belongs_to_a_capability()
    {
        var script = File.ReadAllText(Path.Combine(Repository.Root, "src", "FerretSharp.UI", "wwwroot", "js", "grid.js"));
        var called = CallPattern().Matches(script).Select(m => m.Groups[1].Value).ToHashSet();

        Assert.Equal(called.Order(StringComparer.Ordinal), s_calls.Values.SelectMany(c => c).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Grids))]
    public void A_grid_answers_every_call_its_options_switch_on(string name)
    {
        var (type, options) = Grid(name);
        var invokable = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<JSInvokableAttribute>() is not null)
            .Select(m => m.Name)
            .ToHashSet();
        var on = s_calls.Keys.Where(c => c == "" || (bool)typeof(GridOptions).GetProperty(c)!.GetValue(options)!);

        Assert.All(on.SelectMany(c => s_calls[c]), call => Assert.Contains(call, invokable));
    }
}
