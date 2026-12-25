using System.Reflection.Metadata;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// How deep the types of a signature are nested (<c>List&lt;int[]&gt;</c>: 3), read without recursion. .NET's decoder calls itself
/// for every level and has no limit: with 1 MB of stack, fewer than 2,000 levels overflowed it, which ends the app (code review
/// of R21, 7). The length says nothing: a constructor with many parameters is long, but flat.
/// </summary>
internal static class SignatureNesting
{
    /// <summary>Far above what a compiler writes, far below what the stack takes.</summary>
    public const int Max = 300;

    /// <summary>In place of the number of types to come: an array's element type, and its shape after that.</summary>
    private const int ArrayElement = -1;

    private const int ArrayShape = -2;

    /// <param name="signature">The whole signature; read to its end.</param>
    /// <param name="isType">A type specification: one type without a header. Otherwise a method's signature or its type arguments.</param>
    /// <exception cref="BadImageFormatException">More than <see cref="Max"/> levels, or the signature ends too early.</exception>
    public static int Of(ref BlobReader signature, bool isType)
    {
        Span<int> open = stackalloc int[Max]; // per level: the types still to come
        open[0] = isType ? 1 : TypesOf(ref signature);
        var (level, deepest) = (0, 1);
        while (level >= 0)
        {
            if (open[level] == ArrayShape)
            {
                signature.ReadCompressedInteger(); // the rank, then the sizes and the lower bounds
                Skip(ref signature, signature.ReadCompressedInteger());
                Skip(ref signature, signature.ReadCompressedInteger());
                level--;
                continue;
            }

            if (open[level] == 0)
            {
                level--;
                continue;
            }

            open[level] = open[level] == ArrayElement ? ArrayShape : open[level] - 1;
            if (Inside(ref signature) is not { } inside)
            {
                continue;
            }

            if (++level == Max)
            {
                throw new BadImageFormatException();
            }

            open[level] = inside;
            deepest = Math.Max(deepest, level + 1);
        }

        return deepest;
    }

    /// <summary>Reads the start of a type: how many types follow inside it, null for one that holds none.</summary>
    private static int? Inside(ref BlobReader signature)
    {
        switch (signature.ReadSignatureTypeCode())
        {
            case SignatureTypeCode.SZArray or SignatureTypeCode.Pointer or SignatureTypeCode.ByReference or SignatureTypeCode.Pinned or SignatureTypeCode.Sentinel:
                return 1;
            case SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier:
                signature.ReadCompressedInteger();
                return 1;
            case SignatureTypeCode.Array:
                return ArrayElement;
            case SignatureTypeCode.GenericTypeInstance:
                signature.ReadCompressedInteger(); // class or value type
                signature.ReadCompressedInteger();
                return signature.ReadCompressedInteger();
            case SignatureTypeCode.FunctionPointer:
                return TypesOf(ref signature);
            case SignatureTypeCode.TypeHandle or SignatureTypeCode.GenericTypeParameter or SignatureTypeCode.GenericMethodParameter:
                signature.ReadCompressedInteger();
                return null;
            default:
                return null;
        }
    }

    /// <summary>The types of a method's signature, the return type included, or of the arguments of a generic call.</summary>
    private static int TypesOf(ref BlobReader signature)
    {
        var header = signature.ReadSignatureHeader();
        if (header.Kind == SignatureKind.MethodSpecification)
        {
            return signature.ReadCompressedInteger();
        }

        if (header.IsGeneric)
        {
            signature.ReadCompressedInteger();
        }

        return signature.ReadCompressedInteger() + 1;
    }

    private static void Skip(ref BlobReader signature, int numbers)
    {
        for (var i = 0; i < numbers; i++)
        {
            signature.ReadCompressedInteger(); // a signed one is as long
        }
    }
}
