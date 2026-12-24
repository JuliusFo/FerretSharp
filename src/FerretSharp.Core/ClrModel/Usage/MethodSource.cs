using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace FerretSharp.Core.ClrModel;

/// <summary>Where a method is written, as the developer sees it: lambdas, local functions and async/iterator state machines resolved.</summary>
internal sealed record Caller(string Type, string Method);

internal static class Callers
{
    public static Caller Of(MetadataReader reader, TypeDefinitionHandle typeHandle, MethodDefinitionHandle methodHandle, TypeNames names)
    {
        var method = reader.GetString(reader.GetMethodDefinition(methodHandle).Name);
        var written = Written(method);
        var type = typeHandle;
        while (true)
        {
            var definition = reader.GetTypeDefinition(type);
            var name = reader.GetString(definition.Name);
            if (!name.StartsWith('<') || !definition.IsNested)
            {
                break;
            }

            // <GetOffene>d__5 (async/iterator state machine) names the method; <>c and <>c__DisplayClass0_0 do not.
            written ??= Written(name);
            type = definition.GetDeclaringType();
        }

        return new Caller(names.Of(type).Name, written ?? method);
    }

    /// <summary><c>&lt;GetOffene&gt;b__0_0</c>, <c>&lt;GetOffene&gt;g__Local|0_0</c>, <c>&lt;GetOffene&gt;d__5</c> → GetOffene.</summary>
    private static string? Written(string name)
    {
        if (!name.StartsWith('<'))
        {
            return null;
        }

        var end = name.IndexOf('>', StringComparison.Ordinal);
        return end > 1 ? name[1..end] : null;
    }
}

/// <summary>Source lines of a method from a portable PDB.</summary>
internal static class SourcePoints
{
    /// <summary>The method's sequence points; none without a PDB or with a broken one.</summary>
    public static ImmutableArray<SequencePoint> Of(MetadataReader? pdb, MethodDefinitionHandle method)
    {
        if (pdb is null)
        {
            return [];
        }

        try
        {
            return [.. pdb.GetMethodDebugInformation(method.ToDebugInformationHandle()).GetSequencePoints()];
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    /// <summary>The last visible sequence point at or before the instruction.</summary>
    public static (string? Document, int? Line) Locate(MetadataReader? pdb, ImmutableArray<SequencePoint> points, int offset)
    {
        SequencePoint? found = null;
        foreach (var point in points)
        {
            if (point.Offset > offset)
            {
                break;
            }

            if (!point.IsHidden)
            {
                found = point;
            }
        }

        return found is { } p ? (pdb!.GetString(pdb.GetDocument(p.Document).Name), p.StartLine) : (null, null);
    }
}
