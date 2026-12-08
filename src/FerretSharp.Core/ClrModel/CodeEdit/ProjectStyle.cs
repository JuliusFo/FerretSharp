using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// How the user's project writes its code, read once for a plan (review 3.76.0 structure, A13 step 1 – before, each place
/// that writes code decided it itself): what new and changed lines follow so that they read like the project's own.
/// </summary>
/// <param name="NullableReferences">
/// The project annotates reference types (<c>string?</c>): its <c>&lt;Nullable&gt;</c>, else a property declared so in the
/// scanned files. Without, a <c>?</c> on a reference type would be a warning (CS8632).
/// </param>
/// <param name="ColumnsByConvention">Most properties of the model have the column <see cref="PropertyCode.UpperSnake"/> makes of their name.</param>
/// <param name="GlobalUsings">The namespaces of the project's <c>global using</c> directives: a new file needs no using of them.</param>
internal sealed partial record ProjectStyle(bool NullableReferences, bool ColumnsByConvention, IReadOnlySet<string> GlobalUsings)
{
    /// <summary>
    /// The entity names its columns with <c>[Column("…")]</c> on more properties than its configuration has
    /// <c>HasColumnName</c>: a column name it does not write yet is added as an attribute. Only then – the attribute needs its
    /// using, which a file without one lacks (CS0246, review WP-104). Set per entity (<see cref="EntityCodeChanges"/>).
    /// </summary>
    public bool ColumnAttributes { get; init; }

    /// <summary>The style for code in <paramref name="folder"/> (its project decides <see cref="NullableReferences"/>).</summary>
    public static ProjectStyle Of(CodeScan scan, ModelExport model, string folder) => new(
        CodeProject.Nullable(scan.Root, folder) ?? AnnotatesReferences(scan),
        PropertyCode.UsesConvention(model),
        scan.GlobalUsings.Select(u => u.NamespaceOrType.ToString()).ToHashSet(StringComparer.Ordinal));

    /// <summary>The convention maps <paramref name="property"/> to <paramref name="column"/>: no column name needs writing.</summary>
    public bool NamesItself(string property, string column) => ColumnsByConvention && PropertyCode.UpperSnake(property) == column;

    /// <summary><paramref name="code"/> as the project writes it: without <c>?</c> on <c>string</c> and <c>byte[]</c> where it does not annotate them.</summary>
    public string References(string code) => NullableReferences ? code : WithoutReferenceAnnotations(code);

    /// <summary><paramref name="code"/> without <c>?</c> on <c>string</c> and <c>byte[]</c>.</summary>
    public static string WithoutReferenceAnnotations(string code) => ReferenceNullable().Replace(code, "$1 ");

    /// <summary>A property in the scanned files is declared <c>string?</c> or <c>byte[]?</c>.</summary>
    private static bool AnnotatesReferences(CodeScan scan) =>
        scan.Files.Any(f => f.Root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Any(p => p.Type is NullableTypeSyntax { ElementType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword } or ArrayTypeSyntax }));

    /// <summary><c>string?</c> or <c>byte[]?</c> before the name of a declaration.</summary>
    [GeneratedRegex(@"\b(string|byte\[\])\? ")]
    private static partial Regex ReferenceNullable();
}
