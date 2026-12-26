using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.Core.Tests.IO;

/// <summary>
/// Review 3.84.0 saved-state, GS13: a state file a backup held while the app started was taken for empty, and the first change wrote
/// that over it. It is read again before the next change; until then nothing is written.
/// </summary>
public sealed class HeldStateFileTests : IDisposable
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>One of the five: it loads, changes the entry of <c>0</c>, <c>1</c> or <c>2</c>, and says which it knows.</summary>
    private sealed record Store(Func<Task> LoadAsync, Func<int, Task> ChangeAsync, Func<string> Known);

    private Store Open(string kind)
    {
        var path = _folder.Combine(kind + ".json");
        Guid[] ids = [A, B, C];
        string Of(Func<int, bool> known) => string.Concat("012".Where(c => known(c - '0')));
        switch (kind)
        {
            case "groups":
                var groups = new ConnectionGroupState(path);
                return new(() => groups.LoadAsync(Ct), i => groups.SetCollapsedAsync("G" + i, true, Ct), () => Of(i => groups.IsCollapsed("G" + i)));
            case "recent":
                var recent = new RecentConnections(path);
                return new(() => recent.LoadAsync(Ct), i => recent.MarkUsedAsync(ids[i], Ct), () => Of(i => recent.LastUsed.ContainsKey(ids[i])));
            case "clones":
                var clones = new WorkClones(path);
                return new(() => clones.LoadAsync(Ct), i => clones.SetActiveAsync("G" + i, _folder.Path, Ct), () => Of(i => clones.ActiveFor("G" + i) is not null));
            case "scripts":
                var usage = new ScriptUsage(path);
                ScriptMatch Match(int i) => new(new ScriptEntry(new ScriptRoot(ScriptRootKind.General, _folder.Path), i + ".sql", null, [], [], default, 0), new ScriptTarget("id", "KUNDE", "ID"));
                return new(() => usage.LoadAsync(Ct), i => usage.UsedAsync(Match(i).Script, Ct),
                    () => Of(i => usage.Ordered([Match(9), Match(i)])[0].Script.Path == i + ".sql"));
            default:
                var layout = new WindowLayout(path);
                return new(() => layout.LoadAsync(Ct), i => layout.SaveAsync(null, [new WindowSlot(Guid.NewGuid(), null, [ids[i]])], [], null, Ct),
                    () => Of(i => layout.WindowOf(ids[i]) is not null));
        }
    }

    [Theory]
    [InlineData("groups")]
    [InlineData("recent")]
    [InlineData("clones")]
    [InlineData("scripts")]
    [InlineData("windows")]
    public async Task A_file_held_at_the_start_is_not_written_over(string kind)
    {
        var before = Open(kind);
        await before.LoadAsync();
        await before.ChangeAsync(0);

        var store = Open(kind);
        using (new FileStream(_folder.Combine(kind + ".json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await store.LoadAsync();
            Assert.Equal("", store.Known());
            await store.ChangeAsync(1);
            Assert.Equal("1", store.Known());
        }

        await store.ChangeAsync(2); // read again: what the file holds counts

        Assert.Contains("0", store.Known());
        Assert.Contains("2", store.Known());
        var after = Open(kind);
        await after.LoadAsync();
        Assert.Equal(store.Known(), after.Known());
    }
}
