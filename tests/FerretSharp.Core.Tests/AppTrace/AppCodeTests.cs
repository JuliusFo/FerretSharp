using System.Diagnostics;
using System.Runtime.CompilerServices;
using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;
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

    private StackCode Read(IEnumerable<(string, JitMethod, int)> stack) => _code.Read(stack.Select(f => ((string, JitMethod, int)?)f));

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<(List<(string, JitMethod, int)> Stack, int Line)> AsyncLambda() => Task.Run(async () =>
    {
        await Task.Yield();
        return (Here(), Line());
    });

    [Fact]
    public async Task Methods_are_named_as_written_with_the_line_of_the_call_and_their_callers()
    {
        var (stack, line, caller) = Service();

        var code = Read(stack);

        Assert.False(code.Continues);
        Assert.Equal([(Type, "Repository", (int?)line), (Type, "Service", caller)], code.Frames.Take(2).Select(f => (f.Type, f.Method, f.Line)));
        Assert.EndsWith("AppCodeTests.cs", code.Frames[0].Document);
        Assert.Equal(StackCode.MaxFrames, code.Frames.Count); // this test is the third

        // A lambda in an async method: one place, not three (lambda, state machine, the method starting it).
        var (lambda, lambdaLine) = await LambdaInAsync();
        var frame = Read(lambda).Frames[0];
        Assert.Equal(("LambdaInAsync", (int?)lambdaLine), (frame.Method, frame.Line));
        Assert.DoesNotContain(Read(lambda).Frames.Skip(1), f => f.Method == "LambdaInAsync");

        // An async lambda (its state machine is named <<AsyncLambda>b__…>d).
        var (nested, nestedLine) = await AsyncLambda();
        Assert.Equal((Type, "AsyncLambda", (int?)nestedLine), Read(nested).Frames[0] is var f ? (f.Type, f.Method, f.Line) : default);
    }

    [Fact]
    public void The_chain_ends_where_an_async_method_was_resumed()
    {
        var (stack, _, _) = Service();

        var code = Read([stack[0], Frame("", resumes: true), stack[1]]);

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

        var code = Read(stack);

        Assert.Empty(code.Frames);
        Assert.Equal(continues, code.Continues);
    }

    /// <summary>
    /// Code review: the methods compiled before attaching did not come. An unknown one may be the app's or a resumption, so
    /// nothing beyond it is said – the statement got the last place of its DbContext instead.
    /// </summary>
    [Fact]
    public void An_unknown_method_ends_the_stack_unless_every_method_of_the_app_is_known()
    {
        var (stack, _, _) = Service();
        (string, JitMethod, int)?[] hidden = [null, stack[0]];
        (string, JitMethod, int)?[] cut = [stack[0], null, stack[1]];

        Assert.Equal("Repository", _code.Read(hidden).Frames[0].Method); // one of .NET's own
        Assert.Same(StackCode.Unknown, _code.Read(hidden, complete: false));
        Assert.Equal(["Repository"], _code.Read(cut, complete: false).Frames.Select(f => f.Method));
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

        Assert.Equal(["Repository"], Read([Frame(Tests, saves), caller]).Frames.Select(f => f.Method));
        Assert.Equal(["SaveChanges"], Read([Frame(Tests, saves)]).Frames.Select(f => f.Method)); // better than nothing
        Assert.Equal(["SaveChanges", "Repository"], Read([Frame(Tests, unrelated), caller]).Frames.Select(f => f.Method)); // no DbContext
    }

    /// <summary>
    /// Review 3.86.0, C9: a base class whose assembly is named like a path is not looked up – an app attached to must not have files outside
    /// its folder read. No compiler writes such a name, so it is patched in.
    /// </summary>
    [Theory]
    [InlineData("sevenxx", "Repository")] // beside the app: a DbContext, its override is skipped
    [InlineData("../evil", "SaveChanges")]
    public void The_base_class_is_not_looked_up_outside_the_folder_of_the_app(string assembly, string expected)
    {
        using var folder = new TestFolder();
        var app = Directory.CreateDirectory(folder.Combine("app")).FullName;
        var core = Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compile(string name, string code, params Microsoft.CodeAnalysis.MetadataReference[] references) =>
            Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(name, [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code, cancellationToken: TestContext.Current.CancellationToken)], [core, .. references],
                new(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var library = new MemoryStream();
        var middle = Compile("sevenxx", "public class ShopDbContext { } public class Middle : ShopDbContext { }");
        Assert.True(middle.Emit(library, cancellationToken: TestContext.Current.CancellationToken).Success);
        File.WriteAllBytes(Path.GetFullPath(Path.Combine(app, assembly + ".dll")), library.ToArray());
        using var image = new MemoryStream();
        Assert.True(Compile("App", "public class Ctx : Middle { public int SaveChanges() { return 1; } }", middle.ToMetadataReference()).Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var bytes = image.ToArray();
        System.Text.Encoding.ASCII.GetBytes(assembly).CopyTo(bytes, bytes.AsSpan().IndexOf("sevenxx"u8));
        File.WriteAllBytes(Path.Combine(app, "App.dll"), bytes);
        File.WriteAllText(Path.Combine(app, "App.pdb"), "");

        Assert.Equal(expected, Read([Frame(Path.Combine(app, "App.dll"), 0x06000001), Service().Stack[0]]).Frames[0].Method);
    }

    [Fact]
    public void A_missing_assembly_or_unknown_token_names_nothing()
    {
        using var folder = new TestFolder();
        File.WriteAllText(Path.Combine(folder.Path, "Gone.pdb"), "");

        Assert.Empty(Read([Frame(Path.Combine(folder.Path, "Gone.dll"), 0x06000001)]).Frames);
        Assert.Empty(Read([Frame(Tests, 0x06FFFFFF), Frame(Tests, 0)]).Frames);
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
