using FerretSharp.Core.AppTrace;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace FerretSharp.AppTrace;

/// <summary>
/// Takes the call stacks and the compiled methods of one trace out of TraceEvent (WP-45); what they mean is the
/// <see cref="StackResolver"/>'s. Each distinct stack is resolved once. Runs on the thread that reads the trace; the resolver
/// is shared with the <see cref="MethodRundown"/>.
/// </summary>
/// <param name="maxStacks">Distinct stacks kept before starting over; <see cref="TraceLog"/> would keep every stack it ever saw.</param>
internal sealed class StackReader(StackResolver resolver, int maxStacks)
{
    private readonly Dictionary<CallStackIndex, CallStack> _stacks = [];

    /// <summary>The method last compiled per thread: its map follows on the same thread.</summary>
    private readonly Dictionary<int, (long Id, ulong Start)> _compiled = [];

    /// <summary>Follows the methods and modules the app loads from now on.</summary>
    public void Follow(TraceEventDispatcher source)
    {
        source.Clr.LoaderModuleLoad += m => resolver.AddModule(m.ModuleID, m.ModuleILPath);
        source.Clr.MethodLoadVerbose += m =>
        {
            resolver.Add(Method(m, null));
            _compiled[m.ThreadID] = (m.MethodID, m.MethodStartAddress);
        };
        source.Clr.MethodILToNativeMap += m =>
        {
            if (_compiled.Remove(m.ThreadID, out var method) && method.Id == m.MethodID)
            {
                resolver.SetMap(method.Start, Map(m));
            }
        };
    }

    /// <summary>The stack of the event being dispatched; null if it has none.</summary>
    public CallStack? StackOf(TraceEvent e, TraceLog log)
    {
        var index = e.CallStackIndex();
        if (index == CallStackIndex.Invalid)
        {
            return null;
        }

        if (_stacks.TryGetValue(index, out var known))
        {
            return known;
        }

        var addresses = new List<ulong>();
        for (var frame = e.CallStack(); frame is not null; frame = frame.Caller)
        {
            addresses.Add(frame.CodeAddress.Address);
        }

        var stack = resolver.Resolve(addresses);
        if (_stacks.Count < maxStacks)
        {
            _stacks[index] = stack;
        }
        else
        {
            _stacks.Clear();
            log.TrimLiveSessionState(); // its indexes start anew, also this one
        }

        return stack;
    }

    public static (int Native, int Il)[] Map(MethodILToNativeMapTraceData map) =>
        JitMethods.Map(Enumerable.Range(0, map.CountOfMapEntries).Select(i => (map.NativeOffset(i), map.ILOffset(i))));

    public static JitMethod Method(MethodLoadUnloadVerboseTraceData method, (int Native, int Il)[]? map) =>
        new(method.MethodStartAddress, (uint)method.MethodSize, method.ModuleID, method.MethodToken,
            method.MethodNamespace.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal)
            && method.MethodNamespace.Contains("StateMachineBox", StringComparison.Ordinal), map);
}
