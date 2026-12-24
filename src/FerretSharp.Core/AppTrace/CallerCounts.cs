namespace FerretSharp.Core.AppTrace;

/// <summary>
/// The places that sent one statement and how often (WP-45). Counted by the whole chain shown, so two callers of the same
/// repository stay apart. Not thread-safe: <see cref="StatementRecording"/> holds its lock.
/// </summary>
internal sealed class CallerCounts
{
    /// <summary>Different places kept per statement; further ones only count as unknown.</summary>
    public const int MaxCallers = 100;

    /// <summary>Runs waiting for their stack to be resolved, at most (only until the methods are read after attaching).</summary>
    private const int MaxWaiting = 2_000;

    private readonly Dictionary<string, (IReadOnlyList<CodeFrame> Frames, int Count)> _callers = new(StringComparer.Ordinal);
    private readonly List<CallSite> _waiting = [];
    private IReadOnlyList<StatementCaller>? _list = [];

    public void Add(CallSite site)
    {
        if (site.Frames is { } frames)
        {
            Count(frames);
        }
        else if (_waiting.Count < MaxWaiting)
        {
            _waiting.Add(site);
        }
    }

    /// <summary>The places, the most frequent first; runs without a known place are not in it.</summary>
    public IReadOnlyList<StatementCaller> List()
    {
        if (_waiting.Count > 0)
        {
            _waiting.RemoveAll(site =>
            {
                if (site.Frames is not { } frames)
                {
                    return false;
                }

                Count(frames);
                return true;
            });
        }

        return _list ??= [.. _callers.Values.OrderByDescending(c => c.Count).ThenBy(c => c.Frames[0].Type, StringComparer.Ordinal)
            .ThenBy(c => c.Frames[0].Line).Select(c => new StatementCaller(c.Frames, c.Count))];
    }

    private void Count(IReadOnlyList<CodeFrame> frames)
    {
        if (frames.Count == 0)
        {
            return;
        }

        var key = string.Join('\n', frames.Select(f => $"{f.Type}|{f.Method}|{f.Document}|{f.Line}"));
        if (_callers.TryGetValue(key, out var known))
        {
            _callers[key] = (known.Frames, known.Count + 1);
        }
        else if (_callers.Count < MaxCallers)
        {
            _callers[key] = (frames, 1);
        }

        _list = null;
    }
}
