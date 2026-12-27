namespace FerretSharp.UI.State;

/// <summary>
/// How much the app has open, for the hourly memory line of the log (R35, LM4 to LM7): what the memory is compared with.
/// Numbers only – a name of a connection, schema or table has no place in it.
/// </summary>
/// <param name="Windows">Main window, further windows and tabs in a window of their own.</param>
/// <param name="Connections">Open connections, also those in the background.</param>
/// <param name="Models">Those with a C# model loaded (each holds its own).</param>
/// <param name="Objects">Tables, views and PL/SQL units in the explorer lists of all connections.</param>
/// <param name="Workspaces">Open workspaces of all connections.</param>
/// <param name="Tabs">Their tabs.</param>
public sealed record AppCounts(int Windows, int Connections, int Models, int Objects, int Workspaces, int Tabs)
{
    /// <summary>On the UI thread only, as <see cref="AppWork"/>.</summary>
    public static AppCounts Of(ConnectionHub hub, AppWork work)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(work);
        var open = hub.Open;
        return new AppCounts(
            hub.Windows.Count + work.Satellites.Open.Count,
            open.Count,
            open.Count(s => s.Models.State.Mapping is not null),
            open.Sum(s => s.Active.Schema is { } schema ? schema.Tables.Count + schema.PlSqlObjects.Count : 0),
            work.Workspaces.Count,
            work.Workspaces.Sum(w => w.Tabs.Count));
    }
}

/// <summary>A running process as Windows lists it.</summary>
public readonly record struct ListedProcess(int Id, int ParentId, string Name);

/// <summary>Which processes a process started, directly or through others: the browser's renderers, the nodes of a build.</summary>
public static class ProcessTree
{
    /// <summary>
    /// Everything below <paramref name="root"/>, without itself. Windows keeps the id of a parent that has ended and gives ids
    /// out again: the list may hold circles (each process counts once), and a process may name one of ours as its parent that
    /// is younger than itself – with the desktop below it, that was every program the user runs (code review of R35).
    /// </summary>
    /// <param name="startedAt">When a process started; null if that cannot be read – ours always can, so it is not one of them.</param>
    public static IReadOnlyList<ListedProcess> Below(int root, IReadOnlyCollection<ListedProcess> all, Func<int, DateTimeOffset?> startedAt)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(startedAt);
        var children = all.ToLookup(p => p.ParentId);
        var seen = new HashSet<int> { root };
        var found = new List<ListedProcess>();
        var pending = new Queue<(int Id, DateTimeOffset? Started)>([(root, startedAt(root))]);
        while (pending.TryDequeue(out var parent))
        {
            foreach (var child in children[parent.Id].Where(c => !seen.Contains(c.Id)))
            {
                if (startedAt(child.Id) is { } started && started >= parent.Started)
                {
                    seen.Add(child.Id);
                    found.Add(child);
                    pending.Enqueue((child.Id, started));
                }
            }
        }

        return found;
    }
}
