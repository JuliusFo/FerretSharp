using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// Which places of the work clone configure an entity for the linked context (deep review 3.84.0 code-write, GW-6): a clone may
/// hold several contexts, or an old copy of a configuration. A new line went into the first by path, a changed length into all.
/// </summary>
/// <param name="Used">The ones a change goes to; a new line to the first.</param>
/// <param name="Others">Those of another context, or none of several that cannot be told apart: named, never changed.</param>
internal sealed record ConfigurationSites(IReadOnlyList<ConfigSite> Used, IReadOnlyList<ConfigSite> Others)
{
    /// <summary>What a context overrides to configure its model: how other contexts of the clone are known (syntax only).</summary>
    internal const string OnModelCreating = "OnModelCreating";

    public static ConfigurationSites Of(CodeScan scan, EntityExport entity, string contextType)
    {
        // A configuration class before a lambda in OnModelCreating before chains there; of several classes the one with most properties.
        var sites = scan.ConfigurationsOf(entity.ClrType).OrderBy(s => s.Kind).ThenByDescending(PropertyLines).ToList();
        var context = ContextParts(scan, contextType);
        var otherContexts = context.Count == 0 ? [] // which one is the linked one is not known
            : scan.Types.Where(t => t.Declaration.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == OnModelCreating)).Select(t => t.FullName)
                .Except(context.Select(p => p.FullName)).ToHashSet(StringComparer.Ordinal);

        // Also a single class (code review of R22, finding 2): the new line went to the other context without a word. The table it
        // names speaks against it only where it is not clear whose it is: code may name the tables (review since 3.84.0, A).
        var others = sites.Where(s => s.Kind == ConfigSiteKind.Class
            ? !Registers(scan, context, s) && (NotRegistered(scan, otherContexts, context, s) || NamesTable(s, entity) == false && !IsOnlyOurs(scan, otherContexts, context, s)
                                               || NamesTable(s, entity) is null && MayBeEithers(scan, otherContexts, context, s))
            : TypeOf(s) is { } type && otherContexts.Contains(CodeScan.FullName(type))).ToList();
        var classes = sites.Where(s => s.Kind == ConfigSiteKind.Class).Except(others).ToList();
        if (classes.Count > 1)
        {
            // Each step only if it leaves one: what the context registers, the table named, the context's project.
            var left = Prefer(classes, s => Registers(scan, context, s));
            left = Prefer(left, s => NamesTable(s, entity) != false);
            if (context.Count > 0 && ProjectOf(scan, context[0].File) is { } project)
            {
                left = Prefer(left, s => ProjectOf(scan, s.File) == project);
            }

            // One entity in several classes of a project (properties here, indexes there) is one configuration – not two classes of
            // the same name, and not those of several projects.
            if (left.Count > 1 && (left.Select(s => s.ClassName).Distinct(StringComparer.Ordinal).Count() < left.Count
                                   || left.Select(s => ProjectOf(scan, s.File)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            {
                left = [];
            }

            others.AddRange(classes.Except(left));
        }

        return new ConfigurationSites([.. sites.Except(others)], [.. sites.Where(others.Contains)]);
    }

    private static List<ConfigSite> Prefer(List<ConfigSite> sites, Func<ConfigSite, bool> fits) => sites.Where(fits).ToList() is { Count: > 0 } left ? left : sites;

    private static int PropertyLines(ConfigSite site) =>
        site.Statements.Count(s => EntityCodeChanges.Chain(s.Expression, site.Prefix) is [var first, ..] && EntityCodeChanges.MethodName(first) == "Property");

    /// <summary>The parts of the linked context and of the contexts it derives from: a base context's lines configure it too.</summary>
    private static List<TypeSite> ContextParts(CodeScan scan, string contextType)
    {
        var parts = new List<TypeSite>();
        for (var pending = new Queue<TypeSite>(scan.TypesNamed(contextType)); pending.TryDequeue(out var part);)
        {
            if (parts.Contains(part))
            {
                continue;
            }

            parts.Add(part);
            foreach (var name in (part.Declaration.BaseList?.Types ?? []).Select(b => CodeScan.SimpleName(b.Type)))
            {
                foreach (var type in scan.Types.Where(t => t.Declaration.Identifier.ValueText == name))
                {
                    pending.Enqueue(type);
                }
            }
        }

        return parts;
    }

    private static TypeDeclarationSyntax? TypeOf(ConfigSite site) => site.Block.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();

    /// <summary>One of the types creates the configuration: <c>ApplyConfiguration(new KundeConfiguration())</c>.</summary>
    /// <param name="counts">Which places count; null: all.</param>
    private static bool Registers(CodeScan scan, IEnumerable<TypeSite> types, ConfigSite site, Func<SyntaxNode, bool>? counts = null) =>
        TypeOf(site) is { } type
        && types.Any(part => part.Declaration.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Any(c => CodeScan.SimpleName(c.Type) == site.ClassName && scan.Names(c.Type, CodeScan.FullName(type), part.File) && counts?.Invoke(c) != false));

    /// <summary>
    /// Whether the method around a place, of a class that is no context, may work for the linked one: not if only other contexts call
    /// it, directly or through further methods of such classes (second pass of the review of the last fixes, A). Yes, if nobody
    /// recognizable calls one on the way, or no other context turned up (an overload that only calls the other; code review, 5).
    /// </summary>
    private static bool MayServe(CodeScan scan, HashSet<string> otherContexts, List<TypeSite> context, SyntaxNode place)
    {
        var seen = new HashSet<(string Type, string Method)>();
        var theirs = false;
        for (var pending = new Queue<SyntaxNode>([place]); pending.TryDequeue(out var at);)
        {
            if (at.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is not { Parent: TypeDeclarationSyntax declaring } method)
            {
                return true;
            }

            var (type, name) = (CodeScan.FullName(declaring), method.Identifier.ValueText);
            if (!seen.Add((type, name)))
            {
                continue;
            }

            var callers = scan.Types.SelectMany(t => CallsOf(scan, t, type, name), (t, call) => (Type: t, Call: call)).ToList();
            if (callers.Count == 0 || callers.Any(c => context.Contains(c.Type)))
            {
                return true;
            }

            foreach (var (caller, call) in callers)
            {
                if (otherContexts.Contains(caller.FullName))
                {
                    theirs = true;
                }
                else
                {
                    pending.Enqueue(call);
                }
            }
        }

        return !theirs;
    }

    /// <summary>
    /// The calls of a method in the type's own code: <c>x.Method(…)</c> on a value, by the name only; on a type of the scan
    /// (<c>ArchivModel.Method(…)</c>) and without a dot only where that one has or inherits it (code review, 4).
    /// </summary>
    private static IEnumerable<InvocationExpressionSyntax> CallsOf(CodeScan scan, TypeSite caller, string type, string method)
    {
        return caller.Declaration.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c => c.Expression switch
        {
            IdentifierNameSyntax bare => bare.Identifier.ValueText == method && MayBe(Declaring(scan, caller, method)),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name, Expression: var on } => name == method && MayBe(TypesNamed(scan, caller, on)),
            _ => false,
        });

        // Not known: by the name, it may be the method.
        bool MayBe(HashSet<string> types) => types.Count == 0 || types.Any(t => WithBases(scan, t).Contains(type));
    }

    /// <summary>The types a method called without a dot is of: the caller or a base class that declares it, else those of a <c>using static</c>; empty if not known.</summary>
    private static HashSet<string> Declaring(CodeScan scan, TypeSite caller, string method)
    {
        bool Declares(string type) => scan.TypesNamed(type).Any(t => t.Declaration.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == method));
        var own = WithBases(scan, caller.FullName).Where(Declares).ToHashSet(StringComparer.Ordinal);
        return own.Count > 0 ? own
            : [.. UsingsOf(scan, caller).Where(u => u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)).SelectMany(u => TypesWritten(scan, u.NamespaceOrType.ToString())).Where(Declares)];
    }

    /// <summary>The types of the scan a method is called on: <c>ShopModel</c>, <c>Shop.ShopModel</c>, <c>new ShopModel()</c>, an alias; empty for a value.</summary>
    private static HashSet<string> TypesNamed(CodeScan scan, TypeSite caller, ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ObjectCreationExpressionSyntax { Type: var type }:
                return [.. scan.Types.Select(t => t.FullName).Where(t => scan.Names(type, t, caller.File))];
            case IdentifierNameSyntax name:
                var written = name.Identifier.ValueText;
                if (WithBases(scan, caller.FullName).SelectMany(scan.TypesNamed).SelectMany(t => t.Declaration.Members).Any(m => m is PropertyDeclarationSyntax p && p.Identifier.ValueText == written
                        || m is FieldDeclarationSyntax f && f.Declaration.Variables.Any(v => v.Identifier.ValueText == written)))
                {
                    return []; // a value of that name comes before a type
                }

                return UsingsOf(scan, caller).FirstOrDefault(u => u.Alias?.Name.Identifier.ValueText == written) is { } alias
                    ? TypesWritten(scan, alias.NamespaceOrType.ToString())
                    : [.. scan.Types.Select(t => t.FullName).Where(t => scan.Names(name, t, caller.File))];
            case MemberAccessExpressionSyntax qualified:
                return TypesWritten(scan, qualified.ToString());
            default:
                return [];
        }
    }

    /// <summary>The types a qualified name may mean, <c>Shop.ShopModel</c> or <c>global::Shop.ShopModel</c>.</summary>
    private static HashSet<string> TypesWritten(CodeScan scan, string name)
    {
        var whole = name.StartsWith("global::", StringComparison.Ordinal);
        var text = whole ? name["global::".Length..] : name;
        return [.. scan.Types.Select(t => t.FullName).Where(t => t.Replace('+', '.') is var full && (full == text || !whole && full.EndsWith("." + text, StringComparison.Ordinal)))];
    }

    /// <summary>The usings a type's code sees: around it, of its file, the global ones of its project.</summary>
    private static IEnumerable<UsingDirectiveSyntax> UsingsOf(CodeScan scan, TypeSite type) =>
        type.Declaration.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings).Concat(type.File.Root.Usings)
            .Concat(scan.Files.Where(f => f != type.File && ProjectOf(scan, f) == ProjectOf(scan, type.File)).SelectMany(f => f.Root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))));

    /// <summary>
    /// The type and the classes of the scan it derives from, by their full names. Kept with the scan, whose types do not change: asked
    /// for at every call of a common name, it took seconds with 1,700 entities (cross-check of 2026-12-26, 5).
    /// </summary>
    private static HashSet<string> WithBases(CodeScan scan, string type) => scan.Bases.GetOrAdd(type, static (name, of) => BasesOf(of, name), scan);

    private static HashSet<string> BasesOf(CodeScan scan, string type)
    {
        var all = new HashSet<string>(StringComparer.Ordinal) { type };
        for (var pending = new Queue<string>(all); pending.TryDequeue(out var name);)
        {
            foreach (var site in scan.TypesNamed(name))
            {
                foreach (var above in (site.Declaration.BaseList?.Types ?? []).SelectMany(b => scan.Types.Select(t => t.FullName).Where(t => scan.Names(b.Type, t, site.File))))
                {
                    if (all.Add(above))
                    {
                        pending.Enqueue(above);
                    }
                }
            }
        }

        return all;
    }

    /// <summary>
    /// The linked context, which does not create the configuration itself, does not have it: it takes its configurations from the
    /// assembly of another project, or takes none while another context has this one. Not known if some other class (an extension
    /// method both may call) creates it or takes the assembly it lies in, or an assembly is written in a form not read here.
    /// </summary>
    private static bool NotRegistered(CodeScan scan, HashSet<string> otherContexts, List<TypeSite> context, ConfigSite site)
    {
        var helpers = scan.Types.Where(t => !otherContexts.Contains(t.FullName)).Except(context).ToList();
        if (Registers(scan, context, site) || Registers(scan, helpers, site, MayServe)
            || helpers.Any(t => FromAssembly(scan, [t], site, t, MayServe) >= AssemblyUse.Unknown))
        {
            return false;
        }

        return FromAssembly(scan, context, site, context.FirstOrDefault()) switch
        {
            AssemblyUse.Elsewhere => true,
            AssemblyUse.None => OthersHave(scan, otherContexts, context, site, AssemblyUse.Filtered),
            _ => false,
        };

        bool MayServe(SyntaxNode place) => ConfigurationSites.MayServe(scan, otherContexts, context, place);
    }

    /// <summary>The linked context takes the class from its assembly, and no other context of the clone has it or may have it.</summary>
    private static bool IsOnlyOurs(CodeScan scan, HashSet<string> otherContexts, List<TypeSite> context, ConfigSite site) =>
        FromAssembly(scan, context, site, context.FirstOrDefault()) == AssemblyUse.Holds && !OthersHave(scan, otherContexts, context, site, AssemblyUse.Unknown);

    /// <summary>
    /// The linked context takes some classes of the assembly, another one some or all of them: which has this one, only the predicate knows
    /// (second pass of the code review, 2).
    /// </summary>
    private static bool MayBeEithers(CodeScan scan, HashSet<string> otherContexts, List<TypeSite> context, ConfigSite site) =>
        FromAssembly(scan, context, site, context.FirstOrDefault()) == AssemblyUse.Filtered && OthersHave(scan, otherContexts, context, site, AssemblyUse.Filtered)
        && !Registers(scan, scan.Types.Where(t => !otherContexts.Contains(t.FullName)).Except(context), site, place => MayServe(scan, otherContexts, context, place));

    /// <summary>Another context creates the configuration or takes it from an assembly, itself or in a method only such contexts call.</summary>
    /// <param name="use">What an assembly must say at least: <see cref="AssemblyUse.Unknown"/> for "may have it".</param>
    private static bool OthersHave(CodeScan scan, HashSet<string> otherContexts, List<TypeSite> context, ConfigSite site, AssemblyUse use)
    {
        var theirs = scan.Types.Where(t => otherContexts.Contains(t.FullName)).ToList();
        var helpers = scan.Types.Except(theirs).Except(context).ToList();
        return Registers(scan, theirs, site) || theirs.Any(t => FromAssembly(scan, [t], site, t) >= use)
               || Registers(scan, helpers, site, OnlyTheirs) || helpers.Any(t => FromAssembly(scan, [t], site, t, OnlyTheirs) >= use);

        bool OnlyTheirs(SyntaxNode place) => !MayServe(scan, otherContexts, context, place);
    }

    /// <summary>What <c>ApplyConfigurationsFromAssembly</c> of a context says about a configuration class, the surest last.</summary>
    private enum AssemblyUse
    {
        /// <summary>The context has no such call.</summary>
        None,

        /// <summary>Only assemblies of other projects than the class lies in (second code review of R22, A).</summary>
        Elsewhere,
        Unknown,

        /// <summary>The assembly of the class, but with a predicate: some of its classes (code review, 2).</summary>
        Filtered,
        Holds,
    }

    /// <param name="self">What <c>GetType()</c> is in the context.</param>
    /// <param name="counts">Which calls count; null: all.</param>
    private static AssemblyUse FromAssembly(CodeScan scan, IReadOnlyList<TypeSite> context, ConfigSite site, TypeSite? self, Func<SyntaxNode, bool>? counts = null)
    {
        var own = ProjectOf(scan, site.File);
        return context.SelectMany(part => part.Declaration.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(c => EntityCodeChanges.MethodName(c) == "ApplyConfigurationsFromAssembly" && counts?.Invoke(c) != false)
                .Select(c => own is null || AssemblyProject(scan, part, self ?? part, c.ArgumentList.Arguments.FirstOrDefault()?.Expression) is not { } project ? AssemblyUse.Unknown
                    : project != own ? AssemblyUse.Elsewhere : c.ArgumentList.Arguments.Count > 1 ? AssemblyUse.Filtered : AssemblyUse.Holds))
            .DefaultIfEmpty(AssemblyUse.None).Max();
    }

    /// <summary>
    /// The project of <c>typeof(X).Assembly</c>, <c>GetType().Assembly</c> or <c>Assembly.GetExecutingAssembly()</c>; null for
    /// anything else, and for a type that is not in the scan or in several projects.
    /// </summary>
    private static string? AssemblyProject(CodeScan scan, TypeSite part, TypeSite self, ExpressionSyntax? assembly) => assembly switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: TypeOfExpressionSyntax { Type: var type } } =>
            scan.Types.Where(t => scan.Names(type, t.FullName, part.File)).Select(t => ProjectOf(scan, t.File)).Distinct().ToList() is [var only] ? only : null,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call }
            when call.Expression is IdentifierNameSyntax { Identifier.ValueText: "GetType" }
                or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "GetType" } => ProjectOf(scan, self.File),
        InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call when EntityCodeChanges.MethodName(call) == "GetExecutingAssembly" => ProjectOf(scan, part.File),
        _ => null,
    };

    /// <summary>
    /// Whether <c>ToTable</c>/<c>ToView</c> names the entity's table or view; null if it names none as text. The model has the final
    /// name: code in <c>OnModelCreating</c> may make <c>AUFTRAG_POSITION</c> of <c>ToTable("AuftragPosition")</c>.
    /// </summary>
    private static bool? NamesTable(ConfigSite site, EntityExport entity)
    {
        // The table of an owned type or a join entity is not the entity's: b.OwnsOne(…).ToTable("ADRESSEN").
        var names = site.Statements.SelectMany(s => EntityCodeChanges.Chain(s.Expression, site.Prefix)
                .TakeWhile(c => EntityCodeChanges.MethodName(c) is not ("OwnsOne" or "OwnsMany" or "UsingEntity")))
            .Where(c => EntityCodeChanges.MethodName(c) is "ToTable" or "ToView")
            .Select(c => c.ArgumentList.Arguments.FirstOrDefault()?.Expression)
            .OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)).Select(l => l.Token.ValueText)
            .ToList();
        return names.Count == 0 ? null : names.Any(n => Fits(n, entity.Table) || Fits(n, entity.View));

        static bool Fits(string written, string? name) =>
            string.Equals(written, name, StringComparison.OrdinalIgnoreCase) || string.Equals(PropertyCode.UpperSnake(written), name, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ProjectOf(CodeScan scan, ScannedFile file) => scan.ProjectOf(file.Path);
}
