using System.Text;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>C# for a table the C# model has no entity for (WP-23, stage 3).</summary>
/// <param name="Entity">The entity class.</param>
/// <param name="Configuration">Its <c>IEntityTypeConfiguration</c>.</param>
/// <param name="Notes">Where names, types and converters came from, and what is left to do by hand.</param>
/// <param name="Principals">The entities the class has a navigation to, each once.</param>
public sealed record EntitySuggestion(string Name, string Entity, string Configuration, IReadOnlyList<string> Notes, IReadOnlyList<EntityExport> Principals);

/// <summary>
/// An entity and its configuration from a table, in the style of the linked project as far as the model export shows it
/// (decision of the user, WP-23): every column a property (<see cref="PropertyCode"/>) – an invisible one only if a row
/// needs it (<see cref="TableDetails.ShownByDefault"/>, WP-119) –, the key, a navigation for each
/// foreign key to a table the model maps, <c>ToTable</c>/<c>ToView</c> unless the project names its tables by convention.
/// No usings and short type names, like the other generated code (ADR 0013).
/// </summary>
public static class EntityCode
{
    /// <summary>Share of entities whose table follows the convention above which the project counts as using it.</summary>
    private const double ConventionShare = 0.95;

    /// <summary>
    /// The entity name for a table: its name in PascalCase, without the plural ending the project's own tables and
    /// entities show most (<c>KUNDEN</c> → <c>Kunde</c> where the project has that pattern). Only a suggestion: German
    /// plurals do not follow a rule.
    /// </summary>
    public static string SuggestName(ModelExport model, string table)
    {
        ArgumentNullException.ThrowIfNull(model);
        var name = PropertyCode.PascalCase(table);

        // An ending with the letter before it: Kunden → Kunde teaches "en" → "e", so Adressen → Adresse, but Position stays.
        var rules = model.Entities
            .Where(e => e is { Table: not null, IsOwned: false })
            .Select(e => (Table: PropertyCode.PascalCase(e.Table!), Entity: ClrModelMapping.ShortName(e.ClrType)))
            .Where(p => p.Entity.Length > 1 && p.Table.Length > p.Entity.Length && p.Table.StartsWith(p.Entity, StringComparison.Ordinal))
            .GroupBy(p => (From: p.Table[(p.Entity.Length - 1)..], To: p.Entity[^1..]))
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Key.From.Length)
            .Select(g => g.Key);
        var rule = rules.FirstOrDefault(r => name.EndsWith(r.From, StringComparison.Ordinal) && name.Length > r.From.Length + 2);
        return rule == default ? name : name[..^rule.From.Length] + rule.To;
    }

    /// <param name="mapping">The model laid over the schema: which tables foreign keys point to have entities.</param>
    /// <param name="outgoing">The table's foreign keys.</param>
    public static EntitySuggestion Write(ClrModelMapping mapping, TableDetails table, IReadOnlyList<ForeignKeyInfo> outgoing, string name)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(table);
        name = CSharpCode.Identifier(name.Trim());
        var model = mapping.Model;
        var notes = new List<string>();

        // Properties: one per column, names made unique (two columns may suggest the same name).
        var properties = new List<PropertySuggestion>();
        var used = new HashSet<string>(StringComparer.Ordinal) { name };
        var propertyOf = new Dictionary<string, (string Name, string Type)>(StringComparer.Ordinal);
        foreach (var column in table.Columns)
        {
            if (!table.ShownByDefault(column))
            {
                notes.Add(TextFormat.Format(ClrModelText.EntityInvisibleLeftOut, column.Name));
                continue;
            }

            var suggestion = PropertyCode.Suggest(model, column, KeyOf(mapping, outgoing, column.Name));
            var unique = suggestion.Name;
            for (var n = 2; !used.Add(unique); n++)
            {
                unique = suggestion.Name + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            propertyOf.Add(column.Name, (unique, suggestion.Type));
            properties.Add(unique == suggestion.Name ? suggestion : Rename(suggestion, unique));
            notes.AddRange(suggestion.Notes.Select(note => $"{unique}: {note}"));
        }

        string PropertyOf(string column) => propertyOf[column].Name;

        // Navigations: a foreign key to a table the model maps.
        var navigations = new List<(string Declaration, string Configuration)>();
        var principals = new List<EntityExport>();
        var declared = outgoing.Where(f => f.Source == FkSource.Declared).ToList();
        foreach (var fk in declared)
        {
            if (mapping.EntityOf(fk.To) is not { } principal || !fk.FromColumns.All(propertyOf.ContainsKey))
            {
                continue;
            }

            if (KeyProblem(fk, principal, [.. fk.FromColumns.Select(c => propertyOf[c])]) is { } problem)
            {
                notes.Add(problem);
                continue;
            }

            var principalName = ClrModelMapping.ShortName(principal.Entity.ClrType);
            var navigation = declared.Count(f => mapping.EntityOf(f.To)?.Entity == principal.Entity) == 1
                ? principalName
                : NavigationName(PropertyOf(fk.FromColumns[0]));
            if (!used.Add(navigation))
            {
                navigation += "Navigation"; // a property has the name already (the foreign key column itself)
                used.Add(navigation);
            }

            var optional = fk.FromColumns.Any(c => table.Columns[table.IndexOf(c)].Nullable);
            navigations.Add(Relationship(fk, principal, navigation, optional, fk.FromColumns.Select(PropertyOf).ToList()));
            principals.Add(principal.Entity);
        }

        foreach (var fk in declared.Where(f => mapping.EntityOf(f.To) is null))
        {
            notes.Add(TextFormat.Format(ClrModelText.EntityForeignKeyUnmapped, fk.Name, fk.To.Name));
        }

        // The class.
        var entity = new StringBuilder($"public class {name}\n{{\n");
        foreach (var property in properties)
        {
            entity.Append($"    {property.Declaration}\n");
        }

        if (navigations.Count > 0)
        {
            entity.Append('\n');
            foreach (var (declaration, _) in navigations)
            {
                entity.Append($"    {declaration}\n");
            }
        }

        entity.Append('}');

        // The configuration.
        var lines = new List<string>();
        var isView = table.Table.Kind != TableKind.Table;
        // A table of another schema needs it (deep review 3.84.0 code-write, GD10) – unless a synonym leads there, found by its own name.
        var tableName = table.Table.DisplayName;
        var schema = table.Table.Synonym is null && table.Table.Owner != mapping.DefaultOwner ? table.Table.Owner : null;
        if (schema is not null || !UsesConvention(model) || PropertyCode.UpperSnake(name) != tableName)
        {
            lines.Add($"builder.{(isView ? "ToView" : "ToTable")}({CSharpCode.String(tableName)}{(schema is null ? "" : $", {CSharpCode.String(schema)}")});");
        }

        if (table.PrimaryKey.Count > 0)
        {
            lines.Add($"builder.HasKey({Lambda(table.PrimaryKey.Select(PropertyOf).ToList())});");
        }
        else
        {
            lines.Add("builder.HasNoKey();");
            notes.Add(isView ? ClrModelText.EntityViewWithoutKey : ClrModelText.EntityWithoutKey);
        }

        // A property line says something only beyond builder.Property(x => x.Name);
        lines.AddRange(properties.Select(p => p.Configuration).Where(c => !IsBare(c)));
        lines.AddRange(navigations.Select(n => n.Configuration));

        var configuration = new StringBuilder($"public class {name}Configuration : IEntityTypeConfiguration<{name}>\n{{\n");
        configuration.Append($"    public void Configure(EntityTypeBuilder<{name}> builder)\n    {{\n");
        foreach (var line in lines)
        {
            configuration.Append($"        {line}\n");
        }

        configuration.Append("    }\n}");
        notes.Add(TextFormat.Format(ClrModelText.EntityDbSet, name));
        return new EntitySuggestion(name, entity.ToString(), configuration.ToString(), notes, [.. principals.Distinct()]);
    }

    /// <summary>
    /// The navigation a declared foreign key of a mapped table lacks in the model (WP-72, "copy navigation"): the property for
    /// the entity class and the line for its configuration, as <see cref="Write"/> writes them. A foreign key column without
    /// property gets the name a property for it would have, with a note.
    /// </summary>
    /// <param name="outgoing">The table's foreign keys: several declared ones to the same entity are named after their columns.</param>
    /// <returns>Null if one of the tables has no entity; only a comment with the reason if EF Core could not map the relationship.</returns>
    public static string? Navigation(ClrModelMapping mapping, ForeignKeyInfo foreignKey, IEnumerable<ForeignKeyInfo> outgoing)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(foreignKey);
        ArgumentNullException.ThrowIfNull(outgoing);
        if (mapping.EntityOf(foreignKey.From) is not { } dependent || mapping.EntityOf(foreignKey.To) is not { } principal)
        {
            return null;
        }

        var columns = mapping.ColumnsOf(foreignKey.From);
        var properties = foreignKey.FromColumns.Select(c =>
        {
            if (mapping.PropertyOf(foreignKey.From, c) is { } mapped)
            {
                return (mapped.Name, Type: mapped.ClrType);
            }

            var suggestion = PropertyCode.Suggest(mapping.Model, columns.FirstOrDefault(i => i.Name == c) ?? Column(c), KeyOf(mapping, [foreignKey], c));
            return (suggestion.Name, suggestion.Type);
        }).ToList();
        var keys = properties.Select(p => p.Name).ToList();
        var principalName = ClrModelMapping.ShortName(principal.Entity.ClrType);
        var dependentName = ClrModelMapping.ShortName(dependent.Entity.ClrType);
        if (KeyProblem(foreignKey, principal, properties) is { } problem)
        {
            return $"// {dependentName}\n{CSharpCode.Comment(problem)}";
        }

        // A member may not have the name of its class (CS0542): a foreign key of a table to itself (PARENT_ID).
        var used = dependent.Entity.Properties.Select(p => p.Name)
            .Concat(dependent.Entity.ForeignKeys.Select(f => f.Navigation).OfType<string>())
            .Append(dependentName)
            .ToHashSet(StringComparer.Ordinal);
        // The principal's name, unless it is taken, the model has a navigation to the same table already or the table declares
        // another foreign key to the same entity (delivery and invoice address) – then after the column, as Write does.
        var shared = mapping.ForeignKeys.Any(f => f.From == foreignKey.From && f.To == foreignKey.To)
                     || outgoing.Any(f => f.Source == FkSource.Declared && f != foreignKey && f.From == foreignKey.From
                                          && mapping.EntityOf(f.To)?.Entity == principal.Entity);
        var navigation = used.Contains(principalName) || shared ? NavigationName(keys[0]) : principalName;
        if (used.Contains(navigation))
        {
            navigation += "Navigation";
        }

        var optional = foreignKey.FromColumns.Any(c => columns.FirstOrDefault(i => i.Name == c)?.Nullable ?? true);
        var (declaration, configuration) = Relationship(foreignKey, principal, navigation, optional, keys);
        var text = new StringBuilder($"// {dependentName}\n{declaration}\n\n// {dependentName}Configuration\n{configuration}");
        foreach (var column in foreignKey.FromColumns.Where(c => mapping.PropertyOf(foreignKey.From, c) is null))
        {
            text.Append('\n').Append(CSharpCode.Comment(TextFormat.Format(ClrModelText.NavigationPropertyMissing, column)));
        }

        return text.ToString();
    }

    /// <summary>
    /// A property for a column of a mapped table that no property maps (WP-72, "copy property code"): declaration and
    /// configuration line as <see cref="PropertyCode.Suggest"/> writes them, the name made unique among the entity's members
    /// (and not its class name), and the notes as comments – a converter left to do by hand must not get lost.
    /// </summary>
    /// <param name="outgoing">The table's foreign keys: a column of one gets the type of the key it references.</param>
    public static string Property(ClrModelMapping mapping, EntityMapping entity, ColumnInfo column, IEnumerable<ForeignKeyInfo>? outgoing = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(column);
        var entityName = ClrModelMapping.ShortName(entity.Entity.ClrType);
        var suggestion = PropertyFor(mapping, entity, column, [], outgoing);
        var text = new StringBuilder($"// {entityName}\n{suggestion.Declaration}\n\n// {entityName}Configuration\n{suggestion.Configuration}");
        foreach (var note in suggestion.Notes)
        {
            text.Append('\n').Append(CSharpCode.Comment(note));
        }

        return text.ToString();
    }

    /// <summary>
    /// The suggestion for a column of a mapped table (<see cref="PropertyCode.Suggest"/>), its name made unique among the
    /// entity's members, its class name and <paramref name="taken"/> (properties added beside it, WP-41).
    /// </summary>
    public static PropertySuggestion PropertyFor(
        ClrModelMapping mapping, EntityMapping entity, ColumnInfo column, IEnumerable<string> taken, IEnumerable<ForeignKeyInfo>? outgoing = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(taken);
        var used = entity.Entity.Properties.Select(p => p.Name)
            .Concat(entity.Entity.ForeignKeys.Select(f => f.Navigation).OfType<string>())
            .Append(ClrModelMapping.ShortName(entity.Entity.ClrType))
            .Concat(taken)
            .Select(CSharpCode.Identifier) // the model has "event", the suggestion "@event" (deep review 3.84.0 code-write, GG1)
            .ToHashSet(StringComparer.Ordinal);
        var suggestion = PropertyCode.Suggest(mapping.Model, column, KeyOf(mapping, outgoing ?? [], column.Name));
        var unique = suggestion.Name;
        for (var n = 2; used.Contains(unique); n++)
        {
            unique = suggestion.Name + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return unique == suggestion.Name ? suggestion : Rename(suggestion, unique);
    }

    /// <summary>The key property a column's declared foreign key references; null without one.</summary>
    public static (EntityExport Entity, PropertyExport Property)? KeyOf(ClrModelMapping mapping, IEnumerable<ForeignKeyInfo> outgoing, string column)
    {
        foreach (var fk in outgoing.Where(f => f.Source == FkSource.Declared))
        {
            var at = fk.FromColumns.TakeWhile(c => c != column).Count();
            if (at < fk.FromColumns.Count && mapping.EntityOf(fk.To) is { } principal
                // By the model's name where the column was renamed since: the mapping lacks it then.
                && (principal.Properties.GetValueOrDefault(fk.ToColumns[at]) ?? principal.Entity.Properties.FirstOrDefault(p => p.Column == fk.ToColumns[at])) is { } key)
            {
                return (principal.Entity, key);
            }
        }

        return null;
    }

    /// <summary>
    /// Why EF Core could not map a foreign key as a relationship, or would map it to another key; null if it can (deep review 3.84.0
    /// code-write): a referenced column without property (GD20: without <c>HasPrincipalKey</c> EF joins to the primary key), or
    /// another type than the key's (GD9: the model does not build).
    /// </summary>
    /// <param name="properties">The foreign key's properties, in the order of its columns.</param>
    private static string? KeyProblem(ForeignKeyInfo fk, EntityMapping principal, IReadOnlyList<(string Name, string Type)> properties)
    {
        foreach (var (column, property) in fk.ToColumns.Zip(properties))
        {
            if (principal.Properties.GetValueOrDefault(column) is not { } key)
            {
                return TextFormat.Format(ClrModelText.EntityKeyNoProperty, fk.Name, $"{fk.To.Name}.{column}");
            }

            if (key.ClrType != property.Type)
            {
                return TextFormat.Format(ClrModelText.EntityKeyTypeDiffers, fk.Name, property.Name, property.Type,
                    $"{ClrModelMapping.ShortName(principal.Entity.ClrType)}.{key.Name}", key.ClrType);
            }
        }

        return null;
    }

    /// <summary>The navigation property and its <c>HasOne(…).WithMany()…</c> line.</summary>
    private static (string Declaration, string Configuration) Relationship(
        ForeignKeyInfo fk, EntityMapping principal, string navigation, bool optional, IReadOnlyList<string> keys)
    {
        var principalName = ClrModelMapping.ShortName(principal.Entity.ClrType);
        var declaration = optional
            ? $"public {principalName}? {navigation} {{ get; set; }}"
            : $"public {principalName} {navigation} {{ get; set; }} = null!;";
        var relationship = new StringBuilder($"builder.HasOne(x => x.{navigation}).WithMany().HasForeignKey({Lambda(keys)})");
        var principalProperties = fk.ToColumns.Select(c => principal.Properties[c].Name).ToList(); // KeyProblem asked for them
        if (!principalProperties.SequenceEqual(principal.Entity.PrimaryKey, StringComparer.Ordinal))
        {
            relationship.Append($".HasPrincipalKey({Lambda(principalProperties)})");
        }

        return (declaration, relationship.Append(';').ToString());
    }

    /// <summary>A column known by name only (not read): what a property suggestion needs.</summary>
    private static ColumnInfo Column(string name) => new(name, "VARCHAR2", null, false, null, null, true, false, null, 0);

    /// <summary><c>x =&gt; x.Id</c> or <c>x =&gt; new { x.A, x.B }</c>.</summary>
    private static string Lambda(IReadOnlyList<string> properties) =>
        properties.Count == 1 ? $"x => x.{CSharpCode.Identifier(properties[0])}" : $"x => new {{ {string.Join(", ", properties.Select(p => "x." + CSharpCode.Identifier(p)))} }}";

    /// <summary><c>RechnungsadresseId</c> → <c>Rechnungsadresse</c>.</summary>
    private static string NavigationName(string foreignKeyProperty) =>
        foreignKeyProperty.EndsWith("Id", StringComparison.Ordinal) && foreignKeyProperty.Length > 2 ? foreignKeyProperty[..^2] : foreignKeyProperty + "Navigation";

    /// <summary>Only <c>builder.Property(x =&gt; x.Name);</c>: says nothing a convention does not.</summary>
    internal static bool IsBare(string configuration) =>
        configuration.StartsWith("builder.Property(x => x.", StringComparison.Ordinal) && configuration.IndexOf(").", StringComparison.Ordinal) < 0;

    /// <summary>
    /// The suggestion under another name. The column is named explicitly then: a project's naming convention would map the new
    /// name to another column (<c>Auftrag2</c> → <c>AUFTRAG2</c>, review of WP-72).
    /// </summary>
    private static PropertySuggestion Rename(PropertySuggestion suggestion, string name)
    {
        var property = $"builder.Property(x => x.{name})";
        var configuration = suggestion.Configuration.Replace($"builder.Property(x => x.{suggestion.Name})", property, StringComparison.Ordinal);
        if (!configuration.Contains(".HasColumnName(", StringComparison.Ordinal))
        {
            configuration = configuration.Replace(property, $"{property}.HasColumnName({CSharpCode.String(suggestion.Column)})", StringComparison.Ordinal);
        }

        return suggestion with
        {
            Name = name,
            // The name stands right before the accessors – the type may have the same name (R4a: "public Status Status").
            Declaration = suggestion.Declaration.Replace($" {suggestion.Name} {{ get;", $" {name} {{ get;", StringComparison.Ordinal),
            Configuration = configuration,
        };
    }

    /// <summary>Most entities of the project have the table <see cref="PropertyCode.UpperSnake"/> makes of their name: a naming convention.</summary>
    private static bool UsesConvention(ModelExport model)
    {
        var tables = model.Entities.Where(e => e is { Table: not null, IsOwned: false }).ToList();
        return tables.Count > 0 && tables.Count(e => e.Table == PropertyCode.UpperSnake(ClrModelMapping.ShortName(e.ClrType))) >= tables.Count * ConventionShare;
    }
}
