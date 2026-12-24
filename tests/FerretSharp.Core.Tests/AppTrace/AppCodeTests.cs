using System.Diagnostics;
using System.Runtime.CompilerServices;
using FerretSharp.Core.AppTrace;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.AppTrace;

/// <summary>
/// WP-45: the app's own methods on a call stack – read from this test assembly, whose real stacks .NET itself names with
/// token, IL offset and line to compare with.
/// </summary>
public sealed class AppCodeTests : IDisposable
{
    private static readonly string Tests = typeof(AppCodeTests).Assembly.Location;
    private const string Type = "FerretSharp.Core.Tests.AppTrace.AppCodeTests";

    private readonly AppCode _code = new();

    public void Dispose() => _code.Dispose();

    private static (string, JitMethod, int) Frame(string path, int token = 0, int il = -1, bool resumes = false) =>
        (path, new JitMethod(0, 1, 0, token, resumes, null), il);

    /// <summary>The own frames of the running stack as the trace would deliver them.</summary>
    private static List<(string, JitMethod, int)> Here([CallerLineNumber] int line = 0)
    {
        _ = line;
        return [.. new StackTrace(1, false).GetFrames().Select(f => (f.GetMethod(), f.GetILOffset()))
            .Where(f => f.Item1?.DeclaringType?.FullName?.StartsWith(Type, StringComparison.Ordinal) == true)
            .Select(f => Frame(Tests, f.Item1!.MetadataToken, f.Item2))];
    }

    private static int Line([CallerLineNumber] int line = 0) => line;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (List<(string, JitMethod, int)> Stack, int Line) Repository() => (Here(), Line());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (List<(string, JitMethod, int)> Stack, int Line, int Caller) Service()
    {
        var (stack, line) = Repository(); var caller = Line();
        return (stack, line, caller);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(List<(string, JitMethod, int)> Stack, int Line)> LambdaInAsync()
    {
        await Task.Yield();
        return new[] { 1 }.Select(_ => (Here(), Line())).Single();
    }

    [Fact]
    public async Task Methods_are_named_as_written_with_the_line_of_the_call_and_their_callers()
    {
        var (stack, line, caller) = Service();

        var code = _code.Read(stack);

        Assert.False(code.Continues);
        Assert.Equal([(Type, "Repository", (int?)line), (Type, "Service", caller)], code.Frames.Take(2).Select(f => (f.Type, f.Method, f.Line)));
        Assert.EndsWith("AppCodeTests.cs", code.Frames[0].Document);
        Assert.Equal(StackCode.MaxFrames, code.Frames.Count); // this test is the third

        // A lambda in an async method: one place, not three (lambda, state machine, the method starting it).
        var (lambda, lambdaLine) = await LambdaInAsync();
        var frame = _code.Read(lambda).Frames[0];
        Assert.Equal(("LambdaInAsync", (int?)lambdaLine), (frame.Method, frame.Line));
        Assert.DoesNotContain(_code.Read(lambda).Frames.Skip(1), f => f.Method == "LambdaInAsync");
    }

    [Fact]
    public void The_chain_ends_where_an_async_method_was_resumed()
    {
        var (stack, _, _) = Service();

        var code = _code.Read([stack[0], Frame("", resumes: true), stack[1]]);

        Assert.Equal(["Repository"], code.Frames.Select(f => f.Method)); // "Service" only woke it up
    }

    /// <summary>
    /// Without an own method: a stack of EF alone continues earlier work; a library that got there by itself was not called
    /// by the app (its statement must not go to the last place of the context), a resumed one may have been.
    /// </summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void A_stack_without_own_methods_continues_earlier_work_or_is_foreign(bool library, bool resumed, bool continues)
    {
        var folder = Path.GetDirectoryName(Tests)!;
        List<(string, JitMethod, int)> stack = [Frame(Path.Combine(folder, "Microsoft.EntityFrameworkCore.Relational.dll"))];
        if (library)
        {
            stack.Add(Frame(Path.Combine(folder, "Microsoft.AspNetCore.Identity.EntityFrameworkCore.dll")));
        }

        if (resumed)
        {
            stack.Add(Frame("", resumes: true));
            stack.Add(Service().Stack[0]);
        }

        var code = _code.Read(stack);

        Assert.Empty(code.Frames);
        Assert.Equal(continues, code.Continues);
    }

    [Fact]
    public void Projects_come_from_the_deps_json_and_without_one_from_the_pdb()
    {
        var folder = Path.GetDirectoryName(Tests)!;
        Assert.Equal(ModuleKind.Own, _code.KindOf(Tests));
        Assert.Equal(ModuleKind.Own, _code.KindOf(typeof(AppCode).Assembly.Location)); // a referenced project
        Assert.Equal(ModuleKind.Library, _code.KindOf(Path.Combine(folder, "NSubstitute.dll")));
        Assert.Equal(ModuleKind.Platform, _code.KindOf(typeof(string).Assembly.Location));
        Assert.Equal(ModuleKind.Platform, _code.KindOf(""));
        Assert.Equal(ModuleKind.Platform, _code.KindOf("DynamicProxyGenAssembly2")); // lazy-loading proxies

        using var bare = new TestFolder();
        File.WriteAllText(Path.Combine(bare.Path, "Shop.pdb"), "");
        Assert.Equal(ModuleKind.Own, _code.KindOf(Path.Combine(bare.Path, "Shop.dll")));
        Assert.Equal(ModuleKind.Library, _code.KindOf(Path.Combine(bare.Path, "Dapper.dll")));
    }

    [Fact]
    public void The_apps_own_SaveChanges_override_is_skipped_if_its_caller_is_known()
    {
        var saves = typeof(ShopContext).GetMethod(nameof(ShopContext.SaveChanges))!.MetadataToken;
        var unrelated = typeof(Archive).GetMethod(nameof(Archive.SaveChanges))!.MetadataToken;
        var caller = Service().Stack[0];

        Assert.Equal(["Repository"], _code.Read([Frame(Tests, saves), caller]).Frames.Select(f => f.Method));
        Assert.Equal(["SaveChanges"], _code.Read([Frame(Tests, saves)]).Frames.Select(f => f.Method)); // better than nothing
        Assert.Equal(["SaveChanges", "Repository"], _code.Read([Frame(Tests, unrelated), caller]).Frames.Select(f => f.Method)); // no DbContext
    }

    [Fact]
    public void A_missing_assembly_or_unknown_token_names_nothing()
    {
        using var folder = new TestFolder();
        File.WriteAllText(Path.Combine(folder.Path, "Gone.pdb"), "");

        Assert.Empty(_code.Read([Frame(Path.Combine(folder.Path, "Gone.dll"), 0x06000001)]).Frames);
        Assert.Empty(_code.Read([Frame(Tests, 0x06FFFFFF), Frame(Tests, 0)]).Frames);
    }

    private class CompanyDbContext
    {
    }

    private sealed class ShopContext : CompanyDbContext
    {
        public int SaveChanges() => 1;
    }

    private sealed class Archive
    {
        public int SaveChanges() => 1;
    }
}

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
