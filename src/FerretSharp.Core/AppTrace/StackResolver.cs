namespace FerretSharp.Core.AppTrace;

/// <summary>
/// Resolves call stacks, given as addresses, to places in the app's code (WP-45). Stacks that come before the app has listed
/// the methods it had compiled wait for that (<see cref="Ready"/>). Methods and stacks come in on different threads:
/// everything runs under one lock.
/// </summary>
/// <param name="failed">Told about a stack that could not be resolved; it then has no place.</param>
public sealed class StackResolver(Action<Exception>? failed = null) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly JitMethods _methods = new();
    private readonly AppCode _code = new();
    private readonly List<(CallStack Stack, IReadOnlyList<ulong> Addresses)> _waiting = [];
    private bool _ready;

    /// <summary>The app's methods compiled before are known: an unknown address is one of .NET itself, not the app's.</summary>
    private bool _complete;
    private bool _disposed;

    public void AddModule(long id, string path)
    {
        lock (_lock)
        {
            _methods.AddModule(id, path);
        }
    }

    /// <summary>A method compiled while the trace runs: replaces one at the same address.</summary>
    public void Add(JitMethod method)
    {
        lock (_lock)
        {
            _methods.Add(method);
        }
    }

    /// <summary>A method compiled before: one compiled since at the same address stays.</summary>
    public void AddListed(JitMethod method)
    {
        lock (_lock)
        {
            if (!_methods.Contains(method.Start))
            {
                _methods.Add(method);
            }
        }
    }

    public void SetMap(ulong start, (int Native, int Il)[] map)
    {
        lock (_lock)
        {
            _methods.SetMap(start, map);
        }
    }

    /// <summary>The stack with these return addresses, the innermost first; resolved at once if the methods are known.</summary>
    public CallStack Resolve(IReadOnlyList<ulong> addresses)
    {
        var stack = new CallStack();
        lock (_lock)
        {
            if (_disposed)
            {
                stack.Resolve(StackCode.Unknown);
            }
            else if (_ready)
            {
                stack.Resolve(Read(addresses));
            }
            else
            {
                _waiting.Add((stack, addresses));
            }
        }

        return stack;
    }

    /// <summary>The methods compiled before are in, or will not come: resolves what waited for them.</summary>
    /// <param name="complete">False if they will not come: a stack with an unknown method may then miss one of the app's.</param>
    public void Ready(bool complete)
    {
        lock (_lock)
        {
            (_ready, _complete) = (true, complete);
            foreach (var (stack, addresses) in _waiting)
            {
                stack.Resolve(_disposed ? StackCode.Unknown : Read(addresses));
            }

            _waiting.Clear();
        }
    }

    private StackCode Read(IReadOnlyList<ulong> addresses)
    {
        try
        {
            return _code.Read(Known(addresses), _complete);
        }
        catch (Exception ex)
        {
            // Whatever a foreign process names as its modules: a place less, never the end of the trace.
            failed?.Invoke(ex);
            return StackCode.Unknown;
        }
    }

    private IEnumerable<(string ModulePath, JitMethod Method, int IlOffset)?> Known(IReadOnlyList<ulong> addresses)
    {
        foreach (var address in addresses)
        {
            yield return _methods.Find(address) is var (method, ilOffset) ? (_methods.ModulePath(method.Module), method, ilOffset) : null;
        }
    }

    /// <summary>Ends the reading of the app's files; a stack that comes later has no place.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _code.Dispose();
        }
    }
}
