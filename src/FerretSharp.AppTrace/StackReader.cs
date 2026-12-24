using FerretSharp.Core.AppTrace;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using Microsoft.Extensions.Logging;

namespace FerretSharp.AppTrace;

/// <summary>
/// Turns the call stacks of one trace into places in the app's code (WP-45): collects the app's compiled methods – those
/// compiled before from the <see cref="MethodRundown"/>, later ones as they come – and resolves each distinct stack once.
/// Stacks seen before the rundown is through wait for it. Methods come in on two threads, everything runs under one lock.
/// </summary>
internal sealed class StackReader(ILogger logger) : IDisposable
{
    /// <summary>Distinct stacks kept before starting over; <see cref="TraceLog"/> would keep every stack it ever saw.</summary>
    private const int MaxStacks = 5_000;

    private readonly Lock _lock = new();
    private readonly JitMethods _methods = new();
    private readonly AppCode _code = new();
    private readonly Dictionary<CallStackIndex, CallStack> _stacks = [];
    private readonly List<(CallStack Stack, ulong[] Addresses)> _waiting = [];

    /// <summary>The method last compiled per thread: its map follows on the same thread.</summary>
    private readonly Dictionary<int, (long Id, ulong Start)> _compiled = [];
    private bool _ready;
    private bool _disposed;

    /// <summary>Follows the methods and modules the app loads from now on.</summary>
    public void Follow(TraceEventDispatcher source)
    {
        source.Clr.LoaderModuleLoad += AddModule;
        source.Clr.MethodLoadVerbose += m =>
        {
            lock (_lock)
            {
                _methods.Add(Method(m, null));
                _compiled[m.ThreadID] = (m.MethodID, m.MethodStartAddress);
            }
        };
        source.Clr.MethodILToNativeMap += m =>
        {
            lock (_lock)
            {
                if (_compiled.Remove(m.ThreadID, out var method) && method.Id == m.MethodID)
                {
                    _methods.SetMap(method.Start, Map(m));
                }
            }
        };
    }

    public void AddModule(ModuleLoadUnloadTraceData module)
    {
        lock (_lock)
        {
            _methods.AddModule(module.ModuleID, module.ModuleILPath);
        }
    }

    /// <summary>Adds a method of the rundown; one compiled since then at the same address stays.</summary>
    public void AddCompiled(MethodLoadUnloadVerboseTraceData method, (int Native, int Il)[]? map)
    {
        lock (_lock)
        {
            if (!_methods.Contains(method.MethodStartAddress))
            {
                _methods.Add(Method(method, map));
            }
        }
    }

    /// <summary>The stack of an event being dispatched; null if it has none.</summary>
    public CallStack? StackOf(TraceEvent e, TraceLog log)
    {
        var index = e.CallStackIndex();
        if (index == CallStackIndex.Invalid)
        {
            return null;
        }

        lock (_lock)
        {
            if (_stacks.TryGetValue(index, out var known))
            {
                return known;
            }

            var addresses = new List<ulong>();
            for (var frame = e.CallStack(); frame is not null; frame = frame.Caller)
            {
                addresses.Add(frame.CodeAddress.Address);
            }

            if (_stacks.Count >= MaxStacks)
            {
                _stacks.Clear();
                log.TrimLiveSessionState(); // its indexes start anew
                index = CallStackIndex.Invalid;
            }

            var stack = new CallStack();
            if (index != CallStackIndex.Invalid)
            {
                _stacks[index] = stack;
            }

            if (_ready)
            {
                stack.Resolve(Read(addresses));
            }
            else
            {
                _waiting.Add((stack, [.. addresses]));
            }

            return stack;
        }
    }

    /// <summary>The methods compiled before are in, or will not come: resolves what waited for them.</summary>
    public void Ready()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _ready = true;
            foreach (var (stack, addresses) in _waiting)
            {
                stack.Resolve(Read(addresses));
            }

            _waiting.Clear();
        }
    }

    public static (int Native, int Il)[] Map(MethodILToNativeMapTraceData map) =>
        JitMethods.Map(Enumerable.Range(0, map.CountOfMapEntries).Select(i => (map.NativeOffset(i), map.ILOffset(i))));

    /// <summary>
    /// Unknown addresses are left out: a few methods of .NET itself are in no rundown (spike), code of the app is – unless
    /// the rundown failed, then the page says that places may be missing.
    /// </summary>
    private StackCode Read(IEnumerable<ulong> addresses)
    {
        try
        {
            return _code.Read(addresses.Select(a => _methods.Find(a)).OfType<(JitMethod Method, int IlOffset)>()
                .Select(m => (_methods.ModulePath(m.Method.Module), m.Method, m.IlOffset)));
        }
        catch (Exception ex)
        {
            // Whatever a foreign process names as its modules: a place less, never the end of the trace.
            logger.LogWarning(ex, "Resolving a call stack failed");
            return StackCode.Continuation;
        }
    }

    private static JitMethod Method(MethodLoadUnloadVerboseTraceData method, (int Native, int Il)[]? map) =>
        new(method.MethodStartAddress, (uint)method.MethodSize, method.ModuleID, method.MethodToken,
            method.MethodNamespace.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal)
            && method.MethodNamespace.Contains("StateMachineBox", StringComparison.Ordinal), map);

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _code.Dispose();
        }
    }
}
