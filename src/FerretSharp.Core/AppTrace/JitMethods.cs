namespace FerretSharp.Core.AppTrace;

/// <summary>A compiled method of the traced app: which one it is, and which instruction made it to which address.</summary>
/// <param name="Module">The module's id in the app (<see cref="JitMethods.ModulePath"/>).</param>
/// <param name="Resumes">The runtime's box that resumes an async method: what is below it on the stack did not call it.</param>
/// <param name="Map">Native offsets and their IL offsets, ascending; null if not kept or not known.</param>
public sealed record JitMethod(ulong Start, uint Size, long Module, int Token, bool Resumes, (int Native, int Il)[]? Map);

/// <summary>
/// The compiled methods of a traced app by address (WP-45): a call stack of EventPipe is only addresses. A method has
/// several, one per compilation (tiers); a new one at an address used before replaces it. Not thread-safe.
/// </summary>
public sealed class JitMethods
{
    private const int PageBits = 12;

    private readonly Dictionary<ulong, JitMethod> _byStart = [];
    private readonly Dictionary<ulong, List<JitMethod>> _byPage = [];
    private readonly Dictionary<long, string> _modules = [];

    public int Count => _byStart.Count;

    public void AddModule(long id, string path) => _modules[id] = path;

    /// <summary>The file of a module; empty for code generated at run time and for unknown modules.</summary>
    public string ModulePath(long id) => _modules.GetValueOrDefault(id, "");

    public bool Contains(ulong start) => _byStart.ContainsKey(start);

    public void Add(JitMethod method)
    {
        if (_byStart.Remove(method.Start, out var old))
        {
            ForPages(old, list => list.Remove(old));
        }

        _byStart[method.Start] = method;
        ForPages(method, list => list.Add(method));
    }

    /// <summary>Adds the map of the method compiled to this address; nothing if it is not known.</summary>
    public void SetMap(ulong start, (int Native, int Il)[] map)
    {
        if (_byStart.TryGetValue(start, out var method))
        {
            Add(method with { Map = map });
        }
    }

    /// <summary>
    /// The method of a return address and the IL offset of the call (-1 if unknown): the address is the instruction after
    /// the call, so the one before it is looked up – else a call at the end of a statement would name the next one.
    /// </summary>
    public (JitMethod Method, int IlOffset)? Find(ulong returnAddress)
    {
        var address = returnAddress - 1;
        if (returnAddress == 0 || !_byPage.TryGetValue(address >> PageBits, out var list))
        {
            return null;
        }

        foreach (var method in list)
        {
            if (address >= method.Start && address - method.Start < method.Size)
            {
                return (method, IlOffset(method.Map, (int)(address - method.Start)));
            }
        }

        return null;
    }

    /// <summary>The map sorted and without the entries that name no instruction (prolog, epilog: negative IL offsets).</summary>
    public static (int Native, int Il)[] Map(IEnumerable<(int Native, int Il)> entries) => [.. entries.Where(e => e.Il >= 0).OrderBy(e => e.Native)];

    private static int IlOffset((int Native, int Il)[]? map, int native)
    {
        var il = -1;
        foreach (var entry in map ?? [])
        {
            if (entry.Native > native)
            {
                break;
            }

            il = entry.Il;
        }

        return il;
    }

    private void ForPages(JitMethod method, Action<List<JitMethod>> action)
    {
        var last = (method.Start + Math.Max(method.Size, 1) - 1) >> PageBits;
        for (var page = method.Start >> PageBits; page <= last; page++)
        {
            if (!_byPage.TryGetValue(page, out var list))
            {
                _byPage[page] = list = [];
            }

            action(list);
        }
    }
}
