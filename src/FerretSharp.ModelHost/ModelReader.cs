using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using FerretSharp.Core.ClrModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FerretSharp.ModelHost;

/// <summary>The EF Core model as <see cref="ModelExport"/>: what FerretSharp needs, in plain data.</summary>
internal static class ModelReader
{
    public static ModelExport Read(IModel model, Type contextType, string createdBy)
    {
        var efVersion = typeof(DbContext).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0]
            ?? typeof(DbContext).Assembly.GetName().Version?.ToString() ?? "?";

        // DbSet properties of the context, for generated code (db.Kunden instead of db.Set<Kunde>()); the first one wins.
        var dbSets = new Dictionary<Type, string>();
        foreach (var property in contextType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            {
                dbSets.TryAdd(property.PropertyType.GetGenericArguments()[0], property.Name);
            }
        }

        var filtered = FilterMembers.Of(model);
        var entities = model.GetEntityTypes()
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => ReadEntity(e, filtered) with { DbSet = e.HasSharedClrType ? null : dbSets.GetValueOrDefault(e.ClrType) })
            .ToList();
        return new ModelExport(ModelExport.CurrentFormatVersion, efVersion, contextType.FullName ?? contextType.Name, createdBy,
            model.GetDefaultSchema(), entities, CultureInfo.CurrentUICulture.Name);
    }

    /// <summary>
    /// <c>FindDiscriminatorProperty()</c>, looked up by name: EF Core 10 moved it from <see cref="IEntityType"/> to its base
    /// <see cref="ITypeBase"/>. The host is compiled against 8.0, and the runtime does not look for an interface's method in
    /// the interface's bases – called directly, no model of a project on EF Core 10 loaded. Which members of EF the host may
    /// name: <c>ModelHostReferencesTests</c>.
    /// </summary>
    private static readonly MethodInfo? FindDiscriminator = typeof(IEntityType).GetInterfaces().Prepend(typeof(IEntityType))
        .Select(i => i.GetMethod("FindDiscriminatorProperty", Type.EmptyTypes)).FirstOrDefault(m => m is not null);

    private static EntityExport ReadEntity(IEntityType entity, IReadOnlyCollection<(Type Type, string Member)> filtered)
    {
        var table = entity.GetTableName();
        var schema = entity.GetSchema();
        var view = entity.GetViewName();
        var viewSchema = entity.GetViewSchema();
        // An entity can be mapped to a table and a view at once: queries use the view, SaveChanges the table. Column names
        // may differ between them, so both are read.
        StoreObjectIdentifier? store = table is not null ? StoreObjectIdentifier.Table(table, schema)
            : view is not null ? StoreObjectIdentifier.View(view, viewSchema)
            : null;
        StoreObjectIdentifier? viewStore = view is not null ? StoreObjectIdentifier.View(view, viewSchema) : null;

        // What EF reads whatever the code does (deep review 3.84.0 clr-model, MD3): the token of every update, the column that
        // tells derived types apart, and what the query filters name – a foreign key through its navigations, too.
        var inFilters = filtered.Where(f => f.Type.IsAssignableFrom(entity.ClrType) || entity.ClrType.IsAssignableFrom(f.Type))
            .Select(f => f.Member).ToHashSet(StringComparer.Ordinal);
        var discriminator = TryGet(() => FindDiscriminator?.Invoke(entity, null));
        bool NeededByEf(IProperty property) =>
            property.IsConcurrencyToken || ReferenceEquals(property, discriminator) || inFilters.Contains(property.Name)
            || property.GetContainingForeignKeys().Any(k =>
                (k.DependentToPrincipal is { } navigation && filtered.Any(f => f.Member == navigation.Name && f.Type.IsAssignableFrom(k.DeclaringEntityType.ClrType)))
                || (k.PrincipalToDependent is { } inverse && filtered.Any(f => f.Member == inverse.Name && f.Type.IsAssignableFrom(k.PrincipalEntityType.ClrType))));

        var properties = entity.GetProperties()
            .Select(p => ReadProperty(p, store, viewStore) with { NeededByEf = NeededByEf(p) ? true : null })
            .ToList();
        var foreignKeys = entity.GetForeignKeys().Select(fk => new ForeignKeyExport(
            fk.Properties.Select(p => p.Name).ToList(),
            fk.PrincipalEntityType.Name,
            fk.PrincipalKey.Properties.Select(p => p.Name).ToList(),
            fk.DependentToPrincipal?.Name,
            fk.PrincipalToDependent?.Name,
            fk.IsUnique)).ToList();

        // The name says what the CLR type does not (deep review 3.84.0 clr-model, MD11): the join entity of a many-to-many is a
        // Dictionary<string, object>, and the full name of a closed generic type holds the assembly names of its arguments.
        var queriedByName = entity.HasSharedClrType && !entity.IsOwned();
        return new EntityExport(
            entity.Name,
            entity.IsPropertyBag ? TypeLike(entity.Name) : FullName(entity.ClrType),
            entity.IsOwned(),
            entity.BaseType?.Name,
            table,
            schema,
            view,
            viewSchema,
            properties,
            entity.FindPrimaryKey()?.Properties.Select(p => p.Name).ToList() ?? [],
            foreignKeys,
            OtherColumns: OtherColumns(entity, store, viewStore) is { Count: > 0 } others ? others : null,
            SplitTables: SplitTables(entity) is { Count: > 0 } split ? split : null,
            SetType: queriedByName || entity.ClrType.IsGenericType ? TypeName(entity.ClrType) : null,
            IsSharedType: queriedByName,
            SkipNavigations: entity.GetSkipNavigations().Select(n => new SkipNavigationExport(n.Name, n.TargetEntityType.Name, n.JoinEntityType?.Name)).ToList(),
            RequiredMembers: RequiredMembers(entity.ClrType),
            IsAbstract: entity.ClrType.IsAbstract);
    }

    /// <summary>The members with the keyword <c>required</c> – by name: a project for an older framework brings the attribute itself.</summary>
    private static List<string>? RequiredMembers(Type type)
    {
        var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.RequiredMemberAttribute"))
            .Select(p => p.Name).ToList();
        return members.Count > 0 ? members : null;
    }

    /// <summary>
    /// Columns of the entity's table that EF maps without a property of the entity (deep review 3.84.0 clr-model, MD10): those of its
    /// complex types, and the one that holds an owned type as JSON.
    /// </summary>
    private static List<OtherColumnExport> OtherColumns(IEntityType entity, StoreObjectIdentifier? store, StoreObjectIdentifier? viewStore)
    {
        var columns = new List<OtherColumnExport>();
        AddComplex(entity, "");
        if (entity.FindAnnotation(RelationalAnnotationNames.ContainerColumnName)?.Value is string container)
        {
            columns.Add(new OtherColumnExport(entity.FindOwnership()?.PrincipalToDependent?.Name ?? TypeLike(entity.ClrType.Name), container, viewStore is null ? null : container));
        }

        return columns;

        void AddComplex(ITypeBase type, string path)
        {
            foreach (var complex in type.GetComplexProperties())
            {
                var at = $"{path}{complex.Name}.";
                columns.AddRange(complex.ComplexType.GetProperties().Select(p => new OtherColumnExport(
                    at + p.Name, store is { } s ? p.GetColumnName(s) : p.GetColumnName(), viewStore is { } v ? p.GetColumnName(v) : null)));
                AddComplex(complex.ComplexType, at);
            }
        }
    }

    /// <summary>The further tables and views of an entity split over several (<c>SplitToTable</c>, <c>SplitToView</c>).</summary>
    private static List<SplitTableExport> SplitTables(IEntityType entity) =>
        entity.GetMappingFragments(StoreObjectType.Table).Select(f => new SplitTableExport(f.StoreObject.Name, f.StoreObject.Schema))
            .Concat(entity.GetMappingFragments(StoreObjectType.View).Select(f => new SplitTableExport(f.StoreObject.Name, f.StoreObject.Schema, IsView: true)))
            .ToList();

    /// <summary><c>Shop.Entry`1</c> for <c>Entry&lt;int&gt;</c>, as the compiled code names it too.</summary>
    private static string FullName(Type type)
    {
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        return definition.FullName ?? definition.Name;
    }

    /// <summary>An entity name for the place of a type name: a model file takes no other characters there.</summary>
    private static string TypeLike(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '_' or '.' ? c : '_'));

    private static PropertyExport ReadProperty(IProperty property, StoreObjectIdentifier? store, StoreObjectIdentifier? viewStore)
    {
        var clrType = property.ClrType;
        var underlying = Nullable.GetUnderlyingType(clrType) ?? clrType;
        var userConverter = property.GetValueConverter();
        var mapping = TryGet(property.FindTypeMapping);
        // EF converts enums with a converter of its own even without configuration (EnumToNumberConverter).
        var converter = userConverter ?? mapping?.Converter;
        // Facets only as configured: the provider's defaults (NVARCHAR2(2000) for every string) would make every column
        // differ. A configured store type (HasColumnType("NUMBER(12,2)")) carries its facets in the parsed type mapping.
        var storeType = property.FindAnnotation(RelationalAnnotationNames.ColumnType)?.Value is string
            ? TryGet(property.FindRelationalTypeMapping)
            : null;

        return new PropertyExport(
            property.Name,
            PropertyTypeName(underlying),
            property.IsNullable,
            // No C# property to read either: an indexer's (a join entity without a class) and one mapped to a field only.
            property.PropertyInfo is null || property.IsIndexerProperty(),
            store is { } s ? property.GetColumnName(s) : property.GetColumnName(),
            TryGet(property.GetColumnType),
            userConverter is null ? null : PropertyTypeName(userConverter.GetType()),
            converter is null ? null : TypeName(converter.ProviderClrType),
            underlying.IsEnum && underlying.IsDefined(typeof(FlagsAttribute), false),
            // A target type alone (HasConversion<string>()) is configured too, EF then picks the converter (deep review 3.84.0 clr-model, MD15).
            Values(underlying, property.GetProviderClrType() is null ? userConverter : converter, converter),
            viewStore is { } v ? property.GetColumnName(v) : null,
            TryGetValue(property.GetMaxLength) ?? storeType?.Size,
            TryGetValue(property.GetPrecision) ?? storeType?.Precision,
            TryGetValue(property.GetScale) ?? storeType?.Scale,
            store is { } nullableIn ? TryGetValue(() => (bool?)property.IsColumnNullable(nullableIn)) : null,
            ConverterNeedsInstance: userConverter?.GetType() is { } own && (!IsReachable(own) || own.GetConstructor(Type.EmptyTypes) is null));
    }

    /// <summary>Code outside its class can name the type: neither it nor a class around it is private or protected.</summary>
    private static bool IsReachable(Type type) =>
        !type.IsNestedPrivate && !type.IsNestedFamily && !type.IsNestedFamANDAssem && (type.DeclaringType is not { } outer || IsReachable(outer));

    private static T? TryGetValue<T>(Func<T?> read)
        where T : struct
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Every enum member (and true/false of a converted bool) with the value the project stores for it.</summary>
    private static List<ValueMapping>? Values(Type type, ValueConverter? configured, ValueConverter? converter)
    {
        if (type.IsEnum)
        {
            var integral = Enum.GetUnderlyingType(type);
            return Enum.GetValues(type).Cast<object>()
                .Select(value => Enum.GetName(type, value) ?? value.ToString()!)
                .Select(name => (Name: name, Value: Enum.Parse(type, name)))
                .Select(member => new ValueMapping(
                    member.Name,
                    Invariant(Convert.ChangeType(member.Value, integral, CultureInfo.InvariantCulture)) ?? "",
                    Provider(converter, member.Value, () => Convert.ChangeType(member.Value, integral, CultureInfo.InvariantCulture)),
                    DisplayName(type, member.Name)))
                .ToList();
        }

        if (type == typeof(bool) && configured is not null)
        {
            return [new ValueMapping("false", "False", Provider(configured, false, () => false)),
                    new ValueMapping("true", "True", Provider(configured, true, () => true))];
        }

        return null;
    }

    /// <summary>
    /// <c>[Display(Name = …)]</c> of an enum member; with <c>ResourceType</c> the text comes from the project's resources
    /// in the current UI culture (satellite assemblies included). Null without the attribute or if the resource is missing.
    /// </summary>
    private static string? DisplayName(Type type, string member)
    {
        try
        {
            var text = type.GetField(member, BindingFlags.Public | BindingFlags.Static)?.GetCustomAttribute<DisplayAttribute>()?.GetName();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception)
        {
            return null; // ResourceType without that property, resources not loadable: the member name stays
        }
    }

    private static string? Provider(ValueConverter? converter, object value, Func<object> fallback)
    {
        try
        {
            return Invariant(converter is null ? fallback() : converter.ConvertToProvider(value));
        }
        catch (Exception)
        {
            return null; // a converter that cannot convert this value: shown as unknown, not fatal
        }
    }

    private static string? Invariant(object? value) => value switch
    {
        null => null,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static T? TryGet<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A property's type or converter as code outside its class writes it: <c>Kunde.Art</c> for an enum inside Kunde (deep review 3.84.0
    /// code-write, GD14). Only here – a type a script of the LINQ console declares is nested in the compiler's own class.
    /// </summary>
    private static string PropertyTypeName(Type type) =>
        type is { IsNested: true, IsGenericType: false, DeclaringType: { IsGenericType: false } outer } ? $"{PropertyTypeName(outer)}.{type.Name}" : TypeName(type);

    /// <summary>C# spelling: keywords for built-in types, generic arguments, arrays.</summary>
    internal static string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return TypeName(inner) + "?";
        }

        if (type.IsArray)
        {
            return TypeName(type.GetElementType()!) + "[]";
        }

        if (Keywords.TryGetValue(type, out var keyword))
        {
            return keyword;
        }

        // Projections of the LINQ console (new { a.Id, a.Name }): the compiler's name says nothing, the properties do.
        if (type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal))
        {
            return "{ " + string.Join(", ", type.GetProperties().Select(p => p.Name)) + " }";
        }

        if (!type.IsGenericType)
        {
            return type.Name;
        }

        // A type inside a generic one has the arguments of both and may take none itself, so its name has no backtick
        // (code review of R21, 2: Audit<int>.Line ended the whole export).
        var arguments = type.GetGenericArguments();
        var outer = type.DeclaringType?.GetGenericArguments().Length ?? 0;
        var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
        var own = tick < 0 ? type.Name : $"{type.Name[..tick]}<{string.Join(", ", arguments.Skip(outer).Select(TypeName))}>";
        return outer == 0 ? own : $"{TypeName(type.DeclaringType!.MakeGenericType(arguments[..outer]))}.{own}";
    }

    private static readonly Dictionary<Type, string> Keywords = new()
    {
        [typeof(bool)] = "bool", [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte", [typeof(short)] = "short",
        [typeof(ushort)] = "ushort", [typeof(int)] = "int", [typeof(uint)] = "uint", [typeof(long)] = "long",
        [typeof(ulong)] = "ulong", [typeof(float)] = "float", [typeof(double)] = "double", [typeof(decimal)] = "decimal",
        [typeof(char)] = "char", [typeof(string)] = "string", [typeof(object)] = "object",
    };
}
