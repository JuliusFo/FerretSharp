using System.Text.Json;
using FerretSharp.Core.ClrModel;

namespace FerretSharp.Core.AppTrace;

/// <summary>Whose code a module of the traced app is.</summary>
public enum ModuleKind
{
    /// <summary>A project of the app: its code sends the statements.</summary>
    Own,

    /// <summary>Another package that may use EF on its own (ASP.NET Core Identity).</summary>
    Library,

    /// <summary>.NET, EF Core, the database driver, proxies and generated code: always between the app's code and the database.</summary>
    Platform,
}

/// <summary>
/// The traced app's own code (WP-45): which modules are its projects, and names and lines in them. The app's
/// <c>deps.json</c> tells projects from packages, so no linked project is needed, and the PDB next to a module names the
/// very files the running app was built from – also when that is another clone than the linked one (approved by the user
/// with the plan). Reads files next to the app; loads none. Not thread-safe.
/// </summary>
public sealed class AppCode : IDisposable
{
    private const string DbContextType = "Microsoft.EntityFrameworkCore.DbContext";

    /// <summary>Own frames read per stack before <see cref="StackCode.MaxFrames"/> of them are chosen.</summary>
    private const int MaxRead = 8;

    private static readonly string[] PlatformNames =
    [
        "System", "Microsoft.EntityFrameworkCore", "Microsoft.Extensions", "Microsoft.Data", "Microsoft.Win32", "Microsoft.CSharp", "Oracle", "Castle",
        "Npgsql", "SQLitePCLRaw", "MySqlConnector", "Pomelo.EntityFrameworkCore", "netstandard", "mscorlib", "WindowsBase",
    ];

    private readonly Dictionary<string, ModuleKind> _kinds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlySet<string>?> _projects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AssemblyMethods?> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, string), bool> _contexts = [];

    /// <param name="path">The module's file; empty or a bare name for code generated at run time (<c>DynamicProxyGenAssembly2</c>).</param>
    public ModuleKind KindOf(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return ModuleKind.Platform;
        }

        if (!_kinds.TryGetValue(path, out var kind))
        {
            _kinds[path] = kind = Classify(path);
        }

        return kind;
    }

    /// <summary>
    /// What the stack says about the caller. It ends where an async method was resumed: what is below only woke it up – read
    /// further, the chain would name the method just awaited as the caller.
    /// </summary>
    /// <param name="stack">The methods on it with the IL offset of their call, the innermost first; null for an unknown one.</param>
    /// <param name="complete">
    /// Every method of the app is known, so an unknown one is .NET's (a few are listed nowhere, spike). If not, it may be the
    /// app's or the point where an async method was resumed: nothing beyond it can be trusted.
    /// </param>
    public StackCode Read(IEnumerable<(string ModulePath, JitMethod Method, int IlOffset)?> stack, bool complete = true)
    {
        var frames = new List<(CodeFrame Frame, bool Saves)>();
        var (library, resumed) = (false, false);
        foreach (var entry in stack)
        {
            if (entry is not var (path, method, ilOffset))
            {
                if (complete)
                {
                    continue;
                }

                if (frames.Count == 0)
                {
                    return StackCode.Unknown;
                }

                break;
            }

            if (method.Resumes)
            {
                resumed = true;
                break;
            }

            var kind = KindOf(path);
            library |= kind == ModuleKind.Library;
            if (kind != ModuleKind.Own || Assembly(path) is not { } assembly || assembly.Find(method.Token, ilOffset) is not { } found)
            {
                continue;
            }

            // Nothing the developer wrote: <>n__0, which calls base.SaveChangesAsync() for an async override.
            if (found.Method.StartsWith('<'))
            {
                continue;
            }

            // An async method is on the stack twice (its state machine and the method starting it), a lambda below the
            // method it is written in: one place, the innermost line.
            if (frames.Count > 0 && frames[^1].Frame is var last && last.Type == found.Type && last.Method == found.Method)
            {
                continue;
            }

            frames.Add((new CodeFrame(found.Type, found.Method, found.Document, found.Line), Saves(path, found.Type, found.Method)));
            if (frames.Count == MaxRead)
            {
                break;
            }
        }

        if (frames.Count == 0)
        {
            // A library that sent it by itself, called by none of the app's methods. Resumed, it may have been called by one.
            return library && !resumed ? StackCode.Foreign : StackCode.Continuation;
        }

        // The app's own SaveChanges override is on the stack of every save: who called it is the place, if that is known.
        var start = frames.FindIndex(f => !f.Saves);
        return new StackCode([.. frames.Skip(Math.Max(start, 0)).Take(StackCode.MaxFrames).Select(f => f.Frame)], false);
    }

    private bool Saves(string path, string type, string method)
    {
        if (method is not ("SaveChanges" or "SaveChangesAsync"))
        {
            return false;
        }

        if (!_contexts.TryGetValue((path, type), out var context))
        {
            _contexts[(path, type)] = context = IsContext(path, type);
        }

        return context;
    }

    private bool IsContext(string path, string type)
    {
        for (var depth = 0; depth < 20 && Assembly(path)?.BaseOf(type) is { } parent; depth++)
        {
            // A base in a package (IdentityDbContext) is not followed into it: by its name.
            if (parent.Name == DbContextType || parent.Name.Split('`')[0].EndsWith("DbContext", StringComparison.Ordinal))
            {
                return true;
            }

            type = parent.Name;
            if (parent.Assembly is { } assembly && assembly.IndexOfAny(['/', '\\', ':']) >= 0)
            {
                return false; // a name, not a path that leads out of the app's folder (code review)
            }

            if (parent.Assembly is not null && !string.Equals(parent.Assembly, Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase))
            {
                path = Path.Combine(Path.GetDirectoryName(path) ?? "", parent.Assembly + ".dll");
            }
        }

        return false;
    }

    private AssemblyMethods? Assembly(string path)
    {
        if (!_assemblies.TryGetValue(path, out var assembly))
        {
            _assemblies[path] = assembly = AssemblyMethods.TryOpen(path);
        }

        return assembly;
    }

    private ModuleKind Classify(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var folder = Path.GetDirectoryName(path) ?? "";
        if (!_projects.TryGetValue(folder, out var projects))
        {
            _projects[folder] = projects = ProjectsIn(folder);
        }

        if (projects?.Contains(name) == true)
        {
            return ModuleKind.Own;
        }

        var platform = PlatformNames.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase) && (name.Length == p.Length || name[p.Length] is '.' or '_'))
            || folder.Replace('\\', '/').Contains("/shared/Microsoft.", StringComparison.OrdinalIgnoreCase); // the shared frameworks
        // Without a deps.json (GenerateDependencyFile off): a PDB next to it, packages seldom bring theirs.
        return platform ? ModuleKind.Platform
            : projects is null && File.Exists(Path.ChangeExtension(path, ".pdb")) ? ModuleKind.Own
            : ModuleKind.Library;
    }

    /// <summary>The assembly names of the projects in the folder's <c>*.deps.json</c>; null if it has none that can be read.</summary>
    private static HashSet<string>? ProjectsIn(string folder)
    {
        HashSet<string>? projects = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.deps.json"))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var json = JsonDocument.Parse(stream);
                projects ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                projects.UnionWith(ProjectsOf(json.RootElement));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // as if it were not there
        }

        return projects;
    }

    private static IEnumerable<string> ProjectsOf(JsonElement root)
    {
        if (!root.TryGetProperty("libraries", out var libraries) || !root.TryGetProperty("targets", out var targets))
        {
            yield break;
        }

        foreach (var target in targets.EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (libraries.TryGetProperty(library.Name, out var info) && info.TryGetProperty("type", out var type) && type.GetString() == "project"
                    && library.Value.TryGetProperty("runtime", out var runtime))
                {
                    foreach (var file in runtime.EnumerateObject())
                    {
                        yield return Path.GetFileNameWithoutExtension(file.Name);
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (var assembly in _assemblies.Values)
        {
            assembly?.Dispose();
        }
    }
}
