using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// Names and source lines of an assembly's methods by their metadata token (WP-45): what a call stack of a running app
/// needs. Loads nothing, like <see cref="IlUsageScanner"/>, and keeps no file open. Not thread-safe.
/// </summary>
public sealed class AssemblyMethods : IDisposable
{
    private readonly PEReader _pe;
    private readonly MetadataReader _reader;
    private readonly MetadataReaderProvider? _pdbProvider;
    private readonly MetadataReader? _pdb;
    private readonly TypeNames _names;
    private readonly Dictionary<int, ImmutableArray<SequencePoint>> _points = [];
    private Dictionary<string, TypeName>? _bases;

    /// <summary>The metadata is memory of <see cref="_pe"/>: read after it is freed, it would end the process, not throw.</summary>
    private bool _disposed;

    private AssemblyMethods(PEReader pe, MetadataReader reader, MetadataReaderProvider? pdb)
    {
        _pe = pe;
        _reader = reader;
        _pdbProvider = pdb;
        _pdb = pdb?.GetMetadataReader();
        _names = new TypeNames(reader, reader.GetString(reader.GetAssemblyDefinition().Name));
    }

    /// <summary>The assembly at the path; null if it is gone, unreadable or no .NET assembly. A PDB is optional.</summary>
    public static AssemblyMethods? TryOpen(string path)
    {
        PEReader? pe = null;
        try
        {
            if (IlUsageScanner.OpenShared(path) is not { } stream)
            {
                return null;
            }

            pe = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
            if (!pe.HasMetadata)
            {
                pe.Dispose();
                return null;
            }

            MetadataReaderProvider? pdb = null;
            try
            {
                pe.TryOpenAssociatedPortablePdb(path, InMemory, out pdb, out _);
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
            {
                // A Windows PDB or a broken one: methods without lines.
            }

            return new AssemblyMethods(pe, pe.GetMetadataReader(), pdb);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            pe?.Dispose();
            return null;
        }
    }

    /// <summary>The whole file, closed again: it stays open as long as a trace runs, and a build must be able to replace it.</summary>
    private static MemoryStream? InMemory(string path)
    {
        using var file = IlUsageScanner.OpenShared(path);
        if (file is null)
        {
            return null;
        }

        var copy = new MemoryStream();
        file.CopyTo(copy);
        copy.Position = 0;
        return copy;
    }

    /// <summary>The method as written (lambdas and state machines resolved); null for a token the assembly does not have.</summary>
    /// <param name="ilOffset">Offset of the instruction; negative if unknown, then without a line.</param>
    public (string Type, string Method, string? Document, int? Line)? Find(int token, int ilOffset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind != HandleKind.MethodDefinition || MetadataTokens.GetRowNumber(handle) > _reader.MethodDefinitions.Count)
        {
            return null;
        }

        try
        {
            var method = (MethodDefinitionHandle)handle;
            var caller = Callers.Of(_reader, _reader.GetMethodDefinition(method).GetDeclaringType(), method, _names);
            if (!_points.TryGetValue(token, out var points))
            {
                _points[token] = points = SourcePoints.Of(_pdb, method);
            }

            // Without an offset still the file: where the method is, not where in it.
            var (document, line) = SourcePoints.Locate(_pdb, points, ilOffset < 0 ? int.MaxValue : ilOffset);
            return (caller.Type, caller.Method, document, ilOffset < 0 ? null : line);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The base type of a type of this assembly and the assembly it is in; null for an unknown type.</summary>
    internal TypeName? BaseOf(string type)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_bases is null)
        {
            _bases = new Dictionary<string, TypeName>(StringComparer.Ordinal);
            foreach (var handle in _reader.TypeDefinitions)
            {
                var definition = _reader.GetTypeDefinition(handle);
                if (!definition.BaseType.IsNil)
                {
                    _bases.TryAdd(_names.Of(handle).Name, _names.Of(definition.BaseType));
                }
            }
        }

        return _bases.TryGetValue(type, out var found) ? found : null;
    }

    public void Dispose()
    {
        _disposed = true;
        _pdbProvider?.Dispose();
        _pe.Dispose();
    }
}
