using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using FerretSharp.Core.IO;

namespace FerretSharp.Core.ClrModel;

/// <summary>A C# file of the work clone, read and parsed (syntax only, WP-41).</summary>
/// <param name="Relative">Its path below the work clone, as shown.</param>
public sealed record ScannedFile(CodeFile File, string Relative, CompilationUnitSyntax Root)
{
    public string Path => File.Path;

    /// <summary>1-based line of a position.</summary>
    public int LineOf(int position) => Root.SyntaxTree.GetLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(position, 0)).StartLinePosition.Line + 1;
}

/// <summary>A declaration of a type: one part of a partial class or the whole class.</summary>
/// <param name="FullName">As <c>Type.FullName</c> writes it: namespace, nested types with <c>+</c>, generic with <c>`1</c>.</param>
public sealed record TypeSite(ScannedFile File, TypeDeclarationSyntax Declaration, string FullName)
{
    public string Namespace => FullName.LastIndexOf('.') is var dot and > 0 && !FullName[..dot].Contains('+', StringComparison.Ordinal) ? FullName[..dot] : "";
}

/// <summary>Where an entity is configured (WP-41).</summary>
public enum ConfigSiteKind
{
    /// <summary><c>Configure(EntityTypeBuilder&lt;T&gt; builder)</c> of an <c>IEntityTypeConfiguration&lt;T&gt;</c>.</summary>
    Class,

    /// <summary><c>modelBuilder.Entity&lt;T&gt;(b =&gt; { … })</c>.</summary>
    Lambda,

    /// <summary>Statements <c>modelBuilder.Entity&lt;T&gt;().Property(…)…;</c> in <c>OnModelCreating</c>.</summary>
    Chain,
}

/// <summary>
/// A place that configures an entity: the block its statements stand in and how they start – the builder parameter
/// (<c>builder</c>, <c>b</c>) or the call that names the entity (<c>modelBuilder.Entity&lt;Kunde&gt;()</c>).
/// </summary>
/// <param name="Statements">The statements of this entity in <paramref name="Block"/>, in order.</param>
/// <param name="ClassName">The configuration class (<see cref="ConfigSiteKind.Class"/>); null otherwise.</param>
public sealed record ConfigSite(ScannedFile File, ConfigSiteKind Kind, BlockSyntax Block, string Prefix, IReadOnlyList<ExpressionStatementSyntax> Statements, string? ClassName)
{
    /// <summary>Where it starts, to name it: the method of a configuration class, <c>Entity&lt;T&gt;(…)</c>, the first chain.</summary>
    internal int Start => Kind switch
    {
        ConfigSiteKind.Lambda => Block.Ancestors().OfType<InvocationExpressionSyntax>().First().SpanStart,
        ConfigSiteKind.Chain when Statements.Count > 0 => Statements[0].SpanStart,
        _ => Block.Parent?.SpanStart ?? Block.SpanStart,
    };
}

/// <summary>
/// The C# files of a work clone that name what a change needs (WP-41, ADR 0050), parsed with Roslyn – syntax only, no
/// compilation: the user's build may be broken, and a workspace of the solution takes minutes. Files are found by the
/// identifiers they hold, so a type is found whatever its file is called (decision of the user: the index of WP-40 is only a
/// hint). Folders <c>bin</c>, <c>obj</c>, dot folders and links (junctions, symbolic links) are skipped: a link could lead
/// out of the work clone, and FerretSharp writes only below it.
/// </summary>
public sealed class CodeScan
{
    private static readonly CSharpParseOptions Options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    private const string ConfigurationInterface = "IEntityTypeConfiguration";

    private readonly Lazy<IReadOnlyList<TypeSite>> _types;
    private readonly Lazy<ILookup<string, string>> _globalUsings; // project (empty if not known) → namespaces
    private readonly Lazy<ILookup<string, (ScannedFile File, UsingDirectiveSyntax Directive)>> _globalDirectives; // the same, whole
    private readonly Dictionary<string, string?> _projects = new(StringComparer.Ordinal); // folder → its project

    private CodeScan(string root, IReadOnlyList<ScannedFile> files, IReadOnlyList<string> unreadable, IReadOnlyList<string> otherClones)
    {
        Root = root;
        Files = files;
        Unreadable = unreadable;
        OtherClones = otherClones;
        _types = new Lazy<IReadOnlyList<TypeSite>>(() => [.. Files.SelectMany(f => f.Root.DescendantNodes().OfType<TypeDeclarationSyntax>().Select(t => new TypeSite(f, t, FullName(t))))]);
        _globalUsings = new Lazy<ILookup<string, string>>(() => Files
            .SelectMany(f => f.Root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && IsOfNamespace(u)), (f, u) => (Project: ProjectOf(f.Path) ?? "", Namespace: Name(u)))
            .ToLookup(u => u.Project, u => u.Namespace, StringComparer.OrdinalIgnoreCase));
        _globalDirectives = new Lazy<ILookup<string, (ScannedFile File, UsingDirectiveSyntax Directive)>>(() => Files
            .SelectMany(f => f.Root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)), (f, u) => (File: f, Directive: u))
            .ToLookup(u => ProjectOf(u.File.Path) ?? "", StringComparer.Ordinal));
    }

    public string Root { get; }

    public IReadOnlyList<ScannedFile> Files { get; }

    /// <summary>
    /// Files that could not be read, relative to <see cref="Root"/>: too large or not UTF-8/UTF-16 with one of the words in it, or
    /// open in another program – what is in those is not known.
    /// </summary>
    public IReadOnlyList<string> Unreadable { get; }

    /// <summary>Folders below the work clone that are working copies of their own, with C# files that were not read (<see cref="IsOtherClone"/>).</summary>
    public IReadOnlyList<string> OtherClones { get; }

    /// <summary>Every type declared in the scanned files.</summary>
    public IReadOnlyList<TypeSite> Types => _types.Value;

    /// <summary>What <see cref="ConfigurationSites"/> found out about base classes; never changed once in here.</summary>
    internal ConcurrentDictionary<string, HashSet<string>> Bases { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The namespaces a file at <paramref name="path"/> (also a new one) sees by a <c>global using</c>: those of its own project only –
    /// another one's took the <c>using</c> from a file that needs it (code review, 3). None if its project is not known.
    /// </summary>
    internal IReadOnlySet<string> GlobalUsings(string path) =>
        ProjectOf(path) is { } project ? _globalUsings.Value[project].ToHashSet(StringComparer.Ordinal) : new HashSet<string>();

    /// <summary>The global usings of the other files of a file's project, of every kind (namespace, static, alias).</summary>
    internal IEnumerable<UsingDirectiveSyntax> GlobalUsingsBeside(ScannedFile file) =>
        _globalDirectives.Value[ProjectOf(file.Path) ?? ""].Where(u => u.File != file).Select(u => u.Directive);

    /// <summary>The project file that compiles a file at <paramref name="path"/>; null if there is none or it is not known which.</summary>
    internal string? ProjectOf(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(path)!;
        if (!_projects.TryGetValue(folder, out var project))
        {
            _projects[folder] = project = CodeProject.Of(Root, folder) is [var only] ? only : null;
        }

        return project;
    }

    private static bool IsOfNamespace(UsingDirectiveSyntax directive) => directive.Alias is null && directive.StaticKeyword.IsKind(SyntaxKind.None);

    private static string Name(UsingDirectiveSyntax directive) => directive.NamespaceOrType.ToString().Replace(" ", "", StringComparison.Ordinal);

    /// <summary>
    /// The <c>.cs</c> files below <paramref name="root"/> that hold one of <paramref name="words"/> as an identifier, and
    /// those with <c>global using</c> (they decide which names a file sees).
    /// </summary>
    public static CodeScan Read(string root, IReadOnlyCollection<string> words, CancellationToken cancellationToken)
    {
        var wanted = new HashSet<string>(words, StringComparer.Ordinal);
        var files = new List<ScannedFile>();
        var unreadable = new List<string>();
        var clones = new Dictionary<string, string?>(StringComparer.Ordinal); // folder → the other clone it lies in
        foreach (var path in UserFolderPaths.SourceFiles(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (OtherCloneOf(System.IO.Path.GetDirectoryName(path)!, root, clones) is not null)
            {
                continue;
            }

            CodeFile? file;
            try
            {
                file = CodeFile.Read(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                continue; // gone
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(System.IO.Path.GetRelativePath(root, path)); // locked: it may hold the entity (deep review 3.84.0 code-write, GW-7)
                continue;
            }

            var relative = System.IO.Path.GetRelativePath(root, path);
            if (file is null)
            {
                // Only if it could matter: an ANSI file read as Latin-1 for the words (review WP-41: every one was named).
                if (HoldsWordRaw(path, wanted))
                {
                    unreadable.Add(relative);
                }

                continue;
            }

            if (!HoldsWord(file.Text, wanted) && !file.Text.Contains("global using", StringComparison.Ordinal))
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(file.Text, Options, path, cancellationToken: cancellationToken);
            files.Add(new ScannedFile(file, relative, (CompilationUnitSyntax)tree.GetRoot(cancellationToken)));
        }

        return new CodeScan(root, files, unreadable, [.. clones.Values.OfType<string>().Distinct(StringComparer.Ordinal).Select(c => System.IO.Path.GetRelativePath(root, c))]);
    }

    /// <summary>The clone of its own <paramref name="folder"/> lies in, if one stands between it and <paramref name="root"/>; asked once per folder.</summary>
    private static string? OtherCloneOf(string folder, string root, Dictionary<string, string?> known)
    {
        if (folder.Length <= System.IO.Path.TrimEndingDirectorySeparator(root).Length)
        {
            return null; // the work clone itself
        }

        if (!known.TryGetValue(folder, out var clone))
        {
            clone = IsOtherClone(folder) ? folder : System.IO.Path.GetDirectoryName(folder) is { } parent ? OtherCloneOf(parent, root, known) : null;
            known[folder] = clone;
        }

        return clone;
    }

    /// <summary>
    /// A repository or worktree of its own: another branch or copy of the same code, whose partial classes counted as parts of this
    /// clone's (deep review 3.84.0 code-write, GW-11). A submodule (<c>gitdir: …/modules/…</c>) belongs to the clone, also that of a
    /// worktree (<c>…/.git/worktrees/wt/modules/sub</c>, code review of R22, finding 4).
    /// </summary>
    private static bool IsOtherClone(string folder)
    {
        var git = System.IO.Path.Combine(folder, ".git");
        try
        {
            return Directory.Exists(git)
                   || File.Exists(git) && File.ReadLines(git).FirstOrDefault()?.Replace('\\', '/').TrimEnd('/', ' ').Split('/') is [.., "worktrees", _];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // not known what it is: not written into
        }
    }

    /// <summary>For tests: the scan of files given as text.</summary>
    internal static CodeScan Of(string root, IEnumerable<(string Relative, string Text)> files) =>
        new(root, [.. files.Select(f =>
        {
            var path = System.IO.Path.Combine(root, f.Relative);
            var file = CodeFile.FromBytes(path, System.Text.Encoding.UTF8.GetBytes(f.Text))!;
            return new ScannedFile(file, f.Relative, (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(f.Text, Options, path).GetRoot());
        })], [], []);

    /// <summary>Text parsed as these files are, for checking a change (<see cref="SyntaxErrors"/>).</summary>
    internal static CompilationUnitSyntax Parse(string text) => (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text, Options).GetRoot();

    /// <summary>
    /// The syntax errors of a text, as messages with their line – with the properties outside any type, which Roslyn's parser lets
    /// pass before a class (CS0116 comes with binding; deep review 3.84.0 code-write, GW-2).
    /// </summary>
    internal static IReadOnlyList<string> SyntaxErrors(CompilationUnitSyntax root) =>
    [
        .. root.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"),
        .. root.DescendantNodes(n => n is not TypeDeclarationSyntax).OfType<PropertyDeclarationSyntax>()
            .Select(p => $"{p.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: A property outside of a type"),
    ];

    /// <summary>
    /// The problem with declarations of one full name that are not all <c>partial</c>: the same class in several projects of
    /// the clone (an old copy, a tool) – which one the model means is not known (review WP-41: both were changed). Partial ones too,
    /// if they lie in different projects: the parts of a class are compiled together (deep review 3.84.0 code-write, GW-11).
    /// </summary>
    internal string? Ambiguous(IReadOnlyList<TypeSite> parts)
    {
        if (parts.Count < 2)
        {
            return null;
        }

        var text = parts.Any(p => !p.Declaration.Modifiers.Any(SyntaxKind.PartialKeyword)) ? Resources.CodeEditText.Problem_Ambiguous
            : parts.Select(p => System.IO.Path.GetDirectoryName(p.File.Path)!).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(folder => CodeProject.Of(Root, folder)).OfType<IReadOnlyList<string>>().Where(p => p.Count > 0)
                .Select(p => string.Join('|', p.Order(StringComparer.Ordinal))).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ? Resources.CodeEditText.Problem_SeveralProjects
            : null;
        return text is null ? null : Resources.TextFormat.Format(text, parts[0].FullName, string.Join(", ", parts.Select(p => p.File.Relative).Distinct()));
    }

    /// <summary>The declarations (all parts) of the type with this full name.</summary>
    public IReadOnlyList<TypeSite> TypesNamed(string fullName) => [.. Types.Where(t => t.FullName == fullName)];

    /// <summary>
    /// The places configuring the entity: configuration classes, <c>Entity&lt;T&gt;(b =&gt; …)</c> and
    /// <c>Entity&lt;T&gt;()…</c> statements. A type name counts if it is written qualified as the entity, or unqualified where
    /// the file sees the entity's namespace (its own namespace or a parent, a <c>using</c>, a <c>global using</c>) – or if no
    /// other type of the scan has that name.
    /// </summary>
    public IReadOnlyList<ConfigSite> ConfigurationsOf(string entityFullName)
    {
        var simple = ClrModelMapping.ShortName(entityFullName);
        var sites = new List<ConfigSite>();
        foreach (var file in Files)
        {
            if (!file.File.Text.Contains(simple, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var type in file.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (type.BaseList?.Types.Any(b => ConfigurationOf(b.Type) is { } entity && Names(entity, entityFullName, file)) != true)
                {
                    continue;
                }

                var configure = type.Members.OfType<MethodDeclarationSyntax>()
                    .FirstOrDefault(m => m.Identifier.ValueText == "Configure" && m.ParameterList.Parameters.Count == 1 && m.Body is not null);
                if (configure?.Body is { } body)
                {
                    var builder = configure.ParameterList.Parameters[0].Identifier.Text; // as written: "@params" stays valid (GG1)
                    sites.Add(new ConfigSite(file, ConfigSiteKind.Class, body, builder, Own(body, builder), type.Identifier.ValueText));
                }
            }

            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (EntityCall(call) is not { } entity || !Names(entity, entityFullName, file))
                {
                    continue;
                }

                if (call.ArgumentList.Arguments is [{ Expression: LambdaExpressionSyntax { Block: { } block } lambda }])
                {
                    var parameter = lambda switch
                    {
                        SimpleLambdaExpressionSyntax s => s.Parameter.Identifier.Text,
                        ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var p] } => p.Identifier.Text,
                        _ => null,
                    };
                    if (parameter is not null)
                    {
                        sites.Add(new ConfigSite(file, ConfigSiteKind.Lambda, block, parameter, Own(block, parameter), null));
                    }
                }
                else if (call.ArgumentList.Arguments.Count == 0 && call.Parent is MemberAccessExpressionSyntax
                         && call.FirstAncestorOrSelf<ExpressionStatementSyntax>() is { Parent: BlockSyntax method } statement
                         && Receiver(statement.Expression) == call.ToString()
                         && !sites.Any(s => s.Block == method && s.Kind == ConfigSiteKind.Chain && s.Prefix == call.ToString()))
                {
                    var prefix = call.ToString();
                    sites.Add(new ConfigSite(file, ConfigSiteKind.Chain, method, prefix, Own(method, prefix), null));
                }
            }
        }

        return sites;
    }

    /// <summary>
    /// Every <c>Property(…)</c> call on a builder of the entity, in whatever form it is written: also the ones no
    /// <see cref="ConfigSite"/> holds – a lambda without block, <c>var e = modelBuilder.Entity&lt;T&gt;()</c>, inside an <c>if</c>, a
    /// method or base class taking an <c>EntityTypeBuilder&lt;T&gt;</c> (deep review 3.84.0 code-write, GW-12).
    /// </summary>
    internal IEnumerable<(ScannedFile File, InvocationExpressionSyntax Call)> PropertyCallsOf(string entityFullName)
    {
        var simple = ClrModelMapping.ShortName(entityFullName);
        return Files.Where(f => f.File.Text.Contains(simple, StringComparison.Ordinal))
            .SelectMany(f => f.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Property" } access && Builds(f, access.Expression, entityFullName))
                .Select(c => (f, c)));
    }

    /// <summary>Whether the expression is a builder of the entity.</summary>
    private bool Builds(ScannedFile file, ExpressionSyntax expression, string entityFullName) => expression switch
    {
        InvocationExpressionSyntax call when EntityCall(call) is { } entity => Names(entity, entityFullName, file),
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ToTable" or "ToView" } access } => // return the builder
            Builds(file, access.Expression, entityFullName),
        IdentifierNameSyntax name => Declared(file, name, entityFullName),
        _ => false,
    };

    /// <summary>Whether the nearest declaration of the name – a parameter of a lambda or method, a local – is a builder of the entity.</summary>
    private bool Declared(ScannedFile file, IdentifierNameSyntax name, string entityFullName)
    {
        bool IsBuilder(TypeSyntax? type) => type is not null
            && Rightmost(type) is GenericNameSyntax { Identifier.ValueText: "EntityTypeBuilder", TypeArgumentList.Arguments: [var entity] } && Names(entity, entityFullName, file);
        bool Is(SyntaxToken identifier) => identifier.ValueText == name.Identifier.ValueText;

        foreach (var node in name.Ancestors())
        {
            var parameter = node switch
            {
                SimpleLambdaExpressionSyntax simple => simple.Parameter,
                ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters.FirstOrDefault(p => Is(p.Identifier)),
                BaseMethodDeclarationSyntax method => method.ParameterList.Parameters.FirstOrDefault(p => Is(p.Identifier)),
                LocalFunctionStatementSyntax function => function.ParameterList.Parameters.FirstOrDefault(p => Is(p.Identifier)),
                _ => null,
            };
            if (parameter is not null && Is(parameter.Identifier))
            {
                return IsBuilder(parameter.Type)
                       || node is LambdaExpressionSyntax && node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                       && EntityCall(call) is { } entity && Names(entity, entityFullName, file);
            }

            if (node is BlockSyntax block && block.Statements.OfType<LocalDeclarationStatementSyntax>()
                    .SelectMany(s => s.Declaration.Variables, (s, v) => (s.Declaration.Type, Variable: v)).FirstOrDefault(v => Is(v.Variable.Identifier)) is { Variable: { } variable } local)
            {
                return IsBuilder(local.Type) || variable.Initializer is { Value: InvocationExpressionSyntax value } && Builds(file, value, entityFullName);
            }
        }

        return false;
    }

    /// <summary>The entity type a base type names, if it is <c>IEntityTypeConfiguration&lt;T&gt;</c>.</summary>
    private static TypeSyntax? ConfigurationOf(TypeSyntax type) => Rightmost(type) is GenericNameSyntax { Identifier.ValueText: ConfigurationInterface, TypeArgumentList.Arguments: [var entity] }
        ? entity
        : null;

    /// <summary>The entity type of <c>….Entity&lt;T&gt;(…)</c>.</summary>
    private static TypeSyntax? EntityCall(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Entity", TypeArgumentList.Arguments: [var entity] } }
            ? entity
            : null;

    /// <summary>The statements of a block that start with <paramref name="prefix"/> (<c>builder.…</c>).</summary>
    private static List<ExpressionStatementSyntax> Own(BlockSyntax block, string prefix) =>
        [.. block.Statements.OfType<ExpressionStatementSyntax>().Where(s => Receiver(s.Expression) == prefix)];

    /// <summary>
    /// The start of a call chain: <c>builder</c> for <c>builder.Property(x =&gt; x.A).HasMaxLength(5)</c>,
    /// <c>modelBuilder.Entity&lt;T&gt;()</c> for a chain on that call.
    /// </summary>
    internal static string? Receiver(ExpressionSyntax expression)
    {
        var current = expression;
        while (true)
        {
            switch (current)
            {
                case InvocationExpressionSyntax invocation when EntityCall(invocation) is not null && invocation.ArgumentList.Arguments.Count == 0:
                    return invocation.ToString();
                case InvocationExpressionSyntax invocation:
                    current = invocation.Expression;
                    break;
                case MemberAccessExpressionSyntax access:
                    current = access.Expression;
                    break;
                case IdentifierNameSyntax identifier:
                    return identifier.Identifier.Text;
                default:
                    return null;
            }
        }
    }

    /// <summary>Whether <paramref name="type"/>, written in <paramref name="file"/>, names the type <paramref name="fullName"/>.</summary>
    internal bool Names(TypeSyntax type, string fullName, ScannedFile file)
    {
        var simple = ClrModelMapping.ShortName(fullName);
        var written = type is AliasQualifiedNameSyntax alias ? alias.Name : type;
        if (Rightmost(written) is not SimpleNameSyntax { Identifier.ValueText: var name } || name != simple)
        {
            return false;
        }

        var dot = fullName.Replace('+', '.');
        var text = written.ToString().Replace(" ", "", StringComparison.Ordinal);
        // C# looks in the enclosing namespaces before the usings: a type of that name there is the one meant.
        var enclosing = Enclosing(type);
        if (text.Contains('.', StringComparison.Ordinal))
        {
            if (text.StartsWith("global::", StringComparison.Ordinal))
            {
                return dot == text["global::".Length..];
            }

            // Partly qualified: "Entities.Kunde" in Archiv.Data is Archiv.Entities.Kunde, not every type with that end (deep review
            // 3.84.0 code-write, GW-10). Not found that way (an alias) only if the clone has one such type.
            var fitting = Types.Select(t => t.FullName.Replace('+', '.')).Where(t => t == text || t.EndsWith("." + text, StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            var meant = enclosing.OrderByDescending(n => n.Length).Select(n => n.Length == 0 ? text : $"{n}.{text}").FirstOrDefault(fitting.Contains);
            return meant is not null ? meant == dot : fitting.Count <= 1 && (dot == text || dot.EndsWith("." + text, StringComparison.Ordinal));
        }

        var ns = fullName.LastIndexOf('.') is var at and > 0 ? fullName[..at] : "";
        var nearest = Types.Where(t => ClrModelMapping.ShortName(t.FullName) == simple && !t.FullName.Contains('+', StringComparison.Ordinal))
            .Select(t => t.Namespace).Where(enclosing.Contains).OrderByDescending(n => n.Length).FirstOrDefault();
        if (nearest is not null)
        {
            return nearest == ns;
        }

        // Which project a file is in may not be known: a global using may count for it then.
        return Sees(file, type, ns)
               || (ProjectOf(file.Path) is null ? _globalUsings.Value.Any(p => p.Contains(ns)) : _globalUsings.Value[""].Contains(ns))
               || Types.Count(t => ClrModelMapping.ShortName(t.FullName) == simple) <= 1;
    }

    /// <summary>The namespace a node stands in and all its parents, down to the global one (<c>""</c>).</summary>
    private static HashSet<string> Enclosing(SyntaxNode node)
    {
        var name = string.Join('.', node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString().Replace(" ", "", StringComparison.Ordinal)));
        var result = new HashSet<string>(StringComparer.Ordinal) { "" };
        for (var at = name.Length; at > 0; at = name.LastIndexOf('.', at - 1) is var dot and >= 0 ? dot : 0)
        {
            result.Add(name[..at]);
        }

        return result;
    }

    /// <summary>The file sees the names of <paramref name="ns"/> at <paramref name="node"/>: its namespace or a parent, or a using.</summary>
    internal bool Sees(ScannedFile file, SyntaxNode node, string ns)
    {
        if (ns.Length == 0)
        {
            return true;
        }

        var enclosing = string.Join('.', node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));
        if (enclosing == ns || enclosing.StartsWith(ns + ".", StringComparison.Ordinal))
        {
            return true;
        }

        return node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings).Concat(file.Root.Usings).Any(u => IsOfNamespace(u) && Name(u) == ns)
               || GlobalUsings(file.Path).Contains(ns);
    }

    /// <summary>The last identifier of a written type: <c>Kunde</c> of <c>Shop.Kunde</c>, <c>Basis</c> of <c>Basis&lt;T&gt;</c>.</summary>
    internal static string? SimpleName(TypeSyntax type) => (Rightmost(type) as SimpleNameSyntax)?.Identifier.ValueText;

    private static TypeSyntax Rightmost(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right,
        AliasQualifiedNameSyntax alias => alias.Name,
        _ => type,
    };

    /// <summary>The full name as <c>Type.FullName</c> writes it.</summary>
    internal static string FullName(BaseTypeDeclarationSyntax type)
    {
        var names = new List<string>();
        for (SyntaxNode? node = type; node is not null; node = node.Parent)
        {
            if (node is BaseTypeDeclarationSyntax t)
            {
                var arity = t is TypeDeclarationSyntax { TypeParameterList.Parameters.Count: > 0 and var n } ? $"`{n}" : "";
                names.Insert(0, t.Identifier.ValueText + arity);
            }
        }

        var ns = string.Join('.', type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString().Replace(" ", "", StringComparison.Ordinal)));
        var nested = string.Join('+', names);
        return ns.Length == 0 ? nested : $"{ns}.{nested}";
    }

    /// <summary>A file that is no UTF-8/UTF-16 or too large to read for a change: does it name one of the words (up to 16 MB)?</summary>
    private static bool HoldsWordRaw(string path, HashSet<string> words)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Length <= 16L * 1024 * 1024 && HoldsWord(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)), words);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether the text holds one of the words as an identifier (letters, digits, <c>_</c>).</summary>
    private static bool HoldsWord(string text, HashSet<string> words)
    {
        var lookup = words.GetAlternateLookup<ReadOnlySpan<char>>();
        var span = text.AsSpan();
        var start = -1;
        for (var i = 0; i <= span.Length; i++)
        {
            var part = i < span.Length && (char.IsLetterOrDigit(span[i]) || span[i] == '_');
            if (part && start < 0)
            {
                start = i;
            }
            else if (!part && start >= 0)
            {
                if (lookup.Contains(span[start..i]))
                {
                    return true;
                }

                start = -1;
            }
        }

        return false;
    }

    /// <summary>A junction or symbolic link – or a path that cannot be looked at (not OneDrive placeholders, review WP-41).</summary>
    internal static bool IsLink(string path) => FerretSharp.Core.IO.UserFolderPaths.IsLink(path);
}
