using System.Text;
using System.Text.RegularExpressions;
using FerretSharp.Core.Query;
using FerretSharp.Core.Relations;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;

namespace FerretSharp.Core.ClrModel;

/// <summary>How the C# of a query from the diagram is written (WP-69): names and style, the user's choice in the preview.</summary>
/// <param name="ClassName">The static class that holds the expressions.</param>
/// <param name="PredicateName">The expression (or method, with parameters) of the conditions of the root and its parents.</param>
/// <param name="ProjectionName">The expression that builds the DTO.</param>
/// <param name="Namespace">A file-scoped namespace for the code; null or empty for none.</param>
/// <param name="WithDto">Writes the DTO class too (off when the project has it already).</param>
/// <param name="DtoAsRecord">The DTO as <c>record</c> with <c>init</c>, else as <c>class</c> with <c>set</c>.</param>
/// <param name="LinqKit">
/// Composes with LinqKit (<c>Invoke</c>, <c>Linq.Expr(…).Expand()</c>): an expression per value and one for a chosen child.
/// Without it every value stands in the projection as a whole path.
/// </param>
/// <param name="Template">Lines for the project's own mapping instead of the projection; null for the projection.</param>
public sealed record QueryCodeOptions(
    string ClassName, string PredicateName, string ProjectionName, string DtoName, string? Namespace = null, bool WithDto = true,
    bool DtoAsRecord = true, bool LinqKit = true, QueryLineTemplate? Template = null)
{
    /// <summary>Names from the root's entity: <c>AuftragQueries</c>, <c>Filter</c>, <c>Projection</c>, <c>AuftragRow</c>.</summary>
    public static QueryCodeOptions For(string entity) => new($"{entity}Queries", "Filter", "Projection", $"{entity}Row");
}

/// <summary>
/// A project's own mapping (WP-69): a head, a line per value and a foot, with <c>{Entity}</c>, <c>{Dto}</c>,
/// <c>{Expression}</c> (the value's expression or its field) and <c>{Property}</c>. Only text is filled in.
/// </summary>
public sealed record QueryLineTemplate(string Head, string Line, string Foot);

/// <param name="Code">The static class with the expressions (and the DTO) to copy into the project.</param>
/// <param name="Usage">How to query with it: <c>db.Auftraege.Where(Filter).Select(Projection)</c>.</param>
/// <param name="Script">Code and usage for the LINQ console (no namespace, always the projection).</param>
/// <param name="SingleRead">
/// The query that reads each chosen child once (<c>SelectMany … Take(1).DefaultIfEmpty()</c>) – offered when a chosen child
/// has more than one value: with an expression per value its subquery stands in the SQL once per value; null otherwise.
/// </param>
/// <param name="Parameters">The parameters with the filters' values, to declare them in the LINQ console.</param>
/// <param name="Notes">What is left out of the code or written differently, one sentence each.</param>
/// <param name="Joins">
/// The steps without a navigation that the code reads through the context instead (WP-98), one sentence each – nothing is
/// missing there, so they are no <paramref name="Notes"/>.
/// </param>
public sealed record QueryCode(
    string Code, string Usage, string Script, string? SingleRead, IReadOnlyList<LinqParameter> Parameters, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Joins)
{
    /// <summary>
    /// The parameters as variables of the LINQ console: <c>DateTime ab = new DateTime(2026, 10, 1);</c> – typed, as
    /// <c>var nr = 5;</c> is an int a short parameter does not take (review).
    /// </summary>
    public string Variables => string.Join("\r\n", Parameters.Select(p => $"{p.Type} {CSharpCode.Identifier(p.Name)} = {p.Value};"));
}

/// <summary>
/// The C# of a query built in the relationship diagram (WP-69), in the style of hand-written query extensions: an
/// expression per value over the root entity (optional navigations with <c>!</c>, value types through them nullable), a
/// chosen child as an expression of its own that the values use through LinqKit's <c>Invoke</c>, the conditions of root
/// and parents as a predicate, and a projection into a DTO – or the project's own mapping lines. Conditions follow the
/// grid's semantics (<see cref="LinqFilter"/>). A step without a navigation reads through the context instead (WP-98): a
/// parent as <c>db.Kunden.Where(k => k.Id == a.KundeId).FirstOrDefault()</c>, a chosen child as <c>db.Positionen.Where(p =>
/// p.AuftragId == a.Id &amp;&amp; …)</c>, and every member that needs it takes the context as a parameter. Parts without a C#
/// form (no entity, a key column without property) stay out with a note; the SQL has them.
/// </summary>
public static partial class QueryCodeBuilder
{
    private const string Indent = "    ";

    /// <summary>Why the query has no C# at all; null if it has.</summary>
    public static string? Unavailable(QueryDesign design, ClrModelMapping? mapping) =>
        mapping?.EntityOf(design.Root) is null ? ClrModelText.NoEntity : null;

    public static QueryCode Build(QueryDesign design, ClrModelMapping mapping, Func<TableRef, TableDetails> detailsOf, QueryCodeOptions options)
    {
        if (Unavailable(design, mapping) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        return new Writer(design, mapping, detailsOf, options).Write();
    }

    /// <summary>A C# name the user typed: letters, digits and <c>_</c>, not starting with a digit, no keyword.</summary>
    public static bool IsName(string? name) =>
        name is { Length: > 0 } && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_')
        && CSharpCode.Identifier(name) == name;

    [GeneratedRegex(@"\{(Entity|Dto|Expression|Property)\}")]
    private static partial Regex TemplatePlaceholder();

    private sealed class Writer
    {
        private static readonly HashSet<string> ValueTypes = new(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "decimal", "double", "float", "char",
            "DateTime", "DateOnly", "TimeOnly", "DateTimeOffset", "TimeSpan", "Guid",
        };

        private static readonly HashSet<string> NumberTypes = new(StringComparer.Ordinal)
        {
            "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "decimal", "double", "float",
        };

        /// <summary>
        /// Stands for the context parameter while the code is written: whether a member needs the context shows in its text,
        /// a mark no name or literal contains; <see cref="Write"/> puts <see cref="ContextName"/> in its place.
        /// </summary>
        private const string Context = "\u0001context\u0002";

        private const string ContextName = "db";

        private readonly QueryDesign _design;
        private readonly ClrModelMapping _mapping;
        private readonly Func<TableRef, TableDetails> _detailsOf;
        private readonly QueryCodeOptions _options;
        private readonly List<string> _notes = [];

        /// <summary>The steps through the context with their sentence for <see cref="QueryCode.Joins"/> – shown only once written.</summary>
        private readonly List<(QueryNode Node, string Text)> _joins = [];

        /// <summary>The steps through the context whose subquery stands in the code (a step without values or conditions does not).</summary>
        private readonly HashSet<QueryNode> _written = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<QueryNode, NodeCode> _nodes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<QueryNode, bool> _helperNeedsContext = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        /// <summary>The lambda parameters of the joins (<see cref="Join.Lambda"/>), which no other lambda may take.</summary>
        private readonly HashSet<string> _lambdas = new(StringComparer.Ordinal);

        private readonly string _root;
        private readonly string _rootParameter;

        /// <summary>The range of the query that reads each child once: <c>x</c>, unless the root has that name (<c>x.x.Nr</c>).</summary>
        private readonly string _range;
        private bool _filtered;
        private bool _predicateNeedsContext;

        public Writer(QueryDesign design, ClrModelMapping mapping, Func<TableRef, TableDetails> detailsOf, QueryCodeOptions options)
        {
            _design = design;
            _mapping = mapping;
            _detailsOf = detailsOf;
            _options = options with
            {
                ClassName = Checked(options.ClassName, QueryCodeOptions.For(EntityName(design.Nodes[0])).ClassName),
                PredicateName = Checked(options.PredicateName, "Filter"),
                ProjectionName = Checked(options.ProjectionName, "Projection"),
                DtoName = Checked(options.DtoName, QueryCodeOptions.For(EntityName(design.Nodes[0])).DtoName),
            };
            _root = EntityName(design.Nodes[0]);
            _rootParameter = CSharpCode.LambdaName(_root, []);
            _range = _rootParameter == "x" ? "row" : "x";

            // A member named as its class does not compile (CS0542), a parameter named as the lambda's neither (CS0136); the
            // usage and the console always have the context as db, a member taking it a second parameter so (CS0100).
            _names.UnionWith([_options.PredicateName, _options.ProjectionName, _options.ClassName, _options.DtoName, _rootParameter, ContextName]);
            foreach (var node in design.Nodes)
            {
                Resolve(node);
            }
        }

        public QueryCode Write()
        {
            var values = Values();
            var (predicate, parameters) = Predicate();
            _filtered = predicate is not null;
            _predicateNeedsContext = predicate?.Contains(Context, StringComparison.Ordinal) == true;
            var helpers = _design.Nodes.Where(n => n.IsChosenChild && _nodes[n].Available && UsedByValues(n, values)).ToList();

            var members = new List<string>();
            if (_options.LinqKit)
            {
                members.AddRange(helpers.Select(Helper));
                members.AddRange(values.Where(v => !v.Node.IsRoot).Select(ValueField));
            }

            if (predicate is not null)
            {
                members.Add(predicate);
            }

            var projection = Projection(values);
            var projectionNeedsContext = projection.Contains(Context, StringComparison.Ordinal);
            var mapping = _options.Template is { } template ? Mapping(template, values) : null;
            if (mapping?.Contains(Context, StringComparison.Ordinal) == true)
            {
                Note(TextFormat.Format(ClrModelText.QueryTemplateContext, ContextName, ContextType().Name));
            }

            var copyMembers = new List<string>(members) { mapping ?? projection };
            var scriptMembers = new List<string>(members) { projection };
            var dto = _options.WithDto ? Dto(values) : null;

            var usage = Usage(parameters, projectionNeedsContext);
            var code = new StringBuilder();
            if (_options.Namespace is { Length: > 0 } ns && IsNamespace(ns))
            {
                code.Append("namespace ").Append(ns).Append(";\r\n\r\n");
            }
            else if (_options.Namespace is { Length: > 0 } invalid)
            {
                Note(TextFormat.Format(ClrModelText.QueryNamespaceInvalid, invalid));
            }

            code.Append(Class(copyMembers));
            if (dto is not null)
            {
                code.Append("\r\n\r\n").Append(dto);
            }

            // A script has no project setting for nullable reference types: without it, string? warns (CS8632, E2E).
            var script = new StringBuilder(Usings(scriptMembers.Any(m => m.Contains(Context, StringComparison.Ordinal)))).Append("\r\n#nullable enable\r\n\r\n").Append(Class(scriptMembers));
            if (dto is not null)
            {
                script.Append("\r\n\r\n").Append(dto);
            }

            script.Append("\r\n\r\n").Append(usage);
            var singleRead = helpers.Any(h => values.Count(v => ReferenceEquals(ZoneOf(v.Node), h)) > 1) ? SingleRead(values, parameters) : null;
            return new QueryCode(
                Named(Usings(code.ToString().Contains(Context, StringComparison.Ordinal)) + "\r\n" + code), Named(usage), Named(script.ToString()), singleRead is null ? null : Named(singleRead), parameters, _notes,
                [.. _joins.Where(j => _written.Contains(j.Node)).Select(j => j.Text)]);
        }

        private static string Named(string text) => text.Replace(Context, ContextName, StringComparison.Ordinal);

        /// <summary>The usings; with a step through the context also its namespace, for the type of the members' parameter.</summary>
        private string Usings(bool context) =>
            "using System.Linq.Expressions;\r\nusing Microsoft.EntityFrameworkCore;\r\n" + (_options.LinqKit ? "using LinqKit;\r\n" : "")
            + (context && ContextType().Namespace is { Length: > 0 } ns ? $"using {ns};\r\n" : "");

        private string Class(IEnumerable<string> members) =>
            $"public static class {_options.ClassName}\r\n{{\r\n{string.Join("\r\n\r\n", members.Select(m => Indented(m, 1)))}\r\n}}";

        // --- What each node is in C# ---------------------------------------------------------------------------------

        /// <param name="Navigation">The navigation of the step: on the referencing entity to a parent, on the parent to its children.</param>
        /// <param name="Required">A parent through FK properties that are not nullable: no <c>!</c>, values keep their type.</param>
        /// <param name="Join">A step without navigation, read through the context instead (WP-98); null with a navigation.</param>
        private sealed record NodeCode(
            bool Available, EntityMapping? Entity, TablePresentation? Presentation, string? Navigation, bool Required, string Name, Join? Join = null);

        /// <summary>A step without navigation: the node's rows from the context, matched to the node before over the relationship's columns.</summary>
        /// <param name="Source">The node's entity from the context: <c>db.Kunden</c>, <c>db.Set&lt;Kunde&gt;()</c> (with <see cref="Context"/>).</param>
        /// <param name="Lambda">The lambda parameter of a parent's subquery; a chosen child takes the one of its expression.</param>
        /// <param name="Pairs">Per column pair the property on the node's entity and the one on the entity of the node before.</param>
        private sealed record Join(string Source, string Lambda, IReadOnlyList<(PropertyExport Own, PropertyExport Other)> Pairs);

        private static readonly NodeCode Unavailable = new(false, null, null, null, false, "");

        private void Resolve(QueryNode node)
        {
            var details = _detailsOf(node.Table);
            if (node.From is { } from && !_nodes[from].Available)
            {
                _nodes[node] = Unavailable;
                return;
            }

            var entity = _mapping.EntityOf(node.Table);
            if (entity is null)
            {
                Note(TextFormat.Format(ClrModelText.QueryNodeNoEntity, QueryDesign.Label(node)));
                _nodes[node] = Unavailable;
                return;
            }

            if (node.From is null)
            {
                _nodes[node] = new NodeCode(true, entity, TablePresentation.Create(details, _mapping, ClrNameDisplay.Front), null, true, "");
                return;
            }

            var fromEntity = _nodes[node.From].Entity!;
            var relation = node.Relation!;
            if (FindNavigation(node, fromEntity) is not { } found)
            {
                ResolveJoin(node, entity, fromEntity, details);
                return;
            }

            var (own, key, navigation) = found;
            var dependent = node.IsChosenChild ? own : fromEntity;
            var required = !node.IsChosenChild && key.Properties.All(p => dependent.Entity.Properties.FirstOrDefault(e => e.Name == p) is { Nullable: false });
            // EF joins a required navigation INNER, the SQL LEFT without a constraint that guarantees the parent (deep review 3.84.0
            // code-write, GD3; measured) – behind an optional one EF joins LEFT too, and a step nothing reads is no join.
            if (required && !ReachedOverOptional(node.From) && !QueryBuilder.IsGuaranteed(node, _detailsOf) && IsRead(node))
            {
                Note(TextFormat.Format(ClrModelText.QueryMayLoseRows, QueryDesign.Label(node), navigation));
            }

            var name = NodeName(node, node.IsChosenChild ? $"First{ShortName(own)}" : navigation);
            var presentation = ReferenceEquals(own, entity)
                ? TablePresentation.Create(details, _mapping, ClrNameDisplay.Front)
                : TablePresentation.Of(details, _mapping, own, ClrNameDisplay.Front);
            _nodes[node] = new NodeCode(true, own, presentation, navigation, required, name);
        }

        /// <summary>Whether a parent on the way from its part's root or chosen child to <paramref name="node"/> may be missing in C#.</summary>
        private bool ReachedOverOptional(QueryNode node) =>
            node is { From: { } from, IsChosenChild: false } && (!_nodes[node].Required || ReachedOverOptional(from));

        /// <summary>Whether the query reads the node or one behind it: a column or a condition.</summary>
        private bool IsRead(QueryNode node) => _design.Nodes.Any(n => (ReferenceEquals(n, node) || IsBelow(n, node))
            && (n.State.Columns.Count > 0 || n.State.Filters.Any(f => f.Condition.Enabled)));

        private static string ShortName(EntityMapping entity) => ClrModelMapping.ShortName(entity.Entity.ClrType);

        /// <summary>
        /// The navigation of a step: on any entity of the node's table, not only the first (two entities may share it), and
        /// of two keys over the same columns the one that has a navigation; null if none has one.
        /// </summary>
        private (EntityMapping Own, ForeignKeyExport Key, string Navigation)? FindNavigation(QueryNode node, EntityMapping fromEntity)
        {
            foreach (var (own, key) in Keys(node, fromEntity))
            {
                if ((node.IsChosenChild ? key is { IsUnique: false } ? key.InverseNavigation : null : key.Navigation) is { } navigation)
                {
                    return (own, key, navigation);
                }
            }

            return null;
        }

        /// <summary>The EF keys of a step: on every entity of the node's table, over the relationship's columns.</summary>
        private IEnumerable<(EntityMapping Own, ForeignKeyExport Key)> Keys(QueryNode node, EntityMapping fromEntity)
        {
            foreach (var own in _mapping.EntitiesOf(node.Table))
            {
                var (dependent, principal) = node.IsChosenChild ? (own, fromEntity) : (fromEntity, own);
                foreach (var key in dependent.Entity.ForeignKeys.Where(fk =>
                    fk.PrincipalEntity == principal.Entity.Name
                    && fk.Properties.Select(p => ColumnOf(dependent, p)).SequenceEqual(node.Relation!.FromColumns, StringComparer.Ordinal)))
                {
                    yield return (own, key);
                }
            }
        }

        /// <summary>
        /// A step without navigation (WP-98): the node's entity from the context, matched over the relationship's columns –
        /// each needs a property on both sides of a type that compares in C#, else the node stays out with a note.
        /// </summary>
        private void ResolveJoin(QueryNode node, EntityMapping entity, EntityMapping fromEntity, TableDetails details)
        {
            var label = QueryDesign.Label(node);
            var relation = node.Relation!;
            var (ownColumns, otherColumns) = node.IsChosenChild ? (relation.FromColumns, relation.ToColumns) : (relation.ToColumns, relation.FromColumns);
            if (entity.Entity.IsOwned)
            {
                Note(TextFormat.Format(ClrModelText.QueryJoinOwned, label, relation.Name, ShortName(entity)));
                _nodes[node] = Unavailable;
                return;
            }

            // The type goes into a using and the members' heads – from a model file it is foreign input (review WP-98).
            var (contextName, contextNamespace) = ContextType();
            if (!IsNamespace(contextName) || contextNamespace.Length > 0 && !IsNamespace(contextNamespace))
            {
                Note(TextFormat.Format(ClrModelText.QueryJoinContextType, label, relation.Name, _mapping.Model.ContextType));
                _nodes[node] = Unavailable;
                return;
            }

            var pairs = new List<(PropertyExport Own, PropertyExport Other)>();
            for (var i = 0; i < ownColumns.Count; i++)
            {
                if (entity.Properties.GetValueOrDefault(ownColumns[i]) is not { } own || fromEntity.Properties.GetValueOrDefault(otherColumns[i]) is not { } other)
                {
                    var missing = entity.Properties.ContainsKey(ownColumns[i]) ? otherColumns[i] : ownColumns[i];
                    Note(TextFormat.Format(ClrModelText.QueryJoinNoProperty, label, relation.Name, missing));
                    _nodes[node] = Unavailable;
                    return;
                }

                if (!Comparable(own, other))
                {
                    Note(TextFormat.Format(ClrModelText.QueryJoinTypes, label, relation.Name, $"{own.Name} ({own.ClrType})", $"{other.Name} ({other.ClrType})"));
                    _nodes[node] = Unavailable;
                    return;
                }

                pairs.Add((own, other));
            }

            var source = LinqFilter.Source(entity.Entity, Context);
            var lambda = CSharpCode.LambdaName(CSharpCode.LastWord(EntityName(node)), [_rootParameter, _range, .. _lambdas]);
            if (!node.IsChosenChild)
            {
                _lambdas.Add(lambda);
                _names.Add(lambda); // a parameter of the predicate around it gives way (CS0136, deep review 3.84.0 code-write, GD18)
            }

            // A parent is named after its key property (Bearbeiter for BearbeiterId) – two keys to one table keep apart.
            var keyName = pairs is [{ Other.Name: { Length: > 2 } fk }] && fk.EndsWith("Id", StringComparison.Ordinal) ? fk[..^2] : EntityName(node);
            var name = NodeName(node, node.IsChosenChild ? $"First{EntityName(node)}" : keyName);
            _nodes[node] = new NodeCode(true, entity, TablePresentation.Create(details, _mapping, ClrNameDisplay.Front), null, false, name, new Join(source, lambda, pairs));
            // A chosen child over a unique key has a reference navigation at most: one row, no set to choose the first from.
            var reference = node.IsChosenChild ? Keys(node, fromEntity).Select(k => k.Key.InverseNavigation).FirstOrDefault(n => n is not null) : null;
            var shown = source.Replace(Context, ContextName, StringComparison.Ordinal);
            _joins.Add((node, reference is null
                ? TextFormat.Format(ClrModelText.QueryNodeJoined, label, relation.Name, shown)
                : TextFormat.Format(ClrModelText.QueryNodeJoinedReference, label, relation.Name, shown, reference)));
        }

        /// <summary>
        /// Whether two key properties compare in C# with <c>==</c>: the same type, or two numbers with a built-in operator (an
        /// int key to a long column) – decimal has none with double or float (CS0019), ulong none with a signed integer (CS0034).
        /// </summary>
        private static bool Comparable(PropertyExport a, PropertyExport b)
        {
            bool Either(string one, Func<string, bool> other) => a.ClrType == one && other(b.ClrType) || b.ClrType == one && other(a.ClrType);
            return a.ClrType == b.ClrType
                || (a.Values is null && b.Values is null && NumberTypes.Contains(a.ClrType) && NumberTypes.Contains(b.ClrType)
                    && !Either("decimal", t => t is "double" or "float")
                    && !Either("ulong", t => t is "sbyte" or "short" or "int" or "long"));
        }

        /// <summary>The name of a node's values (its path's names) – a chosen child's is the name of its own expression too.</summary>
        private string NodeName(QueryNode node, string prefix)
        {
            var name = node.From is { IsRoot: false } f ? _nodes[f].Name + prefix : prefix;
            return node.IsChosenChild ? Unique(name) : name;
        }

        /// <summary>The comparison of a join: <c>k.Id == a.KundeId</c>, every column pair.</summary>
        private static string JoinCondition(Join join, string own, string other) =>
            string.Join(" && ", join.Pairs.Select(p => $"{LinqFilter.Member(own, p.Own)} == {LinqFilter.Member(other, p.Other)}"));

        private static string? ColumnOf(EntityMapping entity, string property) => entity.Properties.FirstOrDefault(p => p.Value.Name == property).Key;

        /// <summary>The short name of the node's entity – the one its step resolved to (<see cref="FindNavigation"/>) once known.</summary>
        private string EntityName(QueryNode node) =>
            ((_nodes.TryGetValue(node, out var code) ? code.Entity : null) ?? _mapping.EntityOf(node.Table)) is { } entity ? ShortName(entity) : node.Table.Name;

        /// <summary>The root or the chosen child whose part the node is in (<see cref="QueryBuilder.PartOf"/>).</summary>
        private static QueryNode ZoneOf(QueryNode node) => QueryBuilder.PartOf(node);

        /// <summary>
        /// The C# of a node: the access from <paramref name="anchor"/> on (it knows the root and chosen children of the
        /// context) through the navigations to parents, and whether it may be null.
        /// </summary>
        private (string Text, bool Nullable) MemberOf(QueryNode node, Func<QueryNode, (string Text, bool Nullable)?> anchor)
        {
            if (anchor(node) is { } own)
            {
                return own;
            }

            if (node.From is null || node.IsChosenChild)
            {
                throw new InvalidOperationException("The anchor knows the root and every chosen child.");
            }

            var (from, nullable) = MemberOf(node.From, anchor);
            var code = _nodes[node];
            var target = nullable ? from + "!" : from;
            if (code.Join is not null)
            {
                _written.Add(node);
            }

            return code.Join is { } join
                ? ($"{join.Source}.Where({join.Lambda} => {JoinCondition(join, join.Lambda, target)}).FirstOrDefault()", true)
                : ($"{target}.{CSharpCode.Identifier(code.Navigation!)}", nullable || !code.Required);
        }

        /// <summary>The anchor of an expression over the root: a chosen child through its own expression (LinqKit) or its whole path.</summary>
        private (string Text, bool Nullable)? RootAnchor(QueryNode node) =>
            node.IsRoot ? (_rootParameter, false)
            : node.IsChosenChild ? (_options.LinqKit ? $"{HelperCall(node)}.Invoke({_rootParameter})" : ChildPath(node, RootAnchor), true)
            : null;

        // --- A chosen child ---------------------------------------------------------------------------------------------

        private string HelperName(QueryNode child) => _nodes[child].Name;

        /// <summary>A chosen child's expression as the values use it: <c>FirstPosition</c>, with the context <c>FirstPosition(db)</c>.</summary>
        private string HelperCall(QueryNode child) => HelperName(child) + (HelperNeedsContext(child) ? $"({Context})" : "");

        private bool HelperNeedsContext(QueryNode child)
        {
            if (!_helperNeedsContext.TryGetValue(child, out var needs))
            {
                _helperNeedsContext[child] = needs = ChildPath(child, RootAnchor).Contains(Context, StringComparison.Ordinal);
            }

            return needs;
        }

        /// <summary>
        /// <c>a.Positionen.Where(p => …).OrderBy(p => p.PosNr).FirstOrDefault()</c>: the chosen child from its node – without
        /// navigation from the context, <c>db.Positionen.Where(p => p.AuftragId == a.Id &amp;&amp; …)</c>.
        /// </summary>
        /// <param name="taken">Lambda parameters of the context, which the child's must not shadow.</param>
        private string ChildPath(QueryNode child, Func<QueryNode, (string Text, bool Nullable)?> anchor, IReadOnlyCollection<string>? taken = null)
        {
            var (from, nullable) = MemberOf(child.From!, anchor);
            var code = _nodes[child];
            var lambda = CSharpCode.LambdaName(code.Navigation ?? CSharpCode.LastWord(EntityName(child)), [_rootParameter, .. taken ?? [], .. _lambdas]);
            var target = nullable ? from + "!" : from;
            var text = code.Join is null ? new StringBuilder(target).Append('.').Append(CSharpCode.Identifier(code.Navigation!)) : new StringBuilder(code.Join.Source);

            var zone = _design.Nodes.Where(n => ReferenceEquals(ZoneOf(n), child) && _nodes[n].Available).ToList();
            var conditions = new List<string>();
            if (code.Join is { } join)
            {
                _written.Add(child);
                conditions.Add(JoinCondition(join, lambda, target));
            }

            conditions.AddRange(zone.SelectMany(n => Conditions(n, n2 => ReferenceEquals(n2, child) ? (lambda, false) : null, parameters: false).Conditions));
            if (conditions.Count > 0)
            {
                text.Append($".Where({lambda} => ").AppendJoin(" && ", conditions).Append(')');
            }

            var order = Order(child, lambda);
            for (var i = 0; i < order.Count; i++)
            {
                var (member, descending) = order[i];
                text.Append(i == 0 ? descending ? ".OrderByDescending(" : ".OrderBy(" : descending ? ".ThenByDescending(" : ".ThenBy(")
                    .Append(lambda).Append(" => ").Append(member).Append(')');
            }

            return text.Append(".FirstOrDefault()").ToString();
        }

        /// <summary>The child's order, then its primary key (the first must be one row, not any).</summary>
        private List<(string Member, bool Descending)> Order(QueryNode child, string lambda)
        {
            var code = _nodes[child];
            var order = new List<(string, bool)>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sort in child.State.Sorts)
            {
                if (code.Entity!.Properties.GetValueOrDefault(sort.Column) is not { } property)
                {
                    Note(TextFormat.Format(ClrModelText.QueryOrderNoProperty, QueryDesign.Label(child), sort.Column));
                }
                else if (used.Add(property.Name))
                {
                    order.Add((LinqFilter.Member(lambda, property), sort.Descending));
                }
            }

            foreach (var key in code.Entity!.Entity.PrimaryKey.Where(used.Add))
            {
                if (code.Entity.Entity.Properties.FirstOrDefault(p => p.Name == key) is { } property)
                {
                    order.Add((LinqFilter.Member(lambda, property), false));
                }
            }

            return order;
        }

        private string Helper(QueryNode child)
        {
            var body = ChildPath(child, RootAnchor);
            var head = Head("private", $"Expression<Func<{_root}, {EntityName(child)}?>>", HelperName(child), body);
            return body.Contains(".Invoke(", StringComparison.Ordinal)
                ? $"{head}\r\n{Indent}Linq.Expr(({_root} {_rootParameter}) => {body}).Expand();"
                : $"{head} {_rootParameter} =>\r\n{Indent}{body};";
        }

        /// <summary>
        /// The head of a member up to its expression: a field (<c>private static readonly … Name =</c>), or a method when it
        /// has parameters or its body reads through the context (<c>private static … Name(AppDbContext db) =&gt;</c>).
        /// </summary>
        private string Head(string access, string type, string name, string body, IReadOnlyList<string>? parameters = null)
        {
            var all = new List<string>();
            if (body.Contains(Context, StringComparison.Ordinal))
            {
                all.Add($"{ContextType().Name} {Context}");
            }

            all.AddRange(parameters ?? []);
            return all.Count == 0 ? $"{access} static readonly {type} {name} =" : $"{access} static {type} {name}({string.Join(", ", all)}) =>";
        }

        /// <summary>The context's type from the model (<c>Shop.Data.AppDbContext</c>): its name in the code and its namespace for a <c>using</c>.</summary>
        private (string Name, string Namespace) ContextType()
        {
            var type = _mapping.Model.ContextType;
            var nested = type.IndexOf('+', StringComparison.Ordinal);
            var dot = (nested < 0 ? type : type[..nested]).LastIndexOf('.');
            return (type[(dot + 1)..].Replace('+', '.'), dot < 0 ? "" : type[..dot]);
        }

        private static bool UsedByValues(QueryNode child, IReadOnlyList<Value> values) =>
            values.Any(v => ReferenceEquals(ZoneOf(v.Node), child) || IsBelow(v.Node, child));

        private static bool IsBelow(QueryNode node, QueryNode above)
        {
            for (var n = node.From; n is not null; n = n.From)
            {
                if (ReferenceEquals(n, above))
                {
                    return true;
                }
            }

            return false;
        }

        // --- Values -------------------------------------------------------------------------------------------------------

        /// <param name="Name">The value's member as written: <c>@event</c> for a keyword.</param>
        private sealed record Value(QueryNode Node, PropertyExport Property, string Name, string Type, bool Cast);

        private List<Value> Values()
        {
            var values = new List<Value>();
            foreach (var node in _design.Nodes.Where(n => _nodes[n].Available))
            {
                var code = _nodes[node];
                foreach (var column in node.State.Columns)
                {
                    var index = code.Presentation!.Details.IndexOf(column.Column);
                    if (index < 0 || code.Presentation.PropertyOf(index) is not { } property || !code.Presentation.IsEntityProperty(index))
                    {
                        Note(TextFormat.Format(ClrModelText.QueryValueNoProperty, QueryDesign.Label(node), column.Column));
                        continue;
                    }

                    var optional = !node.IsRoot && MemberOf(node, RootAnchor).Nullable;
                    var valueType = ValueTypes.Contains(property.ClrType) || property.Values is not null;
                    var type = TablePresentation.ClrTypeText(property);
                    var cast = false;
                    if (optional && !type.EndsWith('?'))
                    {
                        type += "?";
                        cast = valueType;
                    }

                    var own = column.Name is { Length: > 0 } given && IsName(given) ? given : null;
                    if (column.Name is { Length: > 0 } invalid && own is null)
                    {
                        Note(TextFormat.Format(ClrModelText.QueryNameInvalid, invalid, code.Name + property.Name));
                    }

                    values.Add(new Value(node, property, CSharpCode.Identifier(Unique(own ?? code.Name + property.Name)), type, cast));
                }
            }

            return values;
        }

        /// <summary>The value's expression over the root: <c>a.Kunde!.Name</c>, <c>(int?)a.Bearbeiter!.Nr</c>.</summary>
        private string ValueBody(Value value, Func<QueryNode, (string Text, bool Nullable)?> anchor)
        {
            var (target, nullable) = MemberOf(value.Node, anchor);
            var member = LinqFilter.Member(nullable ? target + "!" : target, value.Property);
            return value.Cast ? $"({value.Type}){member}" : member;
        }

        private string ValueField(Value value)
        {
            var body = ValueBody(value, RootAnchor);
            var head = Head("internal", $"Expression<Func<{_root}, {value.Type}>>", value.Name, body);
            return body.Contains(".Invoke(", StringComparison.Ordinal)
                ? $"{head}\r\n{Indent}Linq.Expr(({_root} {_rootParameter}) => {body}).Expand();"
                : $"{head} {_rootParameter} => {body};";
        }

        /// <summary>A value's field as the projection uses it: <c>KundeName</c>, with the context <c>KundeName(db)</c>.</summary>
        private string FieldCall(Value value) =>
            value.Name + (ValueBody(value, RootAnchor).Contains(Context, StringComparison.Ordinal) ? $"({Context})" : "");

        /// <summary>A value in the projection: a root column directly, else its field through <c>Invoke</c>, without LinqKit its path.</summary>
        private string InProjection(Value value) =>
            value.Node.IsRoot ? ValueBody(value, RootAnchor)
            : _options.LinqKit ? $"{FieldCall(value)}.Invoke({_rootParameter})"
            : ValueBody(value, RootAnchor);

        private string Projection(IReadOnlyList<Value> values)
        {
            var init = $"new {_options.DtoName}\r\n{{\r\n{string.Join("\r\n", values.Select(v => $"{Indent}{v.Name} = {InProjection(v)},"))}\r\n}}";
            var head = Head("public", $"Expression<Func<{_root}, {_options.DtoName}>>", _options.ProjectionName, init);
            return _options.LinqKit && values.Any(v => !v.Node.IsRoot)
                ? $"{head}\r\n{Indent}Linq.Expr(({_root} {_rootParameter}) => {Indented(init, 1).TrimStart()}).Expand();"
                : $"{head} {_rootParameter} => {Indented(init, 1).TrimStart()};";
        }

        /// <summary>The project's own mapping: the template's head, a line per value, its foot – text filled in, nothing more.</summary>
        private string Mapping(QueryLineTemplate template, IReadOnlyList<Value> values)
        {
            // In one pass: a condition's value inside the expression may look like a placeholder (deep review 3.84.0 code-write, GG4).
            string Fill(string text, Value? value) => TemplatePlaceholder().Replace(text, match => match.Value switch
            {
                "{Entity}" => _root,
                "{Dto}" => _options.DtoName,
                "{Property}" => value?.Name ?? "",
                _ => value is null ? "" : value.Node.IsRoot || !_options.LinqKit ? $"{_rootParameter} => {ValueBody(value, RootAnchor)}" : FieldCall(value),
            });

            var lines = new List<string> { Fill(template.Head, null) };
            lines.AddRange(values.Select(v => Indent + Fill(template.Line, v)));
            lines.Add(Fill(template.Foot, null));
            return string.Join("\r\n", lines.Where(l => l.Trim().Length > 0));
        }

        private string Dto(IReadOnlyList<Value> values)
        {
            var accessor = _options.DtoAsRecord ? "init" : "set";
            var properties = values.Select(v =>
            {
                var initializer = v.Type == "string" ? " = \"\";" : !v.Type.EndsWith('?') && !ValueTypes.Contains(v.Type) && v.Property.Values is null ? " = null!;" : "";
                return $"{Indent}public {v.Type} {v.Name} {{ get; {accessor}; }}{initializer}";
            });
            return $"public sealed {(_options.DtoAsRecord ? "record" : "class")} {_options.DtoName}\r\n{{\r\n{string.Join("\r\n\r\n", properties)}\r\n}}";
        }

        // --- Conditions ---------------------------------------------------------------------------------------------------

        private LinqTerms Conditions(QueryNode node, Func<QueryNode, (string Text, bool Nullable)?> anchor, bool parameters)
        {
            var code = _nodes[node];
            var filters = node.State.Filters;
            var written = _written.ToList(); // the member marks its steps through the context – written only with a condition
            var (target, nullable) = MemberOf(node, anchor);
            IReadOnlyList<string?>? names = null;
            if (parameters)
            {
                names = [.. filters.Select(f => f.Parameter is { } p && IsName(p) ? p : null)];
                foreach (var invalid in filters.Select(f => f.Parameter).Where(p => p is not null && !IsName(p)))
                {
                    Note(TextFormat.Format(ClrModelText.QueryParameterNameInvalid, QueryDesign.Label(node), invalid));
                }
            }
            else if (filters.Any(f => f.Parameter is not null))
            {
                Note(TextFormat.Format(ClrModelText.QueryParameterInChild, QueryDesign.Label(node)));
            }

            var terms = LinqFilter.Terms(code.Presentation!, [.. filters.Select(f => f.Condition)],
                property => LinqFilter.Member(nullable ? target + "!" : target, property), nullable ? target : null, names, parameters ? Unique : null);
            foreach (var skipped in terms.Skipped)
            {
                Note(TextFormat.Format(QueryText.DesignNodeProblem, QueryDesign.Label(node), TextFormat.Format(ClrModelText.FilterSkipped, skipped)));
            }

            foreach (var note in terms.Notes)
            {
                Note(TextFormat.Format(QueryText.DesignNodeProblem, QueryDesign.Label(node), note));
            }

            if (terms.Conditions.Count == 0)
            {
                _written.Clear();
                _written.UnionWith(written);
            }

            return terms;
        }

        /// <summary>The conditions of the root and its parents as the predicate – a method when some are parameters.</summary>
        private (string? Code, IReadOnlyList<LinqParameter> Parameters) Predicate()
        {
            var conditions = new List<string>();
            var parameters = new List<LinqParameter>();
            foreach (var node in _design.Nodes.Where(n => _nodes[n].Available && ZoneOf(n).IsRoot))
            {
                var terms = Conditions(node, RootAnchor, parameters: true);
                conditions.AddRange(terms.Conditions);
                parameters.AddRange(terms.Parameters);
            }

            if (conditions.Count == 0)
            {
                return (null, parameters);
            }

            var body = string.Join($"\r\n{Indent}&& ", conditions);
            var head = Head("public", $"Expression<Func<{_root}, bool>>", _options.PredicateName, body,
                [.. parameters.Select(p => $"{p.Type} {CSharpCode.Identifier(p.Name)}")]);
            return ($"{head} {_rootParameter} =>\r\n{Indent}{body};", parameters);
        }

        // --- Usage --------------------------------------------------------------------------------------------------------

        private string Source() => LinqFilter.Source(_nodes[_design.Nodes[0]].Entity!.Entity, Context);

        /// <summary>A member as the usage calls it: with its arguments, the context first if it takes it, or bare as a field.</summary>
        private static string Call(string member, bool context, IEnumerable<string> arguments)
        {
            var all = (context ? [Context] : new List<string>()).Concat(arguments).ToList();
            return all.Count == 0 ? member : $"{member}({string.Join(", ", all)})";
        }

        /// <summary>The filter where there is one – not where every condition was left out (review: CS0117).</summary>
        private string Where(IReadOnlyList<LinqParameter> parameters) =>
            !_filtered ? ""
            : $"\r\n{Indent}.Where({Call($"{_options.ClassName}.{_options.PredicateName}", _predicateNeedsContext, parameters.Select(p => CSharpCode.Identifier(p.Name)))})";

        private string Usage(IReadOnlyList<LinqParameter> parameters, bool projectionNeedsContext) =>
            $"{Source()}{Where(parameters)}\r\n{Indent}.Select({Call($"{_options.ClassName}.{_options.ProjectionName}", projectionNeedsContext, [])})";

        /// <summary>
        /// Every chosen child through <c>SelectMany(… .Take(1).DefaultIfEmpty())</c>: one join per child that all its values
        /// read from (measured 2026-11-02; the expressions per value put a subquery per value into the SQL).
        /// </summary>
        private string SingleRead(IReadOnlyList<Value> values, IReadOnlyList<LinqParameter> parameters)
        {
            var children = _design.Nodes.Where(n => n.IsChosenChild && _nodes[n].Available && UsedByValues(n, values)).ToList();
            var ranges = new List<(QueryNode Node, string Name)> { (_design.Nodes[0], _rootParameter) };
            var text = new StringBuilder(Source()).Append(Where(parameters));
            List<string> taken = [_rootParameter, _range, .. _lambdas];
            foreach (var child in children)
            {
                var name = CSharpCode.LambdaName(_nodes[child].Navigation ?? CSharpCode.LastWord(EntityName(child)), taken);
                var current = ranges.ToList();
                string Range(string n) => current.Count == 1 ? n : $"{_range}.{n}";
                var path = ChildPath(child, n => current.FirstOrDefault(r => ReferenceEquals(r.Node, n)) is { Name: { } r } ? (Range(r), !ReferenceEquals(n, _design.Nodes[0])) : null, taken);
                path = path[..^".FirstOrDefault()".Length] + ".Take(1).DefaultIfEmpty()";
                taken.Add(name);
                var outer = current.Count == 1 ? current[0].Name : _range;
                var carried = current.Count == 1 ? current[0].Name : string.Join(", ", current.Select(r => $"{_range}.{r.Name}"));
                text.Append($"\r\n{Indent}.SelectMany({outer} => {path}, ({outer}, {name}) => new {{ {carried}, {name} }})");
                ranges.Add((child, name));
            }

            (string Text, bool Nullable)? Anchor(QueryNode node) =>
                ranges.FirstOrDefault(r => ReferenceEquals(r.Node, node)) is { Name: { } r } ? ($"{_range}.{r}", !node.IsRoot) : null;
            var init = string.Join("\r\n", values.Select(v => $"{Indent}{v.Name} = {ValueBody(v, Anchor)},"));
            return text.Append($"\r\n{Indent}.Select({_range} => new {_options.DtoName}\r\n{Indent}{{\r\n{Indented(init, 1)}\r\n{Indent}}})").ToString();
        }

        // --- Names --------------------------------------------------------------------------------------------------------

        private string Checked(string name, string fallback)
        {
            if (IsName(name))
            {
                return name;
            }

            _notes.Add(TextFormat.Format(ClrModelText.QueryNameInvalid, name, fallback));
            return fallback;
        }

        private string Unique(string name)
        {
            var unique = name;
            for (var n = 2; !_names.Add(unique); n++)
            {
                unique = name + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return unique;
        }

        private static bool IsNamespace(string name) => name.Split('.').All(IsName);

        private void Note(string text)
        {
            if (!_notes.Contains(text))
            {
                _notes.Add(text);
            }
        }

        private static string Indented(string text, int levels)
        {
            var indent = string.Concat(Enumerable.Repeat(Indent, levels));
            return indent + text.Replace("\r\n", "\r\n" + indent, StringComparison.Ordinal);
        }
    }
}
