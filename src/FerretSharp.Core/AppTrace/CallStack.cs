namespace FerretSharp.Core.AppTrace;

/// <summary>A method of the app's own code on a call stack (WP-45): only names and places, never values (ADR 0023).</summary>
/// <param name="Type">Full CLR name of the type it is written in; lambdas, local functions and async methods resolved to it.</param>
/// <param name="Method">The method as written (<c>GetOffene</c>).</param>
/// <param name="Document">Source file as the PDB of the running build names it; null without a PDB.</param>
/// <param name="Line">1-based line of the statement that made the call; null without a PDB.</param>
public sealed record CodeFrame(string Type, string Method, string? Document, int? Line);

/// <summary>What a call stack says about who sent a statement.</summary>
/// <param name="Frames">The app's own methods, the innermost first, at most <see cref="MaxFrames"/>; empty if there is none.</param>
/// <param name="Continues">
/// No own method, but the stack belongs to work started earlier: after a real <c>await</c> only the continuation is left on
/// it. The caller is then the last one known of the same DbContext. False with no frames: nobody of the app's code sent it.
/// </param>
public sealed record StackCode(IReadOnlyList<CodeFrame> Frames, bool Continues)
{
    /// <summary>Shown per place (decided with the user): the innermost method and up to two more.</summary>
    public const int MaxFrames = 3;

    /// <summary>Sent by a library or the framework, not by the app's code.</summary>
    public static readonly StackCode Foreign = new([], false);

    /// <summary>
    /// Nobody can say: a method on the stack is not known, and it may be one of the app's. No place – never the last one of
    /// the DbContext, which need not have to do with it (code review of WP-45).
    /// </summary>
    public static readonly StackCode Unknown = new([], false);

    /// <summary>The rest of something started earlier.</summary>
    public static readonly StackCode Continuation = new([], true);
}

/// <summary>
/// The call stack of an event (WP-45). The source delivers it at once and resolves it when it knows the methods on it: at
/// attach, those compiled before are still being read. One instance per distinct stack; it is resolved once.
/// </summary>
public sealed class CallStack
{
    private volatile StackCode? _code;

    /// <summary>Null while methods on it are not known yet.</summary>
    public StackCode? Code => _code;

    public void Resolve(StackCode code) => _code = code;
}

/// <summary>
/// Who sent a command: its own stack, or – if that only continues something started earlier – the event before it in the
/// same DbContext. With an async driver the second query of a split query or a later batch of <c>SaveChanges</c> has no
/// caller on its own stack (spike of WP-45, Oracle).
/// </summary>
internal sealed class CallSite
{
    private readonly CallStack _stack;

    /// <summary>What it falls back to. Unresolved stacks form a chain, only until the methods are read (seconds).</summary>
    private CallSite? _before;

    public CallSite(CallStack stack, CallSite? before)
    {
        _stack = stack;
        // A stack that only continues says nothing itself: skip it, so a long-lived context keeps no chain.
        while (before is { _stack.Code.Continues: true })
        {
            before = before._before;
        }

        _before = stack.Code is { Continues: false } ? null : before;
    }

    /// <summary>The frames of the caller, empty if it is none of the app's code; null while a stack is not resolved yet.</summary>
    public IReadOnlyList<CodeFrame>? Frames
    {
        get
        {
            for (var site = this; site is not null; site = site._before)
            {
                if (site._stack.Code is not { } code)
                {
                    return null;
                }

                if (!code.Continues)
                {
                    site._before = null;
                    if (site != this)
                    {
                        _before = site; // the next one after this need not walk the chain again
                    }

                    return code.Frames;
                }
            }

            _before = null; // nobody known: the next one after this need not walk the chain again either
            return [];
        }
    }
}

/// <summary>A place in the app's code that sent a statement (WP-45), and how often.</summary>
/// <param name="Frames">The innermost own method first, then up to two of its callers; never empty.</param>
public sealed record StatementCaller(IReadOnlyList<CodeFrame> Frames, int Count)
{
    /// <summary>The whole chain as text: equal for the same place.</summary>
    public string Key => KeyOf(Frames);

    public static string KeyOf(IReadOnlyList<CodeFrame> frames) => string.Join('\n', frames.Select(f => $"{f.Type}|{f.Method}|{f.Document}|{f.Line}"));
}

/// <summary>Whether the places of the statements are complete.</summary>
public enum CallerReading
{
    /// <summary>The methods compiled before attaching are still being read.</summary>
    Reading,

    Ready,

    /// <summary>They could not be read: places are known only in code compiled since.</summary>
    Partial,
}
