using System.Text.RegularExpressions;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// The C# changes for a designer change of a mapped table (WP-41, first stage, decisions of the user): a new column gets a
/// property behind the entity's last one and – if it says more than the name – a configuration line; a changed length,
/// precision, scale or NULL adjusts what the project configures (<c>HasMaxLength</c>, <c>HasPrecision</c>,
/// <c>HasColumnType</c>, <c>IsRequired</c>, the attributes, <c>?</c> at the type) and adds nothing that is not there; a
/// dropped column takes its property and its configuration lines with it. A renamed column keeps the property's name and
/// gets its new column name (<c>HasColumnName</c>/<c>[Column]</c>), a changed type replaces the property's C# type where no
/// converter decides it (WP-104, decisions of the user).
/// </summary>
public static partial class EntityCodeChanges
{
    /// <summary>
    /// The identifiers a scan must find files by: the entity's name, the names its configuration uses, and the contexts – they
    /// tell which configuration is the linked one's own (<see cref="ConfigurationSites"/>), also if they name no entity, and so do
    /// the methods that only take a <c>ModelBuilder</c> on (code review, 1). For new
    /// columns also the types of the project a property of them may get, from a column of that name or the key they reference: their
    /// namespace may need a <c>using</c>.
    /// </summary>
    public static IReadOnlyList<string> Words(ModelExport model, EntityExport entity, IReadOnlyList<ColumnChange>? changes = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(entity);
        var added = (changes ?? []).Where(c => c.Kind == ColumnChangeKind.Added).Select(c => c.Column).ToHashSet(StringComparer.Ordinal);
        var types = added.Count == 0 ? [] : model.Entities.SelectMany(e => e.Properties.Where(p => p.Column is { } column && added.Contains(column) || e.PrimaryKey.Contains(p.Name, StringComparer.Ordinal)))
            .Select(p => p.ClrType).Where(NewEntityCode.IsProjectType).Select(NewEntityCode.OutermostType).Distinct(StringComparer.Ordinal);
        return
        [
            ClrModelMapping.ShortName(entity.ClrType), "IEntityTypeConfiguration", "Entity", "ModelBuilder", ConfigurationSites.OnModelCreating, ClrModelMapping.ShortName(model.ContextType),
            .. types,
        ];
    }

    /// <param name="outgoing">The table's foreign keys, also those a draft adds: a new column of one gets the type of the key it references.</param>
    public static CodeChangePlan Plan(
        ClrModelMapping mapping, TableRef table, IReadOnlyList<ColumnChange> changes, CodeScan scan, IReadOnlyList<ForeignKeyInfo>? outgoing = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(scan);
        var notes = new List<string>();
        var problems = new List<string>();
        if (mapping.EntityOf(table) is not { } entityMapping)
        {
            return new CodeChangePlan(scan.Root, [], [], [CodeEditText.Problem_NoEntity]);
        }

        foreach (var unreadable in scan.Unreadable)
        {
            notes.Add(TextFormat.Format(CodeEditText.Note_Unreadable, unreadable)); // also where the class is not found: it may be in there (GW-7)
        }

        var entity = entityMapping.Entity;
        var name = ClrModelMapping.ShortName(entity.ClrType);
        var types = scan.TypesNamed(entity.ClrType);
        if (types.Count == 0)
        {
            notes.AddRange(scan.OtherClones.Select(c => TextFormat.Format(CodeEditText.Note_OtherClone, c)));
            return new CodeChangePlan(scan.Root, [], notes, [TextFormat.Format(CodeEditText.Problem_ClassNotFound, entity.ClrType)]);
        }

        if (scan.Ambiguous(types) is { } ambiguous)
        {
            return new CodeChangePlan(scan.Root, [], notes, [ambiguous]);
        }

        var (sites, others) = ConfigurationSites.Of(scan, entity, mapping.Model.ContextType);
        if (others.Count > 0 && changes.Any(c => c.ConcernsProject))
        {
            notes.Add(TextFormat.Format(CodeEditText.Note_OtherConfigurations, name, string.Join(", ", others.Select(s =>
                TextFormat.Format(CodeEditText.FileAndLine, s.File.Relative, s.File.LineOf(s.Start)))),
                mapping.Model.ContextType));
        }

        if (sites.Count == 0 && others.Count == 0 && changes.Any(c => c.ConcernsProject))
        {
            notes.AddRange(scan.OtherClones.Select(c => TextFormat.Format(CodeEditText.Note_OtherClone, c))); // it may be in there
        }

        var style = ProjectStyle.Of(scan, mapping.Model, Path.GetDirectoryName(types[0].File.Path)!) with { ColumnAttributes = NamesColumnsByAttribute(types, sites) };
        var context = new Context(scan, entityMapping, types, sites, others, new FileEdits(scan.Root), notes, problems, style)
        {
            // Their column names are those of before: a new column may take one of them.
            Leaving = changes.Where(c => c.Kind is ColumnChangeKind.Dropped or ColumnChangeKind.Renamed)
                .Select(c => PropertyOf(mapping, entity, table, c.Column)?.Name).OfType<string>().ToHashSet(StringComparer.Ordinal),
        };
        var keys = ColumnChanges.ByOldNames(table, outgoing ?? [], changes.Where(c => c.Kind == ColumnChangeKind.Renamed).ToDictionary(c => c.Column, c => c.After!.Name, StringComparer.Ordinal));
        var added = new List<string>();
        foreach (var change in changes)
        {
            switch (change.Kind)
            {
                case ColumnChangeKind.Added when !change.ConcernsProject:
                    notes.Add(TextFormat.Format(ClrModelText.EntityInvisibleLeftOut, change.Column));
                    break;
                case ColumnChangeKind.Added:
                    Add(context, mapping, change.After!, added, keys);
                    break;
                case ColumnChangeKind.Facets or ColumnChangeKind.TypeChanged:
                    Follow(context, PropertyOf(mapping, entity, table, change.Column), change.Before!, change.After!, change.Kind == ColumnChangeKind.TypeChanged);
                    break;
                case ColumnChangeKind.Dropped:
                    Drop(context, PropertyOf(mapping, entity, table, change.Column), change.Column);
                    break;
                case ColumnChangeKind.Renamed:
                    Rename(context, PropertyOf(mapping, entity, table, change.Column), change.Column, change.After!.Name);
                    break;
            }
        }

        var sharing = mapping.Entities.Where(e => e.Table.Ref == table && e.Entity != entity).Select(e => ClrModelMapping.ShortName(e.Entity.ClrType)).Distinct().ToList();
        if (sharing.Count > 0)
        {
            notes.Add(TextFormat.Format(CodeEditText.Note_OtherEntities, string.Join(", ", sharing), name));
        }

        var (files, built) = context.Edits.Build();
        problems.AddRange(built);
        return new CodeChangePlan(scan.Root, files, notes, problems);
    }

    /// <summary>
    /// The property of a column: as the mapping has it, else by the model's column name. After the DDL ran, the model is
    /// laid over the new schema (`ClrModelManager.RemapAsync`): a dropped column is no longer mapped, its property still is in
    /// the model – without this its declaration stayed (E2E of WP-41).
    /// </summary>
    private static PropertyExport? PropertyOf(ClrModelMapping mapping, EntityExport entity, TableRef table, string column) =>
        mapping.PropertyOf(table, column) ?? entity.Properties.FirstOrDefault(p => p.Column == column);

    /// <summary>What the steps of a plan share.</summary>
    private sealed record Context(
        CodeScan Scan, EntityMapping Entity, IReadOnlyList<TypeSite> Types, IReadOnlyList<ConfigSite> Sites, IReadOnlyList<ConfigSite> Others, FileEdits Edits,
        List<string> Notes, List<string> Problems, ProjectStyle Style)
    {
        private readonly Lazy<ILookup<string?, (ScannedFile File, InvocationExpressionSyntax Call)>> _otherForms = new(() =>
        {
            var known = Sites.Concat(Others).SelectMany(s => s.Statements.Select(x => Chain(x.Expression, s.Prefix)).Where(c => c.Count > 0).Select(c => c[0])).ToHashSet();
            return Scan.PropertyCallsOf(Entity.Entity.ClrType)
                .Where(c => !known.Contains(c.Call) && !Others.Any(o => o.Block.Contains(c.Call)))
                .ToLookup(c => NamedProperty(c.Call));
        });

        /// <summary>The properties whose column goes or gets another name in this plan.</summary>
        public required IReadOnlySet<string> Leaving { get; init; }

        /// <summary>
        /// <c>Property(…)</c> calls of the property in a form that is not changed (<see cref="CodeScan.PropertyCallsOf"/>): named, so
        /// that nobody reads "the project configures no length" while it does, and nothing is configured twice.
        /// </summary>
        public IEnumerable<(ScannedFile File, InvocationExpressionSyntax Call)> OtherForms(string property) => _otherForms.Value[property];

        public string Name => ClrModelMapping.ShortName(Entity.Entity.ClrType);

        /// <summary>The property's declarations in the entity's parts (none if a base class declares it).</summary>
        public IEnumerable<(TypeSite Type, PropertyDeclarationSyntax Declaration)> Declarations(string property) =>
            Types.SelectMany(t => t.Declaration.Members.OfType<PropertyDeclarationSyntax>().Where(p => p.Identifier.ValueText == Plain(property)).Select(p => (t, p)));

        /// <summary>The configuration statements that start with <c>Property(x =&gt; x.Name)</c> of the property.</summary>
        public IEnumerable<(ConfigSite Site, ExpressionStatementSyntax Statement, IReadOnlyList<InvocationExpressionSyntax> Chain)> Configured(string property) =>
            Sites.SelectMany(site => ConfiguredIn(site, property));

        /// <summary>The property is configured in a place that is not changed: in another form, or for another context.</summary>
        public bool ConfiguredElsewhere(string property) => OtherForms(property).Any() || Others.Any(o => ConfiguredIn(o, property).Any());

        private static IEnumerable<(ConfigSite Site, ExpressionStatementSyntax Statement, IReadOnlyList<InvocationExpressionSyntax> Chain)> ConfiguredIn(ConfigSite site, string property) =>
            site.Statements.Select(s => (site, s, Chain(s.Expression, site.Prefix)))
                .Where(x => x.Item3 is [var first, ..] && PropertyOf(first, site.Prefix) == Plain(property));

        /// <summary>The property whose column name is written as <paramref name="column"/>, whatever the model knows of it; null without one.</summary>
        public string? Naming(string column)
        {
            bool Names(ExpressionSyntax? expression) => expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal && literal.Token.ValueText == column;
            bool NamedIn(IEnumerable<InvocationExpressionSyntax> calls) => calls.Any(c => MethodName(c) == "HasColumnName" && c.ArgumentList.Arguments is [var name] && Names(name.Expression));

            var declared = Types.SelectMany(t => t.Declaration.Members.OfType<PropertyDeclarationSyntax>()
                .Where(p => AttributeFacets(t.File, p).Any(f => f.Kind == FacetKind.ColumnName && Names(f.Value))).Select(p => p.Identifier.ValueText));
            var configured = Sites.SelectMany(s => s.Statements.Select(x => Chain(x.Expression, s.Prefix)).Where(c => NamedIn(c)).Select(c => PropertyOf(c[0], s.Prefix)));
            var otherForms = _otherForms.Value.SelectMany(g => g).Where(c => NamedIn(CallsAfter(c.Call))).Select(c => NamedProperty(c.Call));
            return declared.Concat(configured).Concat(otherForms).FirstOrDefault(p => p is not null && !Leaving.Contains(p));
        }
    }

    /// <summary>A name as the model has it: <c>@event</c> is <c>event</c> there (deep review 3.84.0 code-write, GG1).</summary>
    private static string Plain(string property) => property.TrimStart('@');

    private static void Add(Context context, ClrModelMapping mapping, ColumnInfo column, List<string> added, IReadOnlyList<ForeignKeyInfo> outgoing)
    {
        if (mapping.PropertyOf(context.Entity.Table.Ref, column.Name) is { } property && !context.Leaving.Contains(property.Name))
        {
            return; // mapped already: the model was reloaded after the change was written
        }

        if (context.Naming(column.Name) is { } mapped)
        {
            // Written by hand or renamed there: a second property would lie on the same column (deep review 3.84.0 code-write, GW-5).
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_AlreadyDeclared, mapped, context.Name));
            return;
        }

        var suggestion = EntityCode.PropertyFor(mapping, context.Entity, column, added, outgoing);
        if (context.Declarations(suggestion.Name).ToList() is [var (_, existing), ..])
        {
            // In the class, not yet in the model: written before the build (a second "Write" must not add it again). The
            // name made unique, not the plain one – a navigation "Adresse" must not keep a new column ADRESSE out (review WP-41).
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_AlreadyDeclared, Plain(suggestion.Name), context.Name));
            if (IsAsWritten(context, existing, suggestion) && !context.Configured(suggestion.Name).Any() && !context.ConfiguredElsewhere(Plain(suggestion.Name)))
            {
                Configure(context, suggestion); // its file failed or was reset: the column name or converter was missing without a word (GW-3)
            }

            return;
        }

        // The part with most properties – the class itself, not a partial part with methods.
        var target = context.Types.OrderByDescending(t => t.Declaration.Members.OfType<PropertyDeclarationSyntax>().Count()).First();
        if (!target.Declaration.OpenBraceToken.IsKind(SyntaxKind.OpenBraceToken) || target.Declaration.OpenBraceToken.IsMissing)
        {
            if (added.Count == 0)
            {
                context.Problems.Add(TextFormat.Format(CodeEditText.Problem_NoBody, target.FullName)); // "class Kunde : Basis;"
            }

            added.Add(suggestion.Name);
            return;
        }

        added.Add(suggestion.Name);
        foreach (var note in suggestion.Notes)
        {
            context.Notes.Add($"{suggestion.Name}: {note}");
        }

        // The file may lack the using of an enum or another type it did not have yet (deep review 3.84.0 code-write, GD13) – also if a
        // base class or another part of the class has it (code review, 7).
        var file = target.File;
        if (NewEntityCode.IsProjectType(suggestion.Type) && !target.Declaration.Members.OfType<PropertyDeclarationSyntax>().Any(p => p.Type.ToString().TrimEnd('?') == suggestion.Type))
        {
            if (NewEntityCode.NamespacesOf(context.Scan, suggestion.Type) is [var ns]
                && (context.Scan.Sees(file, target.Declaration, ns) || TakesUsing(file.Root)))
            {
                NewEntityCode.AddUsing(context.Scan, context.Edits, file, target.Declaration, ns);
            }
            else
            {
                context.Notes.Add(TextFormat.Format(CodeEditText.Note_ConverterNamespace, suggestion.Type));
            }
        }

        var scalar = context.Entity.Entity.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var properties = target.Declaration.Members.OfType<PropertyDeclarationSyntax>().ToList();
        var after = properties.LastOrDefault(p => scalar.Contains(p.Identifier.ValueText)) ?? properties.LastOrDefault();
        var declaration = context.Style.References(suggestion.Declaration);
        if (after is not null)
        {
            context.Edits.InsertProperty(file, after, properties, declaration);
        }
        else
        {
            context.Edits.InsertInto(file, target.Declaration.OpenBraceToken, target.Declaration, declaration);
        }

        Configure(context, suggestion);
    }

    /// <summary>
    /// A <c>using</c> behind the last one, or at the start without any, holds for the whole file: not inside an <c>#if</c>, not before
    /// a <c>#define</c> or <c>extern alias</c>.
    /// </summary>
    private static bool TakesUsing(CompilationUnitSyntax root) =>
        root.Usings.Count > 0
            ? !root.Usings.Any(u => u.GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.IfDirectiveTrivia)))
            : root.Externs.Count == 0 && !root.GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.DefineDirectiveTrivia));

    /// <summary>The property stands there as this plan would write it, nothing added by the user: a plain one of the same type.</summary>
    private static bool IsAsWritten(Context context, PropertyDeclarationSyntax existing, PropertySuggestion suggestion) =>
        existing is { AttributeLists.Count: 0, AccessorList: not null }
        && context.Style.References(suggestion.Declaration).StartsWith($"public {existing.Type} {existing.Identifier.Text} {{ get; set; }}", StringComparison.Ordinal)
        && existing.AccessorList.Accessors.All(a => a is { Body: null, ExpressionBody: null });

    /// <summary>The configuration line of a new property, if it says more than the name.</summary>
    private static void Configure(Context context, PropertySuggestion suggestion)
    {
        if (EntityCode.IsBare(suggestion.Configuration))
        {
            return;
        }

        if (context.Sites.FirstOrDefault() is not { } site)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NoConfiguration, context.Name, suggestion.Configuration));
            return;
        }

        AddStatement(context, site, suggestion.Name, suggestion.Configuration[$"builder.Property(x => x.{suggestion.Name})".Length..]);
    }

    /// <summary>
    /// A new statement <c>b.Property(k =&gt; k.Name)…</c> behind the last property statement of the configuration, written with
    /// its prefix and lambda parameter.
    /// </summary>
    /// <param name="tail">What follows <c>Property(…)</c>, with the semicolon: <c>.HasMaxLength(30);</c>.</param>
    private static void AddStatement(Context context, ConfigSite site, string property, string tail)
    {
        var parameter = site.Statements.Select(s => Chain(s.Expression, site.Prefix)).Where(c => c is [_, ..]).Select(c => LambdaParameter(c[0], site.Prefix)).FirstOrDefault(p => p is not null) ?? "x";
        var line = $"{site.Prefix}.Property({parameter} => {parameter}.{CSharpCode.Identifier(Plain(property))}){tail}";
        var anchor = site.Statements.LastOrDefault(s => Chain(s.Expression, site.Prefix) is [var first, ..] && IsProperty(first, site.Prefix)) ?? site.Statements.LastOrDefault();
        if (anchor is not null)
        {
            context.Edits.InsertAfter(site.File, anchor, line);
        }
        else
        {
            context.Edits.InsertInto(site.File, site.Block.OpenBraceToken, site.Block, line);
        }
    }

    /// <summary>What configures a column of a property in the code (review 3.76.0 structure, A13).</summary>
    private enum FacetKind
    {
        /// <summary><c>[MaxLength]</c>, <c>[StringLength]</c>, <c>HasMaxLength</c>.</summary>
        Length,

        /// <summary><c>[Precision]</c>, <c>HasPrecision</c>.</summary>
        Precision,

        /// <summary><c>[Column(TypeName = …)]</c>, <c>HasColumnType</c>.</summary>
        StoreType,

        /// <summary><c>[Required]</c>, <c>IsRequired</c>.</summary>
        Required,

        /// <summary><c>[Column("…")]</c>, <c>HasColumnName</c>.</summary>
        ColumnName,
    }

    /// <summary>
    /// A place in the code that configures a facet of a property's column: an attribute on its declaration or a call of its
    /// configuration chain. Read in one pass (<see cref="Facets"/>); each gets at most one edit (<see cref="Follow"/>).
    /// </summary>
    /// <param name="Node">The attribute or the call.</param>
    /// <param name="Value">The number, store type or column name as written; null where the facet's form has none to change.</param>
    /// <param name="Scale">The scale of a precision, if written.</param>
    /// <param name="Requires">What a <see cref="FacetKind.Required"/> says (<c>IsRequired(false)</c> → false).</param>
    /// <param name="Declaration">The declaration an attribute stands on; null for a call.</param>
    private sealed record Facet(
        FacetKind Kind, ScannedFile File, SyntaxNode Node, ExpressionSyntax? Value, ExpressionSyntax? Scale = null, bool? Requires = null,
        PropertyDeclarationSyntax? Declaration = null);

    /// <summary>The facets of <paramref name="property"/>: its attributes in the entity's parts, then the calls of its configuration.</summary>
    private static List<Facet> Facets(Context context, string property)
    {
        var facets = new List<Facet>();
        foreach (var (type, declaration) in context.Declarations(property))
        {
            facets.AddRange(AttributeFacets(type.File, declaration));
        }

        foreach (var (site, _, chain) in context.Configured(property))
        {
            foreach (var call in chain.Skip(1))
            {
                var args = call.ArgumentList.Arguments;
                Facet? facet = MethodName(call) switch
                {
                    "HasMaxLength" => new(FacetKind.Length, site.File, call, args is [var length] ? length.Expression : null),
                    "HasPrecision" => new(FacetKind.Precision, site.File, call, args.Count > 0 ? args[0].Expression : null, args.Count > 1 ? args[1].Expression : null),
                    "HasColumnType" => new(FacetKind.StoreType, site.File, call, args is [var storeType] ? storeType.Expression : null),
                    "IsRequired" => new(FacetKind.Required, site.File, call, null, Requires: Requires(args)),
                    "HasColumnName" when args is [var name] => new(FacetKind.ColumnName, site.File, call, name.Expression),
                    _ => null,
                };
                if (facet is not null)
                {
                    facets.Add(facet);
                }
            }
        }

        return facets;
    }

    /// <summary>The facets the attributes of <paramref name="declaration"/> configure; a <c>[Column]</c> may name the column and its type.</summary>
    private static IEnumerable<Facet> AttributeFacets(ScannedFile file, PropertyDeclarationSyntax declaration)
    {
        foreach (var attribute in declaration.AttributeLists.SelectMany(l => l.Attributes))
        {
            var args = attribute.ArgumentList?.Arguments ?? default;
            switch (AttributeName(attribute))
            {
                case "MaxLength" or "StringLength":
                    yield return new(FacetKind.Length, file, attribute, args is [{ NameEquals: null } length, ..] ? length.Expression : null, Declaration: declaration);
                    break;
                case "Precision":
                    yield return new(FacetKind.Precision, file, attribute, args.Count > 0 ? args[0].Expression : null, args.Count > 1 ? args[1].Expression : null, Declaration: declaration);
                    break;
                case "Required":
                    yield return new(FacetKind.Required, file, attribute, null, Requires: true, Declaration: declaration);
                    break;
                case "Column":
                    if (args.FirstOrDefault(a => a is { NameEquals: null, NameColon: null or { Name.Identifier.ValueText: "name" } }) is { } name)
                    {
                        yield return new(FacetKind.ColumnName, file, attribute, name.Expression, Declaration: declaration);
                    }

                    if (args.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "TypeName") is { } typeName)
                    {
                        yield return new(FacetKind.StoreType, file, attribute, typeName.Expression, Declaration: declaration);
                    }

                    break;
            }
        }
    }

    /// <summary>The entity names more columns by <c>[Column("…")]</c> than its configuration by <c>HasColumnName</c> (<see cref="ProjectStyle.ColumnAttributes"/>).</summary>
    private static bool NamesColumnsByAttribute(IReadOnlyList<TypeSite> types, IReadOnlyList<ConfigSite> sites)
    {
        var configured = sites.Sum(s => s.Statements.Count(st => st.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => MethodName(i) == "HasColumnName")));
        var attributed = types.Sum(t => t.Declaration.Members.OfType<PropertyDeclarationSyntax>()
            .Count(p => AttributeFacets(t.File, p).Any(f => f.Kind == FacetKind.ColumnName)));
        return attributed > configured;
    }

    /// <summary>A converter, an enum mapping or a stored type of its own decides the property's C# type, not the column.</summary>
    private static bool CanRetype(PropertyExport property) =>
        property is { Converter: null, ProviderClrType: null, IsShadow: false } && property.Values is not { Count: > 0 };

    /// <summary>
    /// The property follows a changed column, in one pass over its facets (review 3.76.0 structure, A13: before, a type change
    /// and a facet change were two passes that agreed through flags which calls the other one left alone).
    /// <para>
    /// A changed length, precision, scale or NULL (<paramref name="typeChanged"/> false) adjusts what the project configures
    /// and adds nothing that is not there. An integer that no longer holds the column (<c>NUMBER(9)</c> →
    /// <c>NUMBER(12)</c>) gets the C# type EF reads from it, written with its question mark (WP-104).
    /// </para>
    /// <para>
    /// Another column type (WP-104): the property gets the C# type EF reads from the column (as "Entity from table" writes
    /// it), with a question mark if the column allows NULL; an initializer the new type cannot take goes, a never-null
    /// reference type gets one. Facets the new type does not take (<c>HasMaxLength</c> on a number, <c>HasPrecision</c> on a
    /// text) go; a store type gets new numbers or a note. Still the same C# type (<c>VARCHAR2(50)</c> →
    /// <c>NVARCHAR2(100)</c>), length, precision and NULL follow as for a facet change. With a converter or enum mapping only
    /// a note: the project's own mapping decides. Usages that no longer fit are the user's build's to report (decision of
    /// the user).
    /// </para>
    /// </summary>
    private static void Follow(Context context, PropertyExport? property, ColumnInfo before, ColumnInfo after, bool typeChanged)
    {
        if (property is null)
        {
            return; // no property maps the column: nothing in the code describes it
        }

        var newType = PropertyCode.DefaultType(after);
        NameOtherPlaces(context, property.Name);
        var declarations = context.Declarations(property.Name).ToList();
        var canRetype = CanRetype(property) && declarations.Count > 0;
        if (typeChanged && !canRetype)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_TypeChanged, after.Name, after.DisplayType, property.Name, property.ClrType));
            return;
        }

        // A facet change replaces the type only where the type follows how EF reads the column and that changed.
        var tooSmall = !typeChanged && PropertyCode.DefaultType(before) is var was && was != newType && property.ClrType == was;
        if (tooSmall && !canRetype)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_ClrTypeTooSmall, property.Name, property.ClrType, after.DisplayType, newType));
        }

        var replace = canRetype && (typeChanged ? newType != property.ClrType : tooSmall);
        var adjust = !typeChanged || !replace; // the facets' numbers and NULL follow – not after a replaced type of another kind
        var clrType = replace ? newType : property.ClrType;
        var reference = clrType == "string" || clrType.EndsWith("[]", StringComparison.Ordinal);
        var written = newType + (after.Nullable && (!reference || context.Style.NullableReferences) ? "?" : "");
        if (replace)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_TypeReplaced, property.Name, property.ClrType, newType));
        }

        if (declarations.Count == 0 && !property.IsShadow && before.Nullable != after.Nullable && (!reference || context.Style.NullableReferences))
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NullDeclaredElsewhere, property.Name, context.Name)); // inherited (GW-13)
        }

        var done = new HashSet<PropertyDeclarationSyntax>(); // its type written before the build (a second "Write")
        foreach (var (site, declaration) in declarations)
        {
            if (replace)
            {
                if (declaration.Type.ToString() == written)
                {
                    done.Add(declaration);
                }
                else
                {
                    Retype(context, site, declaration, newType, written, keep: reference && !after.Nullable && context.Style.NullableReferences);
                }
            }
            else if (adjust && before.Nullable != after.Nullable)
            {
                Nullability(context, site.File, site, declaration, after.Nullable, reference);
            }
        }

        var gone = new List<Facet>(); // attributes: those of one list go together
        var lengthTouched = false;
        var precisionTouched = false;
        foreach (var facet in Facets(context, property.Name))
        {
            var untouched = facet.Declaration is { } d && done.Contains(d);
            switch (facet.Kind)
            {
                case FacetKind.Length when replace && !reference:
                case FacetKind.Precision when replace && clrType != "decimal":
                    if (!untouched)
                    {
                        RemoveFacet(context, facet, gone); // the new type does not take it
                    }

                    break;
                case FacetKind.Length when adjust && after.Length is { } length && facet.Value is { } value:
                    lengthTouched |= Number(context, facet.File, value, length, before.Length != after.Length);
                    break;
                case FacetKind.Precision when adjust && after.Precision is { } precision && facet.Value is { } value:
                    precisionTouched |= Number(context, facet.File, value, precision, before.Precision != after.Precision);
                    Scale(context, facet.File, facet.Scale, value, before, after);
                    break;
                case FacetKind.StoreType when adjust && facet.Value is { } value:
                    var touched = ColumnType(context, facet.File, property.Name, value, before, after);
                    (lengthTouched, precisionTouched) = (lengthTouched || touched, precisionTouched || touched);
                    break;
                case FacetKind.StoreType when facet.Value is { } value && !untouched:
                    RetypeStoreType(context, facet.File, property.Name, value, before, after);
                    break;
                case FacetKind.Required when before.Nullable != after.Nullable && facet.Requires == after.Nullable: // also beside a replaced type
                    RemoveFacet(context, facet, gone); // [Required]/IsRequired() on a nullable column, IsRequired(false) on a NOT NULL one (review WP-41)
                    break;
            }
        }

        RemoveAttributes(context, gone);
        if (!adjust || context.ConfiguredElsewhere(property.Name))
        {
            return;
        }

        if (before.Length != after.Length && OracleTypes.HasLength(after.DataType) && !lengthTouched)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_LengthNotConfigured, property.Name, after.DisplayType));
        }

        if ((before.Precision != after.Precision || before.Scale != after.Scale) && !precisionTouched && clrType == "decimal")
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_PrecisionNotConfigured, property.Name, after.DisplayType));
        }
    }

    /// <summary>
    /// The declaration's new type <paramref name="written"/>; an initializer the new type cannot take goes, a never-null
    /// reference type (<paramref name="keep"/>) gets one – with a single edit (two spans with the same start overlap, WP-104).
    /// </summary>
    private static void Retype(Context context, TypeSite site, PropertyDeclarationSyntax declaration, string type, string written, bool keep)
    {
        var file = site.File;
        context.Edits.Replace(file, declaration.Type.Span, written);
        if (declaration is not { AccessorList: { } accessors })
        {
            return;
        }

        if (declaration.Initializer is not null)
        {
            // "= "";" of a string fits no long, "= null!;" of a text no byte[]: it goes, with its semicolon
            var span = TextSpan.FromBounds(accessors.Span.End, declaration.SemicolonToken.Span.End);
            context.Edits.Replace(file, span, keep ? $" = {Initializer(site, type) ?? EmptyOf(type)};" : "");
        }
        else if (keep)
        {
            context.Edits.Insert(file, accessors.Span.End, $" = {Initializer(site, type) ?? EmptyOf(type)};");
        }
    }

    private static void RemoveFacet(Context context, Facet facet, List<Facet> attributes)
    {
        if (facet.Node is AttributeSyntax)
        {
            attributes.Add(facet);
        }
        else
        {
            RemoveCall(context, facet.File, (InvocationExpressionSyntax)facet.Node);
        }
    }

    /// <summary>
    /// The store type of a property whose C# type is replaced: new numbers for the same base type (<c>NUMBER(9)</c> →
    /// <c>NUMBER(12)</c>, as the designer's facet path does), else a note – also for one that is no plain literal (review
    /// WP-104, third pass).
    /// </summary>
    private static void RetypeStoreType(Context context, ScannedFile file, string property, ExpressionSyntax expression, ColumnInfo before, ColumnInfo after)
    {
        if (!ColumnType(context, file, property, expression, before, after, retyped: true)
            && (expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal || literal.Token.Text.StartsWith('@')))
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_StoreTypeByHand, property, file.Relative, file.LineOf(expression.SpanStart), after.DisplayType));
        }
    }

    /// <summary>The empty value of a never-null reference type: <c>""</c> or <c>[]</c>.</summary>
    private static string EmptyOf(string type) => type == "string" ? "\"\"" : "[]";

    /// <summary>
    /// A renamed column (WP-104, decision of the user): the property keeps its name, the new column name is written where the
    /// project names it (<c>HasColumnName("…")</c>, <c>[Column("…")]</c>) or added in the entity's style – nothing if the
    /// project's naming convention maps the property to the new name anyway. Renaming the property with its usages is
    /// Visual Studio's (Ctrl+R, R): without a semantic model the same name elsewhere would be hit too.
    /// </summary>
    private static void Rename(Context context, PropertyExport? property, string oldColumn, string newColumn)
    {
        if (property is null)
        {
            return;
        }

        NameOtherPlaces(context, property.Name);
        var named = context.OtherForms(property.Name).Any(c => CallsAfter(c.Call).Any(i => MethodName(i) == "HasColumnName")); // a second one: the last wins (GW-12)
        foreach (var facet in Facets(context, property.Name).Where(f => f.Kind == FacetKind.ColumnName))
        {
            named = true;
            ColumnName(context, facet.File, facet.Value!, newColumn);
        }

        if (!named && !context.Style.NamesItself(property.Name, newColumn))
        {
            AddColumnName(context, property, newColumn);
        }

        context.Notes.Add(TextFormat.Format(CodeEditText.Note_Renamed, oldColumn, newColumn, property.Name));
    }

    /// <summary>Replaces a column name written as a string; anything else (a constant) is named for the user.</summary>
    private static void ColumnName(Context context, ScannedFile file, ExpressionSyntax expression, string column)
    {
        if (expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
        {
            if (literal.Token.ValueText != column)
            {
                context.Edits.Replace(file, literal.Span, CSharpCode.String(column));
            }
        }
        else
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NotALiteral, expression.ToString(), file.Relative, file.LineOf(expression.SpanStart), CSharpCode.String(column)));
        }
    }

    /// <summary>
    /// A column name the project does not write yet, in the entity's style: <c>[Column("…")]</c> if its properties carry more
    /// of those than its configuration has <c>HasColumnName</c>, else <c>.HasColumnName("…")</c>
    /// behind the property's <c>Property(…)</c> or as a statement of its own; without either only a note.
    /// </summary>
    private static void AddColumnName(Context context, PropertyExport property, string column)
    {
        var name = CSharpCode.String(column);
        var declarations = context.Declarations(property.Name).ToList();
        // Without a configuration only where the class names columns already (ProjectStyle.ColumnAttributes) – then a note
        // with the line instead.
        if (declarations.Count > 0 && context.Style.ColumnAttributes)
        {
            var (type, declaration) = declarations[0];
            if (declaration.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => AttributeName(a) == "Column") is { } attribute)
            {
                // [Column(TypeName = "…")] names no column yet; a second [Column] would not compile (CS0579; review since 3.84.0, F).
                if (attribute.ArgumentList is { } arguments)
                {
                    context.Edits.Insert(type.File, arguments.OpenParenToken.Span.End, arguments.Arguments.Count > 0 ? name + ", " : name);
                }
                else
                {
                    context.Edits.Insert(type.File, attribute.Name.Span.End, $"({name})");
                }

                return;
            }

            var text = type.File.File.Text;
            var lineStart = FileEdits.LineStart(text, declaration.SpanStart);
            if (text[lineStart..declaration.SpanStart].Trim().Length == 0)
            {
                context.Edits.Insert(type.File, lineStart, FileEdits.IndentAt(text, declaration.SpanStart) + $"[Column({name})]" + type.File.File.Format.NewLine);
            }
            else
            {
                context.Edits.Insert(type.File, declaration.SpanStart, $"[Column({name})] "); // shares its line with another member
            }

            return;
        }

        if (context.Configured(property.Name).FirstOrDefault() is { Chain: [var first, ..], Site: var site })
        {
            context.Edits.Insert(site.File, first.Span.End, $".HasColumnName({name})");
        }
        else if (context.Sites.FirstOrDefault() is { } any)
        {
            AddStatement(context, any, property.Name, $".HasColumnName({name});");
        }
        else
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NoConfiguration, context.Name, $"builder.Property(x => x.{CSharpCode.Identifier(property.Name)}).HasColumnName({name});"));
        }
    }

    private static void Drop(Context context, PropertyExport? property, string column)
    {
        if (property is null)
        {
            return;
        }

        var declarations = context.Declarations(property.Name).ToList();
        foreach (var (type, declaration) in declarations)
        {
            context.Edits.RemoveLines(type.File, declaration);
        }

        if (declarations.Count == 0 && !property.IsShadow)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_DeclaredElsewhere, property.Name, context.Name));
        }

        var removed = new HashSet<ExpressionStatementSyntax>();
        foreach (var (site, statement, _) in context.Configured(property.Name))
        {
            context.Edits.RemoveLines(site.File, statement);
            removed.Add(statement);
        }

        // Keys, indexes and relationships naming the property stay: they need a decision (the property's lines are gone).
        void StillNamed(ScannedFile file, SyntaxNode node) =>
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_StillNamed, property.Name, file.Relative, file.LineOf(node.SpanStart), OneLine(node)));

        foreach (var (type, node) in context.Types.SelectMany(t => MentionsIn(t.Declaration, property.Name), (t, n) => (t, n)))
        {
            StillNamed(type.File, node);
        }

        foreach (var site in context.Sites.Concat(context.Others))
        {
            foreach (var statement in site.Statements.Where(s => !removed.Contains(s) && Mentions(s, property.Name)))
            {
                StillNamed(site.File, statement);
            }
        }

        foreach (var (file, call) in context.OtherForms(property.Name))
        {
            StillNamed(file, CallsAfter(call).LastOrDefault() ?? call);
        }

        var navigations = context.Entity.Entity.ForeignKeys.Where(k => k.Properties.Contains(property.Name, StringComparer.Ordinal)).Select(k => k.Navigation).OfType<string>().ToList();
        foreach (var (file, attribute, navigation) in ForeignMentions(context, property.Name, navigations))
        {
            if (navigation is null)
            {
                StillNamed(file, attribute);
            }
            else
            {
                context.Notes.Add(TextFormat.Format(CodeEditText.Note_InverseNamed, navigation, file.Relative, file.LineOf(attribute.SpanStart), OneLine(attribute)));
            }
        }

        NameSwitchedOff(context, property.Name);

        if (context.Entity.Entity.PrimaryKey.Contains(property.Name, StringComparer.Ordinal))
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_KeyDropped, property.Name, column));
        }

        foreach (var navigation in navigations)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NavigationLeft, navigation, property.Name));
        }
    }

    /// <summary>
    /// Attributes on navigations that lead to the entity from another class (or this one) and name something of it (GW-14): the
    /// property as the foreign key (<c>[ForeignKey("KundeId")] List&lt;Auftrag&gt; Auftraege</c>), or one of the
    /// <paramref name="navigations"/> over it (<c>[InverseProperty("Kunde")]</c>), returned with its name.
    /// </summary>
    private static IEnumerable<(ScannedFile File, AttributeSyntax Attribute, string? Navigation)> ForeignMentions(Context context, string property, IReadOnlyCollection<string> navigations)
    {
        var own = context.Types.Select(t => t.Declaration).ToHashSet();
        foreach (var type in context.Scan.Types)
        {
            foreach (var member in type.Declaration.Members.OfType<PropertyDeclarationSyntax>().Where(m => m.AttributeLists.Count > 0))
            {
                var element = member.Type is NullableTypeSyntax nullable ? nullable.ElementType : member.Type;
                var many = element is ArrayTypeSyntax array ? array.ElementType : element.DescendantNodesAndSelf().OfType<GenericNameSyntax>().FirstOrDefault()?.TypeArgumentList.Arguments.LastOrDefault();
                if (!context.Scan.Names(many ?? element, context.Entity.Entity.ClrType, type.File))
                {
                    continue;
                }

                // A single one names the foreign key of its own class, if that has a property of the name.
                var theirs = !own.Contains(type.Declaration)
                             && (many is not null || !context.Scan.TypesNamed(type.FullName).Any(t => t.Declaration.Members.OfType<PropertyDeclarationSyntax>().Any(p => p.Identifier.ValueText == property)));
                foreach (var attribute in member.AttributeLists.SelectMany(l => l.Attributes))
                {
                    switch (AttributeName(attribute))
                    {
                        case "ForeignKey" when theirs && NamesIn(attribute, [property]) is not null:
                            yield return (type.File, attribute, null);
                            break;
                        case "InverseProperty" when NamesIn(attribute, navigations) is { } navigation:
                            yield return (type.File, attribute, navigation);
                            break;
                    }
                }
            }
        }
    }

    /// <summary>What the property is configured by that this change leaves alone: other forms, code switched off.</summary>
    private static void NameOtherPlaces(Context context, string property)
    {
        foreach (var (file, call) in context.OtherForms(property))
        {
            var note = TextFormat.Format(CodeEditText.Note_OtherForm, property, file.Relative, file.LineOf(call.SpanStart), OneLine(CallsAfter(call).LastOrDefault() ?? call));
            if (!context.Notes.Contains(note))
            {
                context.Notes.Add(note); // a column renamed and longer comes twice
            }
        }

        NameSwitchedOff(context, property);
    }

    /// <summary>
    /// The entity's files name the property in code an <c>#if</c> switches off: parsed without the project's symbols, it is plain
    /// text here (deep review 3.84.0 code-write, GW-16).
    /// </summary>
    private static void NameSwitchedOff(Context context, string property)
    {
        var word = new Regex($@"\b{Regex.Escape(property)}\b");
        foreach (var file in context.Types.Select(t => t.File).Concat(context.Sites.Select(s => s.File)).Distinct())
        {
            foreach (var trivia in file.Root.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia)))
            {
                if (word.Match(trivia.ToString()) is { Success: true } match)
                {
                    var note = TextFormat.Format(CodeEditText.Note_SwitchedOff, property, file.Relative, file.LineOf(trivia.SpanStart + match.Index));
                    if (!context.Notes.Contains(note))
                    {
                        context.Notes.Add(note);
                    }
                }
            }
        }
    }

    private static string OneLine(SyntaxNode node) => string.Join(' ', node.ToString().Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Where the class still names a property that goes: an attribute's text (<c>[Index("Name")]</c>, <c>[ForeignKey("A, B")]</c>)
    /// passes the compiler and fails when EF builds the model, a computed property's body does not compile (GW-14).
    /// </summary>
    private static IEnumerable<SyntaxNode> MentionsIn(TypeDeclarationSyntax type, string property)
    {
        foreach (var attribute in type.AttributeLists.Concat(type.Members.Where(m => !Declares(m)).SelectMany(m => m.AttributeLists)).SelectMany(l => l.Attributes))
        {
            if (NamesIn(attribute, [property]) is not null)
            {
                yield return attribute;
            }
        }

        foreach (var member in type.Members.Where(m => !Declares(m) && m is not BaseTypeDeclarationSyntax))
        {
            if (member.DescendantNodes().OfType<IdentifierNameSyntax>().FirstOrDefault(n => n.Identifier.ValueText == property && IsOwnMember(n)) is { } named
                && named.Ancestors().FirstOrDefault(a => a is ArrowExpressionClauseSyntax or StatementSyntax and not BlockSyntax) is { } node)
            {
                yield return node;
            }
        }

        bool Declares(MemberDeclarationSyntax member) => member is PropertyDeclarationSyntax p && p.Identifier.ValueText == property;

        // Name or this.Name, not other.Name
        static bool IsOwnMember(IdentifierNameSyntax name) => name.Parent is not MemberAccessExpressionSyntax access || access.Name != name || access.Expression is ThisExpressionSyntax;
    }

    /// <summary>The first of the <paramref name="members"/> an attribute names, as text (<c>"A, B"</c>) or in <c>nameof</c>.</summary>
    private static string? NamesIn(AttributeSyntax attribute, IReadOnlyCollection<string> members) =>
        members.FirstOrDefault(member => attribute.DescendantNodes().Any(n => n switch
        {
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal => literal.Token.ValueText.Split(',').Any(p => p.Trim() == member),
            IdentifierNameSyntax name when name.Identifier.ValueText == member => name.Parent is ArgumentSyntax || name.Parent is MemberAccessExpressionSyntax access && access.Name == name, // nameof
            _ => false,
        }));

    /// <summary>Adds or removes the <c>?</c> of the property's type; a reference type only where the project annotates them.</summary>
    private static void Nullability(Context context, ScannedFile file, TypeSite type, PropertyDeclarationSyntax declaration, bool nullable, bool reference)
    {
        if (nullable && declaration.Type is not NullableTypeSyntax && (!reference || context.Style.NullableReferences))
        {
            context.Edits.Insert(file, declaration.Type.Span.End, "?");
        }
        else if (!nullable && declaration.Type is NullableTypeSyntax nullableType)
        {
            context.Edits.Remove(file, nullableType.QuestionToken.Span);
            if (reference && context.Style.NullableReferences && declaration.Initializer is null && declaration.AccessorList is { } accessors)
            {
                // never null now: initialized as the class does it with its other properties of the type
                var element = nullableType.ElementType.ToString();
                if ((Initializer(type, element) ?? (element == "string" ? "\"\"" : null)) is { } value)
                {
                    context.Edits.Insert(file, accessors.Span.End, $" = {value};");
                }
            }
        }
    }

    /// <summary>The initializer most properties of the type <paramref name="type"/> in the class have (<c>""</c>, <c>string.Empty</c>, <c>null!</c>).</summary>
    private static string? Initializer(TypeSite site, string type) =>
        site.Declaration.Members.OfType<PropertyDeclarationSyntax>()
            .Where(p => p.Type.ToString() == type && p.Initializer is not null)
            .GroupBy(p => p.Initializer!.Value.ToString())
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

    /// <summary>
    /// The scale of <c>HasPrecision(p, s)</c>/<c>[Precision(p, s)]</c>; one written without (<c>HasPrecision(12)</c>) gets it
    /// behind the precision when the scale changed – before, nothing changed and nothing was said (review WP-41).
    /// </summary>
    private static void Scale(Context context, ScannedFile file, ExpressionSyntax? scale, ExpressionSyntax precision, ColumnInfo before, ColumnInfo after)
    {
        if (scale is not null)
        {
            Number(context, file, scale, after.Scale ?? 0, before.Scale != after.Scale);
        }
        else if (before.Scale != after.Scale && after.Scale is { } value)
        {
            context.Edits.Insert(file, precision.Span.End, ", " + value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Replaces a number literal; anything else (a constant) is named for the user.</summary>
    /// <returns>Whether the project configures this facet here.</returns>
    private static bool Number(Context context, ScannedFile file, ExpressionSyntax expression, int value, bool changed)
    {
        if (!changed)
        {
            return true;
        }

        if (expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NumericLiteralExpression } or PrefixUnaryExpressionSyntax { Operand: LiteralExpressionSyntax })
        {
            context.Edits.Replace(file, expression.Span, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NotALiteral, expression.ToString(), file.Relative, file.LineOf(expression.SpanStart), value));
        }

        return true;
    }

    /// <summary>
    /// The numbers in a store type like <c>"VARCHAR2(50 CHAR)"</c> or <c>"NUMBER(12,2)"</c>: replaced in place, the rest of the
    /// text as the project wrote it.
    /// </summary>
    /// <param name="retyped">The property's C# type is replaced: the numbers are the new column's in any case.</param>
    /// <returns>Whether the text names a size.</returns>
    private static bool ColumnType(Context context, ScannedFile file, string property, ExpressionSyntax expression, ColumnInfo before, ColumnInfo after, bool retyped = false)
    {
        if (expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal || literal.Token.Text.StartsWith('@'))
        {
            return false;
        }

        var text = literal.Token.ValueText;

        // VARCHAR2(50) for a column that is NVARCHAR2(100) now, "DATE" for a TIMESTAMP: new numbers would leave the old type.
        // Compared with the column, not with "before" – from the model drift, before already has the column's type; Oracle's
        // synonyms count as the same ("decimal(12,2)" for a NUMBER is the project's own spelling; review WP-104).
        if (!string.Equals(BaseType(text), BaseType(after.DataType), StringComparison.Ordinal))
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_StoreTypeByHand, property, file.Relative, file.LineOf(literal.SpanStart), after.DisplayType));
            return true;
        }

        if (StoreType().Match(text) is not { Success: true } match)
        {
            return false;
        }

        var sized = OracleTypes.HasLength(after.DataType);
        var first = sized ? after.Length : after.Precision;
        if (first is null)
        {
            context.Notes.Add(TextFormat.Format(CodeEditText.Note_NotALiteral, text, file.Relative, file.LineOf(literal.SpanStart), after.DisplayType));
            return true;
        }

        var result = text[..match.Groups["a"].Index] + first.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var at = match.Groups["a"].Index + match.Groups["a"].Length;
        if (!sized && match.Groups["b"].Success)
        {
            result += text[at..match.Groups["b"].Index] + (after.Scale ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            at = match.Groups["b"].Index + match.Groups["b"].Length;
        }
        else if (!sized && after.Scale is > 0)
        {
            result += $",{after.Scale.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }

        if (sized && match.Groups["sem"].Success && OracleTypes.HasLengthSemantics(after.DataType))
        {
            var word = after.CharSemantics ? "CHAR" : "BYTE";
            var original = match.Groups["sem"].Value;
            result += text[at..match.Groups["sem"].Index] + (char.IsLower(original[0]) ? word.ToLowerInvariant() : word);
            at = match.Groups["sem"].Index + match.Groups["sem"].Length;
        }

        result += text[at..];
        // Not for a mere NULL change: numbers that differ from the column's were not reported then (deep review 3.84.0 code-write, GD16).
        if (result != text && (retyped || ColumnChanges.FacetsDiffer(before with { Nullable = after.Nullable }, after)))
        {
            context.Edits.Replace(file, literal.Span, CSharpCode.String(result));
        }

        return true;
    }

    /// <summary><c>IsRequired()</c>/<c>IsRequired(true)</c> → true, <c>IsRequired(false)</c> → false; null for anything else.</summary>
    private static bool? Requires(SeparatedSyntaxList<ArgumentSyntax> args) => args switch
    {
        [] => true,
        [{ Expression: var e }] when e.IsKind(SyntaxKind.TrueLiteralExpression) => true,
        [{ Expression: var e }] when e.IsKind(SyntaxKind.FalseLiteralExpression) => false,
        _ => null,
    };

    private static void RemoveCall(Context context, ScannedFile file, InvocationExpressionSyntax call)
    {
        if (call.Expression is MemberAccessExpressionSyntax access)
        {
            context.Edits.Remove(file, TextSpan.FromBounds(access.Expression.Span.End, call.Span.End));
        }
    }

    /// <summary>
    /// Removes attributes, those of one list with one edit each that do not touch: <c>[Required, MaxLength(20)]</c> losing both
    /// removed the comma twice, which overlapped.
    /// </summary>
    private static void RemoveAttributes(Context context, IReadOnlyList<Facet> gone)
    {
        foreach (var group in gone.Select(f => (f.File, Attribute: (AttributeSyntax)f.Node)).Distinct().GroupBy(f => (f.File, List: (AttributeListSyntax)f.Attribute.Parent!)))
        {
            var (file, list) = group.Key;
            var removed = group.Select(g => g.Attribute).ToHashSet();
            var kept = list.Attributes.Where(a => !removed.Contains(a)).ToList();
            if (kept.Count == 0)
            {
                RemoveList(context, file, list);
                continue;
            }

            // Before a kept one: up to the next attribute ("Required, "); behind the last kept one: all at once (", Required").
            foreach (var attribute in removed.Where(a => a.SpanStart < kept[^1].SpanStart))
            {
                context.Edits.Remove(file, TextSpan.FromBounds(attribute.SpanStart, list.Attributes[list.Attributes.IndexOf(attribute) + 1].SpanStart));
            }

            if (list.Attributes[^1] is var last && last != kept[^1])
            {
                context.Edits.Remove(file, TextSpan.FromBounds(kept[^1].Span.End, last.Span.End));
            }
        }
    }

    /// <summary>Removes a whole attribute list with its line, or with the spaces behind it where it shares the line.</summary>
    private static void RemoveList(Context context, ScannedFile file, AttributeListSyntax list)
    {
        var text = file.File.Text;
        var lineStart = FileEdits.LineStart(text, list.SpanStart);
        var alone = text[lineStart..list.SpanStart].Trim().Length == 0 && text[list.Span.End..FileEdits.LineEnd(text, list.Span.End)].Trim().Length == 0;
        if (alone)
        {
            context.Edits.Remove(file, TextSpan.FromBounds(lineStart, FileEdits.LineEnd(text, list.Span.End)));
            return;
        }

        var end = list.Span.End;
        while (end < text.Length && text[end] == ' ')
        {
            end++;
        }

        context.Edits.Remove(file, TextSpan.FromBounds(list.SpanStart, end));
    }

    /// <summary>
    /// The calls that follow <paramref name="call"/> in its chain: <c>.HasMaxLength(…)</c>, <c>.IsRequired()</c> behind a <c>Property(…)</c>.
    /// </summary>
    private static IEnumerable<InvocationExpressionSyntax> CallsAfter(InvocationExpressionSyntax call)
    {
        while (call.Parent is MemberAccessExpressionSyntax access && access.Expression == call && access.Parent is InvocationExpressionSyntax next)
        {
            yield return next;
            call = next;
        }
    }

    /// <summary>
    /// The calls of a chain from the first one on <paramref name="prefix"/>: <c>builder.Property(…)</c>,
    /// <c>.HasMaxLength(…)</c> … – for <c>modelBuilder.Entity&lt;T&gt;().Property(…)</c> from <c>Property</c> on.
    /// </summary>
    internal static IReadOnlyList<InvocationExpressionSyntax> Chain(ExpressionSyntax expression, string prefix)
    {
        var calls = new List<InvocationExpressionSyntax>();
        var current = expression;
        while (current is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation)
        {
            calls.Insert(0, invocation);
            if (access.Expression.ToString() == prefix)
            {
                return calls;
            }

            current = access.Expression;
        }

        return [];
    }

    internal static string? MethodName(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Name: var name } ? name.Identifier.ValueText : null;

    /// <summary><c>{prefix}.Property(…)</c> (also <c>Property&lt;T&gt;("Name")</c>).</summary>
    private static bool IsProperty(InvocationExpressionSyntax call, string prefix) =>
        call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == "Property" && access.Expression.ToString() == prefix;

    /// <summary>The property a <c>Property(x =&gt; x.Name)</c>, <c>Property("Name")</c> or <c>Property(nameof(…Name))</c> names.</summary>
    private static string? PropertyOf(InvocationExpressionSyntax call, string prefix) => IsProperty(call, prefix) ? NamedProperty(call) : null;

    /// <summary>The same for a <c>Property(…)</c> on any builder.</summary>
    private static string? NamedProperty(InvocationExpressionSyntax call)
    {
        if (call.ArgumentList.Arguments is not [var argument])
        {
            return null;
        }

        return argument.Expression switch
        {
            LambdaExpressionSyntax { Body: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target, Name: var member } } lambda
                when target.Identifier.ValueText == Parameter(lambda)?.Identifier.ValueText => member.Identifier.ValueText,
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal => literal.Token.ValueText,
            InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" }, ArgumentList.Arguments: [var named] } =>
                named.Expression switch
                {
                    MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                    IdentifierNameSyntax i => i.Identifier.ValueText,
                    _ => null,
                },
            _ => null,
        };
    }

    /// <summary>The lambda parameter of <c>Property(a =&gt; a.Name)</c>: new lines are written the same way.</summary>
    private static string? LambdaParameter(InvocationExpressionSyntax call, string prefix) =>
        IsProperty(call, prefix) && call.ArgumentList.Arguments is [{ Expression: LambdaExpressionSyntax lambda }] ? Parameter(lambda)?.Identifier.Text : null;

    /// <summary>The one parameter of <c>x =&gt; …</c> or <c>(x) =&gt; …</c>.</summary>
    private static ParameterSyntax? Parameter(LambdaExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => simple.Parameter,
        ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var only] } => only,
        _ => null,
    };

    /// <summary>The statement names the property as a member (<c>x.Name</c>) or in <c>nameof</c>/a string.</summary>
    private static bool Mentions(ExpressionStatementSyntax statement, string property) =>
        statement.DescendantNodes().Any(n => n switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } => member == property,
            AnonymousObjectMemberDeclaratorSyntax { NameEquals: null, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } } => member == property,
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal => literal.Token.ValueText == property,
            _ => false,
        });

    private static string AttributeName(AttributeSyntax attribute)
    {
        var name = attribute.Name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => attribute.Name.ToString(),
        };
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    /// <summary>
    /// A type without its numbers, Oracle's synonyms as Oracle stores them: <c>"TIMESTAMP(6) WITH TIME ZONE"</c> →
    /// <c>"TIMESTAMP WITH TIME ZONE"</c>, <c>"VARCHAR2(50 CHAR)"</c> → <c>"VARCHAR2"</c>, <c>"decimal(12,2)"</c> →
    /// <c>"NUMBER"</c>.
    /// </summary>
    private static string BaseType(string type) =>
        string.Join(' ', Sizes().Replace(type, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant() switch
        {
            "DECIMAL" or "DEC" or "NUMERIC" or "INTEGER" or "INT" or "SMALLINT" => "NUMBER",
            "VARCHAR" or "CHARACTER VARYING" or "CHAR VARYING" => "VARCHAR2",
            "CHARACTER" => "CHAR",
            "NCHAR VARYING" or "NATIONAL CHARACTER VARYING" or "NATIONAL CHAR VARYING" => "NVARCHAR2",
            "NATIONAL CHARACTER" or "NATIONAL CHAR" => "NCHAR",
            "DOUBLE PRECISION" or "REAL" => "FLOAT",
            var other => other,
        };

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex Sizes();

    /// <summary><c>VARCHAR2(50 CHAR)</c>, <c>NUMBER(12, 2)</c>, <c>nvarchar2(20)</c>: the type, its numbers and the semantics.</summary>
    [GeneratedRegex(@"^\s*(?<type>[A-Za-z_][A-Za-z0-9_ ]*?)\s*\(\s*(?<a>\d+)\s*(?:,\s*(?<b>-?\d+)\s*)?(?:\s+(?<sem>CHAR|BYTE))?\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex StoreType();
}
