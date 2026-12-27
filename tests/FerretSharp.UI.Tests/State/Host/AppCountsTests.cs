using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The hourly memory line (R35, LM4 to LM7): what is open, and which processes belong to the app.</summary>
public sealed class AppCountsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    [Fact]
    public async Task Counts_what_is_open_in_all_connections_also_in_the_background()
    {
        var before = AppCounts.Of(_app.Hub, _app.Shell.Work);
        Assert.Equal((1, 0, 0, 0), (before.Windows, before.Connections, before.Objects, before.Tabs));

        var first = await _app.OpenAsync(TestApp.Profile("Kasse", ConnectionKind.Dev));
        _app.Shell.OpenTable(TestApp.Kunden);
        var second = await _app.OpenAsync(TestApp.Profile("ERP", ConnectionKind.Test));

        var counts = AppCounts.Of(_app.Hub, _app.Shell.Work);

        Assert.Equal((1, 2, 0), (counts.Windows, counts.Connections, counts.Models));
        Assert.Equal(new[] { first, second }.Sum(s => s.Active.Schema!.Tables.Count + s.Active.Schema.PlSqlObjects.Count), counts.Objects);
        Assert.True(counts.Objects >= 2, "a table in each");
        Assert.Equal((2, 1), (counts.Workspaces, counts.Tabs));
    }

    /// <summary>The browser's renderers are its children, not the app's; another app's WebView2 is not counted.</summary>
    [Fact]
    public void The_processes_of_the_app_are_those_below_it_at_any_depth()
    {
        ListedProcess[] all =
        [
            new(0, 0, "[System Process]"), new(10, 4, "FerretSharp.exe"), new(11, 10, "msedgewebview2.exe"), new(12, 11, "msedgewebview2.exe"),
            new(13, 10, "dotnet.exe"), new(14, 13, "dotnet.exe"), new(20, 4, "Other.exe"), new(21, 20, "msedgewebview2.exe"),
        ];

        Assert.Equal([11, 12, 13, 14], ProcessTree.Below(10, all, StartedInOrder).Select(p => p.Id).Order());
    }

    private static readonly DateTimeOffset Boot = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    /// <summary>The higher the id, the later it started.</summary>
    private static DateTimeOffset? StartedInOrder(int id) => Boot.AddMinutes(id);

    /// <summary>
    /// The desktop names a parent that has long ended, and one of ours got its id: what the user runs is not ours (code review
    /// of R35). Nor is a process whose start cannot be read, but one started in the same moment as its parent is.
    /// </summary>
    [Fact]
    public void A_process_older_than_its_parent_is_not_below_it()
    {
        ListedProcess[] all =
        [
            new(10, 4, "FerretSharp.exe"), new(11, 10, "msedgewebview2.exe"), new(5, 11, "explorer.exe"), new(30, 5, "Teams.exe"),
            new(31, 30, "msedgewebview2.exe"), new(40, 10, "System"), new(41, 11, "msedgewebview2.exe"),
        ];

        var below = ProcessTree.Below(10, all, id => id == 40 ? null : id == 41 ? StartedInOrder(11) : StartedInOrder(id));

        Assert.Equal([11, 41], below.Select(p => p.Id).Order());
    }

    /// <summary>Windows gives the id of an ended parent out again: the app may seem to be below its own child.</summary>
    [Fact]
    public void A_circle_of_reused_ids_ends()
    {
        ListedProcess[] all = [new(10, 12, "FerretSharp.exe"), new(11, 10, "a.exe"), new(12, 11, "b.exe")];

        Assert.Equal([11, 12], ProcessTree.Below(10, all, _ => Boot).Select(p => p.Id).Order());
    }
}
