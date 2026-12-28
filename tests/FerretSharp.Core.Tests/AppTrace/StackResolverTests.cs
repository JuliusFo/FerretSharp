using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.Core.Tests.AppTrace;

/// <summary>WP-45: stacks as addresses, before and after the app has listed its methods, and after the end of the trace.</summary>
public sealed class StackResolverTests
{
    private const int OwnMethod = 0x1000;
    private static readonly string Tests = typeof(StackResolverTests).Assembly.Location;

    private readonly List<Exception> _failed = [];
    private readonly StackResolver _resolver;

    public StackResolverTests()
    {
        _resolver = new StackResolver(_failed.Add);
        _resolver.AddModule(1, Tests);
    }

    private static JitMethod Method(string name, ulong start = OwnMethod) =>
        new(start, 0x40, 1, typeof(StackResolverTests).GetMethod(name)!.MetadataToken, false, null);

    private static string? Place(CallStack stack) => stack.Code!.Frames.FirstOrDefault()?.Method;

    [Fact]
    public void A_stack_waits_for_the_listed_methods_and_later_ones_are_resolved_at_once()
    {
        var early = _resolver.Resolve([OwnMethod + 5]);
        Assert.Null(early.Code);

        _resolver.AddListed(Method(nameof(A_stack_waits_for_the_listed_methods_and_later_ones_are_resolved_at_once)));
        _resolver.Ready(complete: true);

        Assert.Equal(nameof(A_stack_waits_for_the_listed_methods_and_later_ones_are_resolved_at_once), Place(early));
        Assert.Equal(Place(early), Place(_resolver.Resolve([0x9999, OwnMethod + 5]))); // an address of .NET itself is skipped
        Assert.Empty(_failed);
    }

    [Fact]
    public void A_method_compiled_since_stays_over_the_listed_one_at_its_address()
    {
        _resolver.Add(Method(nameof(A_method_compiled_since_stays_over_the_listed_one_at_its_address)));
        _resolver.AddListed(Method(nameof(Without_the_listed_methods_an_unknown_address_leaves_no_place)));
        _resolver.Ready(complete: true);

        Assert.Equal(nameof(A_method_compiled_since_stays_over_the_listed_one_at_its_address), Place(_resolver.Resolve([OwnMethod + 5])));
    }

    [Fact]
    public void Without_the_listed_methods_an_unknown_address_leaves_no_place()
    {
        _resolver.Add(Method(nameof(Without_the_listed_methods_an_unknown_address_leaves_no_place)));
        var early = _resolver.Resolve([0x9999, OwnMethod + 5]);
        _resolver.Ready(complete: false);

        Assert.Same(StackCode.Unknown, early.Code);
        Assert.NotNull(Place(_resolver.Resolve([OwnMethod + 5]))); // nothing unknown before it
    }

    /// <summary>Code review: read after the files were freed, the metadata ended the whole process.</summary>
    [Fact]
    public void After_the_end_of_the_trace_nothing_is_read_any_more()
    {
        _resolver.Add(Method(nameof(After_the_end_of_the_trace_nothing_is_read_any_more)));
        _resolver.Ready(complete: true);
        Assert.NotNull(Place(_resolver.Resolve([OwnMethod + 5]))); // the assembly is open now

        _resolver.Dispose();

        Assert.Same(StackCode.Unknown, _resolver.Resolve([OwnMethod + 5]).Code);
        using var assembly = AssemblyMethods.TryOpen(Tests)!;
        assembly.Dispose();
        Assert.Throws<ObjectDisposedException>(() => assembly.Find(0x06000001, 0));
    }
}
