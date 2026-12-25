using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>
/// The model host is compiled against EF Core 8.0 and runs with the EF Core of the linked project. A member that a later
/// version moved to a base interface is missing at run time (code review of R21, 1: <c>IEntityType.FindDiscriminatorProperty</c>
/// and EF Core 10), and no model loads. The tests have no EF Core 9 or 10 at hand, so <c>EfMembers.txt</c> lists what was
/// compared with the real packages.
/// </summary>
/// <remarks>
/// A new member fails <see cref="The_host_names_only_members_of_ef_core_compared_with_later_versions"/>. Then: in a throwaway
/// project outside the repository reference <c>Microsoft.EntityFrameworkCore.Relational</c> 9 (or 10) with
/// <c>CopyLocalLockFileAssemblies</c>, build it, set <c>FERRET_EF_FOLDERS</c> to its output folders (separated like
/// <c>PATH</c>) and run <see cref="Later_versions_of_ef_core_have_every_member_there"/> with <c>-explicit only</c>. If it
/// passes, add the member to the list; if not, look it up by name, as <c>ModelReader.FindDiscriminator</c> does.
/// </remarks>
public sealed class ModelHostReferencesTests
{
    private const string EfNamespace = "Microsoft.EntityFrameworkCore.";

    private static readonly string List = Path.Combine(Repository.Root, "tests", "FerretSharp.Core.Tests", "ClrModel", "Host", "EfMembers.txt");

    private static string HostPath
    {
        get
        {
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
            return Path.Combine(Repository.Root, "src", "FerretSharp.ModelHost", "bin", configuration, "net8.0", "FerretSharp.ModelHost.dll");
        }
    }

    [Fact]
    public void The_host_names_only_members_of_ef_core_compared_with_later_versions()
    {
        var compared = File.ReadLines(List).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        using var host = new Metadata(HostPath);
        var named = host.EfReferences().Select(r => r.ToString()).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(named, n => n.StartsWith(EfNamespace + "Metadata.IEntityType.", StringComparison.Ordinal)); // it did read the host
        Findings.AssertNone([
            .. named.Except(compared).Select(n => $"not compared with later versions of EF Core (see the remarks of this class): {n}"),
            .. compared.Except(named).Select(n => $"no longer used, remove it from EfMembers.txt: {n}")]);
    }

    [Fact(Explicit = true)]
    public void Later_versions_of_ef_core_have_every_member_there()
    {
        var folders = (Environment.GetEnvironmentVariable("FERRET_EF_FOLDERS") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(folders);
        using var host = new Metadata(HostPath);
        foreach (var folder in folders)
        {
            var assemblies = Directory.GetFiles(folder, "Microsoft.EntityFrameworkCore*.dll").Select(f => new Metadata(f)).ToList();
            Assert.NotEmpty(assemblies);
            var types = assemblies.SelectMany(a => a.Types()).ToLookup(t => t.Name, t => (t.Assembly, t.Type), StringComparer.Ordinal);
            Findings.AssertNone([.. host.EfReferences().Where(r => !IsThere(r)).Select(r => $"{folder}: {r}")]);
            assemblies.ForEach(a => a.Dispose());

            // As the runtime looks it up: in the type and its base classes, never in the bases of an interface.
            bool IsThere(EfReference reference)
            {
                for (var name = reference.Type; name is not null && types[name].FirstOrDefault() is { Assembly: { } assembly } at;)
                {
                    if (reference.Member is null || assembly.Members(at.Type).Contains(reference.Member))
                    {
                        return true;
                    }

                    name = at.Type.BaseType.IsNil ? null : Open(assembly.Name(at.Type.BaseType));
                }

                return false;
            }
        }
    }

    /// <summary>The generic type itself: a member belongs to the definition, not to <c>DbSet`1&lt;…&gt;</c>.</summary>
    private static string Open(string type) => type.Split('<')[0];

    /// <summary>A type of EF Core (<paramref name="Member"/> null), or a member of it with its signature.</summary>
    private sealed record EfReference(string Type, string? Member)
    {
        public override string ToString() => Member is null ? Type : $"{Type}.{Member}";
    }

    /// <summary>An assembly's types and members by name, read without loading it.</summary>
    private sealed class Metadata : ISignatureTypeProvider<string, object?>, IDisposable
    {
        private readonly PEReader _pe;
        private readonly MetadataReader _reader;

        public Metadata(string path)
        {
            _pe = new PEReader(File.OpenRead(path));
            _reader = _pe.GetMetadataReader();
        }

        public void Dispose() => _pe.Dispose();

        public IEnumerable<EfReference> EfReferences() =>
            _reader.TypeReferences.Select(t => new EfReference(Name(t), null))
                .Concat(_reader.MemberReferences.Select(_reader.GetMemberReference).Select(m => new EfReference(Open(Name(m.Parent)),
                    _reader.GetString(m.Name) + (m.GetKind() == MemberReferenceKind.Method ? Text(m.DecodeMethodSignature(this, null)) : " " + m.DecodeFieldSignature(this, null)))))
                .Concat(Overrides())
                .Where(r => r.Type.StartsWith(EfNamespace, StringComparison.Ordinal))
                .Distinct();

        /// <summary>
        /// The methods a class of the host overrides, as those of its base class: no reference names them. With another signature there
        /// EF Core would no longer call the interceptors that keep the commands of the LINQ console from the database.
        /// </summary>
        private IEnumerable<EfReference> Overrides() =>
            from type in _reader.TypeDefinitions.Select(_reader.GetTypeDefinition)
            where type.BaseType.Kind is HandleKind.TypeReference or HandleKind.TypeSpecification
            from method in type.GetMethods().Select(_reader.GetMethodDefinition)
            where (method.Attributes & (MethodAttributes.Virtual | MethodAttributes.NewSlot)) == MethodAttributes.Virtual
            select new EfReference(Open(Name(type.BaseType)), _reader.GetString(method.Name) + Text(method.DecodeSignature(this, null)));

        public IEnumerable<(string Name, Metadata Assembly, TypeDefinition Type)> Types() =>
            _reader.TypeDefinitions.Select(h => (Name(h), this, _reader.GetTypeDefinition(h)));

        public HashSet<string> Members(TypeDefinition type) =>
        [
            .. type.GetMethods().Select(_reader.GetMethodDefinition).Select(m => _reader.GetString(m.Name) + Text(m.DecodeSignature(this, null))),
            .. type.GetFields().Select(_reader.GetFieldDefinition).Select(f => _reader.GetString(f.Name) + " " + f.DecodeSignature(this, null)),
        ];

        public string Name(EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    var definition = _reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                    return definition.IsNested ? $"{Name(definition.GetDeclaringType())}+{_reader.GetString(definition.Name)}" : Full(definition.Namespace, definition.Name);
                case HandleKind.TypeReference:
                    var reference = _reader.GetTypeReference((TypeReferenceHandle)handle);
                    return reference.ResolutionScope.Kind == HandleKind.TypeReference ? $"{Name(reference.ResolutionScope)}+{_reader.GetString(reference.Name)}" : Full(reference.Namespace, reference.Name);
                case HandleKind.TypeSpecification:
                    return _reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null);
                default:
                    return "?"; // a member of a module or a vararg call: none of EF
            }
        }

        private string Full(StringHandle ns, StringHandle name) => ns.IsNil ? _reader.GetString(name) : $"{_reader.GetString(ns)}.{_reader.GetString(name)}";

        private static string Text(MethodSignature<string> signature) =>
            $"{(signature.GenericParameterCount > 0 ? $"``{signature.GenericParameterCount}" : "")}({string.Join(", ", signature.ParameterTypes)}) : {(signature.Header.IsInstance ? "" : "static ")}{signature.ReturnType}";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => Name(handle);

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => Name(handle);

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => Name(handle);

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => $"{genericType}<{string.Join(", ", typeArguments)}>";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[{new string(',', shape.Rank - 1)}]";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr" + Text(signature);

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
    }
}
