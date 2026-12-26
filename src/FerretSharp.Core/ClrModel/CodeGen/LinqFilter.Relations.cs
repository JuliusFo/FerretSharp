using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>What the C# of a relation filter (WP-80) needs beyond the filtered table's own presentation.</summary>
/// <param name="Lookup">The relationships of the schema: whether a constraint guarantees that a parent is there.</param>
public sealed record LinqRelations(ClrModelMapping Mapping, RelatedTables Tables, RelationLookup Lookup);

// Relation filters as LINQ (WP-80): Any over a collection, member access over a reference. It finds the rows the grid's EXISTS
// finds, or it stays out as a comment. Not seen here: a global query filter of the model (HasQueryFilter), which EF adds to every
// entity – the model's export does not know it (ADR 0076).
public static partial class LinqFilter
{
    /// <param name="Collection">A step to children: a set to ask with <c>Any</c>. Otherwise one row or none.</param>
    /// <param name="Required">EF takes the reference for always there and joins INNER.</param>
    /// <param name="Guaranteed">It is always there: the columns are NOT NULL and the constraint is enabled and validated.</param>
    private sealed record NavigationStep(string Name, bool Collection, bool Required, bool Guaranteed, EntityMapping To, TableDetails Details);

    private static CSharpValue RelationCode(TablePresentation root, RelationFilter relation, LinqRelations? relations)
    {
        if (relations is null || root.Entity is null)
        {
            return CSharpValue.Fails(ClrModelText.RelationNotTranslated);
        }

        var steps = new List<NavigationStep>();
        var (entity, details) = (root.Entity, root.Details);
        foreach (var step in relation.Steps)
        {
            var table = step.TableFor(root.Details.Table.Ref);
            if (relations.Tables.DetailsOf(table) is not { } target)
            {
                return CSharpValue.Fails(ClrModelText.RelationNotTranslated);
            }

            if (NavigationOf(entity, details, step, target, relations, root.Details.Table.Ref) is not { } navigation)
            {
                // The query starts at the class that stands for the table: what only a derived one has is out of its reach.
                foreach (var type in relations.Mapping.EntitiesOf(details.Table.Ref).Where(e => e.Entity is { IsOwned: false, BaseType: not null }))
                {
                    if (NavigationOf(type, details, step, target, relations, root.Details.Table.Ref) is { } theirs)
                    {
                        return CSharpValue.Fails(TextFormat.Format(ClrModelText.RelationOfDerivedType,
                            theirs.Name, ClrModelMapping.ShortName(type.Entity.ClrType), ClrModelMapping.ShortName(entity.Entity.ClrType)));
                    }
                }

                // EF reads only the rows of a derived type (its discriminator), the grid every row of the table (code review WP-80, 8).
                return CSharpValue.Fails(relations.Mapping.EntitiesOf(table).FirstOrDefault(e => !e.Entity.IsOwned) is { Entity.BaseType: not null } derived
                    ? TextFormat.Format(ClrModelText.RelationDerivedEntity, ClrModelMapping.ShortName(derived.Entity.ClrType), table.Name)
                    : TextFormat.Format(ClrModelText.RelationNoNavigation, details.Table.Name, table.Name));
            }

            steps.Add(navigation);
            (entity, details) = (navigation.To, target);
        }

        var none = relation.Match == RelationMatch.HasNone;
        var writer = new RelationWriter(relation, steps, relations.Mapping);
        var match = writer.Match(Parameter, 0, none);
        var result = match.Problem is not null || !none ? match
            : steps.Any(s => s.Collection) ? new CSharpValue($"!{match.Code}") // one call: x.Auftraege.Any(…)
            : relation.ActiveConditions.Any() ? new CSharpValue($"!({match.Code})")
            : new CSharpValue($"{match.Code![..^NotNull.Length]} == null");
        return result.Code is not null && writer.Notes.Count > 0 ? result with { Note = string.Join(" ", writer.Notes) } : result;
    }

    private const string NotNull = " != null";

    /// <summary>The navigation of a step from <paramref name="from"/>, on any entity of the table it leads to; null if the model has none.</summary>
    private static NavigationStep? NavigationOf(
        EntityMapping from, TableDetails details, RelationFilterStep step, TableDetails target, LinqRelations relations, TableRef root)
    {
        var pairs = step.FromColumns.Zip(step.ToColumns).ToHashSet();
        foreach (var to in relations.Mapping.EntitiesOf(target.Table.Ref).Where(e => e.Entity is { IsOwned: false, BaseType: null }))
        {
            var (dependent, principal) = step.ToChild ? (to, from) : (from, to);
            foreach (var key in dependent.Entity.ForeignKeys.Where(k => k.PrincipalEntity == principal.Entity.Name))
            {
                var columns = key.Properties.Select(p => ColumnOf(dependent, p)).Zip(key.PrincipalProperties.Select(p => ColumnOf(principal, p)));
                if (!pairs.SetEquals(columns.Select(c => step.ToChild ? (c.Second!, c.First!) : (c.First!, c.Second!)))
                    || (step.ToChild ? key.InverseNavigation : key.Navigation) is not { } name)
                {
                    continue;
                }

                var required = !step.ToChild && key.Properties.All(p => dependent.Entity.Properties.FirstOrDefault(e => e.Name == p) is { Nullable: false });
                var guaranteed = required && step.FromColumns.All(c => details.Columns.Any(own => own.Name == c && !own.Nullable))
                                 && relations.Lookup.Find(details.Table.Ref, step, root) is { Enforced: true };
                return new NavigationStep(name, step.ToChild && !key.IsUnique, required, guaranteed, to, target);
            }
        }

        return null;
    }

    private static string? ColumnOf(EntityMapping entity, string property) => entity.Properties.FirstOrDefault(p => p.Value.Name == property).Key;

    private sealed class RelationWriter(RelationFilter relation, IReadOnlyList<NavigationStep> steps, ClrModelMapping mapping)
    {
        private readonly HashSet<string> _lambdas = [Parameter];

        /// <summary>Which rows the conditions at the end of the path do not find (<see cref="LinqTerms.Notes"/>).</summary>
        public IReadOnlyList<string> Notes { get; private set; } = [];

        /// <summary>
        /// Whether the path goes on from <paramref name="target"/> to a row that meets the conditions; an empty code if every row does
        /// (the end of the path without conditions, right behind an <c>Any</c>).
        /// </summary>
        /// <param name="negated">The caller negates it: a comparison with NULL must be false, not unknown (EF does not add that).</param>
        public CSharpValue Match(string target, int at, bool negated)
        {
            var (access, asked) = (target, target); // asked: behind the question whether it is there, which spares the "!"
            var (reference, optional) = (false, false);
            for (; at < steps.Count && !steps[at].Collection; at++)
            {
                var step = steps[at];
                if (negated && step is { Required: true, Guaranteed: false })
                {
                    // INNER JOIN: a row without its parent – no constraint forbids it – would be missing, the grid shows it.
                    return CSharpValue.Fails(TextFormat.Format(ClrModelText.RelationMayLoseRows, step.Name));
                }

                access = $"{(optional ? access + "!" : access)}.{CSharpCode.Identifier(step.Name)}";
                asked = $"{asked}.{CSharpCode.Identifier(step.Name)}";
                (reference, optional) = (true, optional || !step.Required);
            }

            if (at < steps.Count)
            {
                var name = LambdaOf(steps[at]);
                var inner = Match(name, at + 1, negated: false);
                return inner.Problem is not null ? inner
                    : new CSharpValue($"{(optional ? access + "!" : access)}.{CSharpCode.Identifier(steps[at].Name)}.Any({(inner.Code!.Length == 0 ? "" : $"{name} => {inner.Code}")})");
            }

            var end = steps[^1];
            var presentation = TablePresentation.Of(end.Details, mapping, end.To, Settings.ClrNameDisplay.Front);
            var terms = Terms(presentation, relation.Conditions, property => Member(asked, property), optionalGuard: null, parameters: null, negated: negated, joinedLeft: optional,
                noneOf: relation.Match == RelationMatch.HasNone && steps.Any(s => s.Collection));
            Notes = terms.Notes;
            if (terms.Skipped.Count > 0)
            {
                return CSharpValue.Fails(string.Join("; ", terms.Skipped));
            }

            // A reference that may be missing is asked for itself: "≠" and "is NULL" hold for a missing row in C#, there is none in the grid.
            var conditions = reference && (optional || terms.Conditions.Count == 0) ? terms.Conditions.Prepend(access + NotNull) : terms.Conditions;
            return new CSharpValue(string.Join(" && ", conditions));
        }

        /// <summary>Named after the entity's last word (<c>p</c> for AuftragPosition), numbered if a lambda around it has the name already.</summary>
        private string LambdaOf(NavigationStep step)
        {
            var name = CSharpCode.LambdaName(CSharpCode.LastWord(ClrModelMapping.ShortName(step.To.Entity.ClrType)), _lambdas);
            _lambdas.Add(name);
            return name;
        }
    }
}
