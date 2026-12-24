using FerretSharp.Core.AppTrace;

namespace FerretSharp.Core.Tests.AppTrace;

/// <summary>WP-45: the places in the app's code that sent a statement – event sequences as seen in the spike.</summary>
public sealed class StatementCallerTests
{
    private const string Orders = "SELECT * FROM \"ORDERS\"";
    private const string Lines = "SELECT * FROM \"LINES\"";

    private readonly StatementRecording _recording = new();
    private int _ids;

    private static CallStack Stack(params (string Method, int Line)[] frames)
    {
        var stack = new CallStack();
        stack.Resolve(frames.Length == 0 ? StackCode.Continuation : new StackCode([.. frames.Select(f => new CodeFrame("Shop.Orders", f.Method, "Orders.cs", f.Line))], false));
        return stack;
    }

    private void Raise(string name, CallStack? stack, string context, string? id = null) =>
        _recording.Apply(new EfEvent(name, new Dictionary<string, string> { [EfEvents.Context] = context, [EfEvents.CommandId] = id ?? "" }, DateTimeOffset.UtcNow, stack));

    /// <summary>A command as EF raises it: executing on its own stack, then executed (with an async driver without a caller).</summary>
    private void Run(string text, CallStack? stack, string context = "c:0", bool error = false)
    {
        var id = $"cmd-{++_ids}";
        Raise(EfEvents.CommandExecuting, stack, context, id);
        _recording.Apply(new EfEvent(error ? EfEvents.CommandError : EfEvents.CommandExecuted, new Dictionary<string, string>
        {
            [EfEvents.Text] = text, [EfEvents.Source] = "LinqQuery", [EfEvents.Method] = "ExecuteReader", [EfEvents.Duration] = "00:00:00.001",
            [EfEvents.Context] = context, [EfEvents.CommandId] = id,
        }, DateTimeOffset.UtcNow, Stack()));
    }

    private StatementTotals Of(string text) => Assert.Single(_recording.Snapshot().Statements, s => s.Text == text);

    private IEnumerable<(string Methods, int Count)> Callers(string text) =>
        Of(text).Callers.Select(c => (string.Join(" < ", c.Frames.Select(f => $"{f.Method}:{f.Line}")), c.Count));

    [Fact]
    public void Every_place_is_listed_with_its_count_and_callers_of_one_repository_stay_apart()
    {
        Run(Orders, Stack(("Load", 5), ("Export", 30)));
        for (var i = 0; i < 3; i++)
        {
            Run(Orders, Stack(("Load", 5), ("GetOpen", 142)));
        }

        Run(Orders, Stack(("Load", 5), ("GetOpen", 142)), error: true); // failed: sent all the same
        Run(Lines, Stack(("Print", 9)));

        Assert.Equal([("Load:5 < GetOpen:142", 4), ("Load:5 < Export:30", 1)], Callers(Orders));
        Assert.Equal(0, Of(Orders).UnknownCallers);
        Assert.Equal([("Print:9", 1)], Callers(Lines));
    }

    /// <summary>The spike's rule: with Oracle, the stack of an async command continues what an event before it started.</summary>
    [Fact]
    public void A_command_without_a_caller_takes_the_last_one_of_its_context()
    {
        Raise(EfEvents.ConnectionOpening, Stack(("GetOpen", 142)), "a:0");
        Raise(EfEvents.SaveChangesStarting, Stack(("Save", 7)), "b:0");
        Run(Orders, Stack(), "a:0");
        Run(Orders, Stack(), "a:0"); // the second query of a split query
        Run(Orders, Stack(), "b:0");
        Run(Orders, Stack(), "c:0"); // attached in the middle of it

        Assert.Equal([("GetOpen:142", 2), ("Save:7", 1)], Callers(Orders));
        Assert.Equal(1, Of(Orders).UnknownCallers);

        // In a transaction the connection is open already: the command's own caller wins over the opening before it.
        Run(Lines, Stack(("Update", 77)), "a:0");
        Assert.Equal([("Update:77", 1)], Callers(Lines));
    }

    [Fact]
    public void A_statement_a_library_sends_by_itself_is_not_put_on_the_last_place_of_the_context()
    {
        var foreign = new CallStack();
        foreign.Resolve(StackCode.Foreign);
        Raise(EfEvents.ConnectionOpening, Stack(("GetOpen", 142)), "a:0");
        Raise(EfEvents.ConnectionOpening, foreign, "a:0");

        Run(Orders, Stack(), "a:0");

        Assert.Empty(Of(Orders).Callers);
        Assert.Equal(1, Of(Orders).UnknownCallers);
    }

    [Fact]
    public void Statements_show_at_once_and_their_places_once_the_methods_are_read()
    {
        var (opening, command) = (new CallStack(), new CallStack());
        Raise(EfEvents.ConnectionOpening, opening, "a:0");
        Run(Orders, command, "a:0");
        Assert.Equal(1, Of(Orders).Count);
        Assert.Empty(Of(Orders).Callers);
        Assert.Equal(CallerReading.Reading, _recording.Snapshot().CallerReading);
        var version = _recording.Version;

        command.Resolve(StackCode.Continuation);
        opening.Resolve(new StackCode([new CodeFrame("Shop.Orders", "GetOpen", null, null)], false));
        Raise(EfEvents.MethodsRead, null, "");

        Assert.True(_recording.Version > version);
        Assert.Equal([("GetOpen:", 1)], Callers(Orders));
        Assert.Equal(CallerReading.Ready, _recording.Snapshot().CallerReading);
        Raise(EfEvents.MethodsMissing, null, "");
        Assert.Equal(CallerReading.Partial, _recording.Snapshot().CallerReading);
    }

    /// <summary>Code review: from the ninth command waiting behind each other on, the place was lost – also after the methods were read.</summary>
    [Fact]
    public void Many_batches_of_one_save_keep_its_place_while_the_methods_are_read()
    {
        var waiting = new List<CallStack>();
        CallStack Unresolved()
        {
            waiting.Add(new CallStack());
            return waiting[^1];
        }

        Raise(EfEvents.SaveChangesStarting, Unresolved(), "a:0");
        for (var i = 0; i < 20; i++)
        {
            Run(Orders, Unresolved(), "a:0");
        }

        waiting[0].Resolve(new StackCode([new CodeFrame("Shop.Orders", "Save", "Orders.cs", 7)], false));
        waiting.Skip(1).ToList().ForEach(s => s.Resolve(StackCode.Continuation));
        Raise(EfEvents.MethodsRead, null, "");
        for (var i = 0; i < 20; i++)
        {
            Run(Orders, Stack(), "a:0");
        }

        Assert.Equal([("Save:7", 40)], Callers(Orders));
    }

    /// <summary>
    /// Second pass of the code review: attached in the middle of a large save, no command has a caller, and each one walked the
    /// whole chain to its start (20,000 commands: 0.7 s under the recording's lock). Linear, a million steps are nothing.
    /// </summary>
    [Fact]
    public void A_long_chain_without_a_caller_is_walked_once()
    {
        var stacks = Enumerable.Range(0, 200_000).Select(_ => new CallStack()).ToList();
        CallSite? last = null;
        var sites = stacks.Select(s => last = new CallSite(s, last)).ToList();
        stacks.ForEach(s => s.Resolve(StackCode.Continuation));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.All(sites, s => Assert.Empty(s.Frames!));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}"); // quadratic: over a minute
    }

    [Fact]
    public void A_trace_that_ends_while_the_methods_are_read_does_not_go_on_reading()
    {
        Run(Orders, new CallStack(), "a:0");

        Assert.True(_recording.End());

        Assert.Equal(CallerReading.Partial, _recording.Snapshot().CallerReading);
        Assert.False(_recording.End()); // nothing new
    }

    [Fact]
    public void Callers_are_followed_through_a_pause_and_a_reset()
    {
        _recording.Paused = true;
        Raise(EfEvents.ConnectionOpening, Stack(("GetOpen", 142)), "a:0");
        Run(Orders, Stack(), "a:0");
        _recording.Paused = false;
        Run(Orders, Stack(), "a:0");
        Assert.Equal([("GetOpen:142", 1)], Callers(Orders));

        _recording.Reset();
        Run(Orders, Stack(), "a:0");
        Assert.Equal([("GetOpen:142", 1)], Callers(Orders));
    }

    [Fact]
    public void Too_many_places_of_one_statement_count_as_unknown()
    {
        for (var i = 0; i < CallerCounts.MaxCallers + 5; i++)
        {
            Run(Orders, Stack(("Generated", i)));
        }

        Assert.Equal(CallerCounts.MaxCallers, Of(Orders).Callers.Count);
        Assert.Equal(5, Of(Orders).UnknownCallers);
    }
}
