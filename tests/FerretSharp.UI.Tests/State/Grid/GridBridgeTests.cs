using FerretSharp.UI.State;
using Microsoft.JSInterop;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.76.0 structure, A1 (B2): a new query and closing the grid supersede the block still loading – it would hold the
/// workspace's session, and the next query waited behind it. Each grid did it by hand before calling grid.js, and the result
/// grid not at all: a slow later block of a closed SQL tab kept a table's F5 in the same workspace waiting.
/// </summary>
public sealed class GridBridgeTests
{
    private readonly IJSRuntime _js = Substitute.For<IJSRuntime>();
    private readonly IJSObjectReference _module = Substitute.For<IJSObjectReference>();

    public GridBridgeTests() =>
        _js.InvokeAsync<IJSObjectReference>("import", Arg.Any<object?[]?>()).Returns(ValueTask.FromResult(_module));

    private GridBridge Bridge() => new(_js, "grid-1", Substitute.For<IDisposable>());

    [Theory]
    [InlineData("reload")]
    [InlineData("refresh")]
    [InlineData("setSorts")]
    public async Task A_new_query_supersedes_the_block_still_loading(string call)
    {
        var grid = Bridge();
        await grid.LoadAsync();
        var load = grid.Loads.Start(firstPage: false);

        await (call switch
        {
            "reload" => grid.ReloadAsync(),
            "refresh" => grid.RefreshAsync(),
            _ => grid.SetSortsAsync([new GridSort("c0", "asc")]),
        });

        Assert.True(load.Token.IsCancellationRequested);
        Assert.False(grid.Loads.End(load)); // its rows no longer count
        await _module.Received(1).InvokeVoidAsync(call, Arg.Is<object?[]?>(a => (string)a![0]! == "grid-1"));
    }

    [Fact]
    public async Task Closing_the_grid_cancels_the_block_still_loading()
    {
        var grid = Bridge();
        await grid.LoadAsync();
        var load = grid.Loads.Start(firstPage: false);

        await grid.DisposeAsync();

        Assert.True(load.Token.IsCancellationRequested);
        Assert.Null(grid.Loads.Running);
    }

    /// <summary>The calls that start a new query go through their own methods only – a bare call would leave the old load running.</summary>
    [Theory]
    [InlineData("reload")]
    [InlineData("refresh")]
    [InlineData("setSorts")]
    [InlineData("create")]
    [InlineData("destroy")]
    public async Task The_bridges_own_calls_are_not_open_to_CallAsync(string call)
    {
        var grid = Bridge();
        await grid.LoadAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => grid.CallAsync(call));
    }
}
