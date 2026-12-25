using System.Collections.Concurrent;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>One use of an entity's property or table, as the views show it (WP-40).</summary>
/// <param name="Assembly">The assembly the code is compiled into.</param>
/// <param name="IsTest">The assembly is a test project: shown apart, not counted for "unused".</param>
/// <param name="IsMapping">
/// Mapping code, not use: an <c>IEntityTypeConfiguration&lt;T&gt;</c>, the context's <c>OnModelCreating</c> or its DbSet
/// properties. Not counted for "unused"; WP-41 finds the configuration through it.
/// </param>
/// <param name="Via">The base class or interface the code names (<c>EntityBase.Id</c>); null if it names the entity itself.</param>
/// <param name="Navigation">
/// The navigation the use goes through, as <c>Entity.Navigation</c> (<c>Order.Customer</c>, the inverse side
/// <c>Customer.Orders</c>); null for a use of the property or table itself.
/// </param>
public sealed record CodeUsage(CodeUse Use, string Assembly, bool IsTest, bool IsMapping, string? Via, string? Navigation = null);

/// <summary>What the index says about a column nobody may delete by mistake: only <see cref="Unused"/> is a finding.</summary>
public enum CodeUseState
{
    /// <summary>Code uses it outside tests and mapping, or EF Core needs it (keys, <see cref="PropertyExport.NeededByEf"/>).</summary>
    Used,

    /// <summary>All code that could use it was read, and none outside tests and mapping does.</summary>
    Unused,

    /// <summary>No property code could name: a shadow property, one mapped to a field, a key of a dictionary. Only strings reach it.</summary>
    NoGetter,

    /// <summary>The entity, or a base class or interface that may declare the property, is outside the projects read.</summary>
    TypeNotRead,

    /// <summary>The index was built for another build of the model: it may not know the property yet.</summary>
    OtherModel,
}

/// <summary>
/// A column of the database in the code: one answer for every view, the designer and the agents. Several entities may map it
/// (derived types, owned types, table splitting) – the uses of all of them are the column's.
/// </summary>
/// <param name="Entity">The first entity mapping it, owning ones before owned.</param>
/// <param name="Property">Its property there.</param>
public sealed record ColumnUse(EntityExport Entity, PropertyExport Property, IReadOnlyList<CodeUsage> Uses, CodeUseState State);

/// <summary>
/// The uses of the C# model's entities in the solution's compiled code (WP-40, ADR 0030): built from what
/// <see cref="IlUsageScanner"/> found and the model export, which names each entity's CLR type and properties. Inheritance
/// across the scanned assemblies counts: a use of <c>EntityBase.Id</c> or <c>IHasName.Name</c> is a use of the property in
/// every entity deriving from it.
/// </summary>
public sealed class CodeUsageIndex
{
    private const string DbContextType = "Microsoft.EntityFrameworkCore.DbContext";

    private const string ConfigurationType = "Microsoft.EntityFrameworkCore.IEntityTypeConfiguration`1";

    private static readonly string[] ModelMethods = ["OnModelCreating", "ConfigureConventions"];

    private readonly Dictionary<(string Type, string Member), List<CodeUsage>> _byMember = [];
    private readonly Dictionary<string, TypeLink> _types = new(StringComparer.Ordinal);
    // Filled while reading: the views read on the render thread, the agent tools (WP-99) on a pool thread at the same time.
    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _ancestors = new(StringComparer.Ordinal);

    /// <summary>(entity name, property) of every key: primary keys and the keys foreign keys point to, built once.</summary>
    private readonly HashSet<(string Entity, string Property)> _keys = [];

    private CodeUsageIndex(ModelExport model, IReadOnlyList<AssemblyUses> assemblies)
    {
        Model = model;
        foreach (var entity in model.Entities)
        {
            _keys.UnionWith(entity.PrimaryKey.Select(p => (entity.Name, p)));
            _keys.UnionWith(entity.ForeignKeys.SelectMany(k => k.PrincipalProperties.Select(p => (k.PrincipalEntity, p))));
        }

        foreach (var type in assemblies.SelectMany(a => a.Types))
        {
            _types.TryAdd(type.Type, type);
        }

        foreach (var assembly in assemblies)
        {
            foreach (var use in assembly.Uses)
            {
                var key = (use.Type, use.Member);
                if (!_byMember.TryGetValue(key, out var list))
                {
                    _byMember[key] = list = [];
                }

                list.Add(new CodeUsage(use, assembly.AssemblyName, assembly.IsTest, IsMapping(use), null));
            }
        }
    }

    public ModelExport Model { get; }

    public static CodeUsageIndex Build(ModelExport model, IReadOnlyList<AssemblyUses> assemblies) => new(model, assemblies);

    /// <summary>Reads, writes and expression trees of the property, through the entity or a base class or interface of it.</summary>
    public IReadOnlyList<CodeUsage> ForProperty(EntityExport entity, string property) =>
        Uses(entity.ClrType, property)
            .Where(u => u.Use.Kind != CodeUseKind.Query)
            .OrderBy(u => u, Order)
            .ToList();

    /// <summary>The uses of a member through the type itself and, marked with it, through each base class and interface.</summary>
    private IEnumerable<CodeUsage> Uses(string clrType, string member) =>
        Ancestors(clrType)
            .Prepend(clrType)
            .SelectMany(type => (_byMember.GetValueOrDefault((type, member)) ?? [])
                .Select(u => type == clrType ? u : u with { Via = type }));

    /// <summary>
    /// The column's uses: those of the property and, for a foreign key property, those of its navigations, also the inverse
    /// one (EF joins over the key, <c>order.Customer</c> needs <c>CustomerId</c>). A shadow foreign key has only these.
    /// </summary>
    public IReadOnlyList<CodeUsage> ForColumn(EntityExport entity, string property)
    {
        return ForProperty(entity, property)
            .Concat(NavigationsOver(entity, property).SelectMany(n => ThroughNavigation(n.Entity, n.Navigation)))
            .OrderBy(u => u, Order)
            .ToList();
    }

    /// <summary>The navigations of the foreign keys the property is part of, on either side, with the entity that has them.</summary>
    private IEnumerable<(EntityExport Entity, string Navigation)> NavigationsOver(EntityExport entity, string property)
    {
        foreach (var key in entity.ForeignKeys.Where(k => k.Properties.Contains(property, StringComparer.Ordinal)))
        {
            if (key.Navigation is { } navigation)
            {
                yield return (entity, navigation);
            }

            if (key.InverseNavigation is { } inverse && EntityNamed(key.PrincipalEntity) is { } principal)
            {
                yield return (principal, inverse);
            }

            foreach (var other in Model.Entities)
            {
                foreach (var skip in (other.SkipNavigations ?? []).Where(n => n.JoinEntity == entity.Name))
                {
                    yield return (other, skip.Name);
                }
            }
        }
    }

    /// <summary>Queries of the entity's table: <c>Set&lt;T&gt;()</c> and reads of the context's DbSet property.</summary>
    /// <remarks>Also through an interface or base class of the context (<c>IAppDbContext.Customers</c>, deep review 3.84.0 clr-model, MD6).</remarks>
    public IReadOnlyList<CodeUsage> ForEntity(EntityExport entity)
    {
        var sets = _byMember.GetValueOrDefault((entity.ClrType, "")) ?? [];
        return sets.Concat(entity.DbSet is { } name ? Uses(Model.ContextType, name) : []).OrderBy(u => u, Order).ToList();
    }

    /// <summary>
    /// The column of the table in the code; null if no entity maps it. Asked for with <paramref name="mapping"/>: the views get
    /// a new model before the index is read again, and an index that does not know a property yet must not call it unused
    /// (deep review 3.84.0 clr-model, MS5).
    /// </summary>
    public ColumnUse? ForColumn(ClrModelMapping mapping, TableRef table, string column)
    {
        var mapped = mapping.EntitiesOf(table)
            .Where(e => e.Properties.ContainsKey(column))
            .Select(e => (e.Entity, Property: e.Properties[column]))
            .ToList();
        if (mapped.Count == 0)
        {
            return null;
        }

        // The least certain answer wins over "unused": one entity whose code was not read is enough.
        var states = mapped.Select(m => StateOf(m.Entity, m.Property)).ToHashSet();
        var state = states.Contains(CodeUseState.Used) ? CodeUseState.Used
            : !ReferenceEquals(mapping.Model, Model) ? CodeUseState.OtherModel
            : states.Contains(CodeUseState.TypeNotRead) ? CodeUseState.TypeNotRead
            : states.Contains(CodeUseState.NoGetter) ? CodeUseState.NoGetter
            : CodeUseState.Unused;
        return new ColumnUse(mapped[0].Entity, mapped[0].Property, EachOnce(mapped.SelectMany(m => ForColumn(m.Entity, m.Property.Name))), state);
    }

    /// <summary>Queries of the table (<see cref="ForEntity(EntityExport)"/>), of every entity on it: derived ones and those sharing it.</summary>
    public IReadOnlyList<CodeUsage> QueriesOf(ClrModelMapping mapping, TableRef table) =>
        EachOnce(WholeRowsOf(mapping, table).SelectMany(ForEntity));

    /// <summary>Navigations loading the table's rows (<see cref="NavigationsTo(EntityExport)"/>), to every entity on it.</summary>
    public IReadOnlyList<CodeUsage> NavigationsTo(ClrModelMapping mapping, TableRef table) =>
        EachOnce(WholeRowsOf(mapping, table).SelectMany(NavigationsTo));

    /// <summary>
    /// The entities that stand for the table's rows: an owned type beside its owner is some columns of them, one with a table of
    /// its own (<c>OwnsMany</c>) is what the table holds (code review of R21, 3).
    /// </summary>
    private static List<EntityExport> WholeRowsOf(ClrModelMapping mapping, TableRef table)
    {
        var entities = mapping.EntitiesOf(table).Select(e => e.Entity).ToList();
        return entities.Exists(e => !e.IsOwned) ? entities.FindAll(e => !e.IsOwned) : entities;
    }

    /// <summary>
    /// The uses of several entities, each place once: a property of the base class is found through every derived type; the
    /// entity the code names is kept.
    /// </summary>
    private static List<CodeUsage> EachOnce(IEnumerable<CodeUsage> ofSeveral) =>
        ofSeveral
            .GroupBy(u => (u.Use, u.Assembly, Through: u.Navigation is not null))
            .Select(g => g.FirstOrDefault(u => u.Via is null) ?? g.First())
            .OrderBy(u => u, Order)
            .ToList();

    /// <summary>
    /// Navigations that load the entity's rows (<c>order.Customer</c>, <c>Include(o => o.Customer)</c>; the inverse side
    /// <c>customer.Orders</c> for orders): EF joins the table without a <c>Set&lt;T&gt;()</c> of it.
    /// </summary>
    public IReadOnlyList<CodeUsage> NavigationsTo(EntityExport entity)
    {
        var uses = Enumerable.Empty<CodeUsage>();
        foreach (var dependent in Model.Entities)
        {
            foreach (var key in dependent.ForeignKeys)
            {
                if (key.PrincipalEntity == entity.Name && key.Navigation is { } navigation)
                {
                    uses = uses.Concat(ThroughNavigation(dependent, navigation));
                }

                if (dependent.Name == entity.Name && key.InverseNavigation is { } inverse && EntityNamed(key.PrincipalEntity) is { } principal)
                {
                    uses = uses.Concat(ThroughNavigation(principal, inverse));
                }
            }

            // article.Tags loads the tags and the rows of the join table (deep review 3.84.0 clr-model, MD16).
            foreach (var skip in (dependent.SkipNavigations ?? []).Where(n => n.TargetEntity == entity.Name || n.JoinEntity == entity.Name))
            {
                uses = uses.Concat(ThroughNavigation(dependent, skip.Name));
            }
        }

        return EachOnce(uses);
    }

    /// <summary>
    /// No use of the column (<see cref="ForColumn(EntityExport, string)"/>, navigations included) outside tests and mapping
    /// code, and all code that could use it was read (<see cref="StateOf"/>).
    /// </summary>
    public bool IsUnused(EntityExport entity, PropertyExport property) => StateOf(entity, property) == CodeUseState.Unused;

    /// <summary>
    /// Never "unused": keys – the primary key and a key other entities' foreign keys point to – and what else EF needs whether
    /// code reads it or not (found in the E2E: every primary key was marked; deep review 3.84.0 clr-model, MD3), and whatever
    /// the scan could not have seen (MD4): a false "unused" costs the user a column.
    /// </summary>
    public CodeUseState StateOf(EntityExport entity, PropertyExport property)
    {
        if (property.NeededByEf == true || _keys.Contains((entity.Name, property.Name))
            || ForColumn(entity, property.Name).Any(u => !u.IsTest && !u.IsMapping))
        {
            return CodeUseState.Used;
        }

        // The navigations of a foreign key are its uses: each of them must have been in sight, too.
        var states = NavigationsOver(entity, property.Name).Select(n => Visible(n.Entity.ClrType, n.Navigation))
            .Prepend(property.IsShadow ? CodeUseState.NoGetter : Visible(entity.ClrType, property.Name))
            .ToList();
        return states.Contains(CodeUseState.TypeNotRead) ? CodeUseState.TypeNotRead : states[0];
    }

    /// <summary>
    /// Whether the scan sees every use of a member through the type (<see cref="CodeUseState.Unused"/>: it does). Only uses of
    /// types of the solution are kept: a type that was not read, a property declared in a base class that was not, or one that
    /// implements a member of such a class or interface may be used without a trace.
    /// </summary>
    private CodeUseState Visible(string clrType, string member)
    {
        if (!_types.ContainsKey(clrType))
        {
            return CodeUseState.TypeNotRead;
        }

        var ancestors = Ancestors(clrType);
        var notRead = ancestors.Any(a => !_types.ContainsKey(a) && !a.StartsWith("System.", StringComparison.Ordinal));
        var declaring = ancestors.Prepend(clrType)
            .Select(t => _types.GetValueOrDefault(t))
            .Where(t => t?.Properties.Contains(member, StringComparer.Ordinal) == true)
            .ToList();
        return declaring.Count == 0 ? (notRead ? CodeUseState.TypeNotRead : CodeUseState.NoGetter)
            : notRead && declaring.Any(t => t!.VirtualProperties.Contains(member, StringComparer.Ordinal)) ? CodeUseState.TypeNotRead
            : CodeUseState.Unused;
    }

    /// <summary>Test code uses the column (<see cref="ForColumn(EntityExport, string)"/>): for an unused one, "only in tests" (WP-72).</summary>
    public bool IsUsedInTests(EntityExport entity, PropertyExport property) => ForColumn(entity, property.Name).Any(u => u.IsTest);

    /// <summary>Every mapped, non-shadow property without a use outside tests and mapping code (the report).</summary>
    public IReadOnlyList<(EntityExport Entity, PropertyExport Property)> Unused() =>
        Model.Entities
            .Where(e => !e.IsOwned)
            .SelectMany(e => e.Properties.Where(p => p.Column is not null && IsUnused(e, p)).Select(p => (e, p)))
            .ToList();

    private IEnumerable<CodeUsage> ThroughNavigation(EntityExport entity, string navigation) =>
        ForProperty(entity, navigation).Select(u => u with { Navigation = $"{ClrModelMapping.ShortName(entity.ClrType)}.{navigation}" });

    private EntityExport? EntityNamed(string name) => Model.Entities.FirstOrDefault(e => e.Name == name);

    /// <summary>Base classes and interfaces, transitively, as far as the scanned assemblies know them (outside ones by name only).</summary>
    private IReadOnlySet<string> Ancestors(string type)
    {
        if (_ancestors.TryGetValue(type, out var known))
        {
            return known;
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([type]);
        while (pending.TryPop(out var current))
        {
            if (!_types.TryGetValue(current, out var link))
            {
                continue;
            }

            foreach (var parent in link.Interfaces.Prepend(link.BaseType).OfType<string>())
            {
                if (result.Add(parent))
                {
                    pending.Push(parent);
                }
            }
        }

        return _ancestors.GetOrAdd(type, result);
    }

    private bool IsMapping(CodeUse use)
    {
        if (use.InMapping is { } known)
        {
            return known;
        }

        // Of the context's properties only the Set<T>() in them: DbSet<Order> Orders => Set<Order>(). A property that filters
        // (OpenOrders => Orders.Where(…)) is a query like any other (deep review 3.84.0 clr-model, MD3).
        var caller = Ancestors(use.CallerType);
        return caller.Contains(ConfigurationType)
               || (caller.Contains(DbContextType)
                   && (ModelMethods.Contains(use.CallerMethod, StringComparer.Ordinal)
                       || (use.Kind == CodeUseKind.Query && use.CallerMethod.StartsWith("get_", StringComparison.Ordinal))));
    }

    /// <summary>Application code first, then tests and mapping; within, by file and line.</summary>
    private static readonly Comparer<CodeUsage> Order = Comparer<CodeUsage>.Create((a, b) =>
    {
        var group = (a.IsTest || a.IsMapping).CompareTo(b.IsTest || b.IsMapping);
        if (group != 0)
        {
            return group;
        }

        var file = string.Compare(a.Use.Document, b.Use.Document, StringComparison.OrdinalIgnoreCase);
        return file != 0 ? file : Nullable.Compare(a.Use.Line, b.Use.Line);
    });
}
