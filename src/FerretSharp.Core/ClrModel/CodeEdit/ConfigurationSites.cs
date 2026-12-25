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
    private const string OnModelCreating = "OnModelCreating";

    public static ConfigurationSites Of(CodeScan scan, EntityExport entity, string contextType)
    {
        // A configuration class before a lambda in OnModelCreating before chains there; of several classes the one with most properties.
        var sites = scan.ConfigurationsOf(entity.ClrType).OrderBy(s => s.Kind).ThenByDescending(PropertyLines).ToList();
        var context = ContextParts(scan, contextType);
        var others = sites.Where(s => s.Kind != ConfigSiteKind.Class && InAnotherContext(s, context)).ToList();
        var classes = sites.Where(s => s.Kind == ConfigSiteKind.Class).ToList();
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

    /// <summary>The site stands in <c>OnModelCreating</c> of a context that is not the linked one; unknown while that is not in the clone.</summary>
    private static bool InAnotherContext(ConfigSite site, List<TypeSite> context) =>
        context.Count > 0 && site.Block.Ancestors().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == OnModelCreating)
        && site.Block.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } type
        && !context.Any(p => p.Declaration == type) && context.All(p => p.FullName != CodeScan.FullName(type));

    /// <summary>The context creates the configuration: <c>ApplyConfiguration(new KundeConfiguration())</c>.</summary>
    private static bool Registers(CodeScan scan, List<TypeSite> context, ConfigSite site) =>
        site.Block.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } type
        && context.Any(part => part.Declaration.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Any(c => CodeScan.SimpleName(c.Type) == site.ClassName && scan.Names(c.Type, CodeScan.FullName(type), part.File)));

    /// <summary>Whether <c>ToTable</c>/<c>ToView</c> names the entity's table or view; null if it names none as text.</summary>
    private static bool? NamesTable(ConfigSite site, EntityExport entity)
    {
        var names = site.Statements.SelectMany(s => EntityCodeChanges.Chain(s.Expression, site.Prefix))
            .Where(c => EntityCodeChanges.MethodName(c) is "ToTable" or "ToView")
            .Select(c => c.ArgumentList.Arguments.FirstOrDefault()?.Expression)
            .OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)).Select(l => l.Token.ValueText)
            .ToList();
        return names.Count == 0 ? null : names.Any(n => n == entity.Table || n == entity.View);
    }

    private static string? ProjectOf(CodeScan scan, ScannedFile file) =>
        CodeProject.Of(scan.Root, Path.GetDirectoryName(file.Path)!) is [var project] ? project : null;
}
