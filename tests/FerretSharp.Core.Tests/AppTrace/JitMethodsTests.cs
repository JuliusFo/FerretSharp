using FerretSharp.Core.AppTrace;

namespace FerretSharp.Core.Tests.AppTrace;

/// <summary>WP-45: from the addresses of a stack to methods and IL offsets.</summary>
public sealed class JitMethodsTests
{
    private readonly JitMethods _methods = new();

    [Fact]
    public void A_return_address_finds_the_call_before_it()
    {
        // Calls at native 0x10–0x15 (IL 8) and from 0x15 on the next statement (IL 13): the call returns to 0x15.
        _methods.Add(new JitMethod(0x1000, 0x40, 1, 7, false, JitMethods.Map([(0x15, 13), (0x10, 8), (0, -2), (0x3E, -3)])));

        Assert.Equal((7, 8), Found(0x1015));
        Assert.Equal((7, 13), Found(0x1016));
        Assert.Equal((7, -1), Found(0x1004)); // the prolog: no instruction
        Assert.Equal((7, 13), Found(0x1040)); // a call at the very end returns behind the method
        Assert.Null(_methods.Find(0x1000)); // the instruction before is another method's
        Assert.Null(_methods.Find(0x1041));
        Assert.Null(_methods.Find(0));
    }

    [Fact]
    public void Large_methods_span_pages_and_a_method_at_a_used_address_replaces_the_old_one()
    {
        _methods.Add(new JitMethod(0x1F00, 0x3000, 1, 7, false, null));
        Assert.Equal((7, -1), Found(0x4E00));

        _methods.Add(new JitMethod(0x1F00, 0x10, 1, 8, false, null));

        Assert.Null(_methods.Find(0x4E00));
        Assert.Equal((8, -1), Found(0x1F08));
        _methods.SetMap(0x1F00, [(0, 3)]);
        _methods.SetMap(0x9999, [(0, 3)]); // not known: nothing
        Assert.Equal((8, 3), Found(0x1F08));
        Assert.Equal(1, _methods.Count);
    }

    private (int Token, int Il)? Found(ulong address) => _methods.Find(address) is { } found ? (found.Method.Token, found.IlOffset) : null;
}
