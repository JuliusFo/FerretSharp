using System.Text.Json.Serialization;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>What a relation filter asks for (WP-80).</summary>
public enum RelationMatch
{
    /// <summary>At least one row at the end of the path meets the conditions.</summary>
    Has,

    /// <summary>
    /// No row at the end of the path does, whichever way the path takes – also where the path ends early: no row on the way,
    /// or a foreign key that is NULL (decision of the user).
    /// </summary>
    HasNone,
}

/// <summary>
/// One step of the path of a relation filter (WP-80): the table it leads to and the columns that match. The columns and not the
/// constraint's name are kept: the name differs from database to database, a preset or link goes to another one.
/// </summary>
/// <param name="Owner">The owner of <paramref name="Table"/>; null for the owner of the filtered table (its schema has another name elsewhere).</param>
/// <param name="ToChild">To the rows that reference the row (1:n); otherwise to the one it references.</param>
/// <param name="FromColumns">The columns of the table the step starts from.</param>
/// <param name="ToColumns">The columns of <paramref name="Table"/>, in matching order.</param>
public sealed record RelationFilterStep(string? Owner, string Table, bool ToChild, IReadOnlyList<string> FromColumns, IReadOnlyList<string> ToColumns)
{
    /// <summary>The step over <paramref name="relation"/>; <paramref name="root"/> is the filtered table.</summary>
    public static RelationFilterStep Of(ForeignKeyInfo relation, bool toChild, TableRef root)
    {
        ArgumentNullException.ThrowIfNull(relation);
        ArgumentNullException.ThrowIfNull(root);
        var to = toChild ? relation.From : relation.To;
        return new(to.Owner == root.Owner ? null : to.Owner, to.Name, toChild,
            toChild ? relation.ToColumns : relation.FromColumns, toChild ? relation.FromColumns : relation.ToColumns);
    }

    /// <summary>The table the step leads to, for a filter on <paramref name="root"/>.</summary>
    public TableRef TableFor(TableRef root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return new(Owner ?? root.Owner, Table);
    }

    public bool SameAs(RelationFilterStep other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Owner == other.Owner && Table == other.Table && ToChild == other.ToChild
               && FromColumns.SequenceEqual(other.FromColumns, StringComparer.Ordinal) && ToColumns.SequenceEqual(other.ToColumns, StringComparer.Ordinal);
    }
}

/// <summary>
/// A filter over a path of relationships (WP-80, ADR 0076): "has an order with STATUS = OPEN", "has no order". It is an entry of
/// the filter list (<see cref="FilterCondition.Relation"/>), so files, presets, links and linked tabs take it along like any row;
/// it is always combined by AND, never part of a group (decision of the user).
/// </summary>
/// <param name="Steps">The path from the filtered table, at least one step.</param>
/// <param name="Conditions">
/// Filter rows on the table at the end of the path, with groups (WP-50) but without relation filters of their own; empty for "has
/// any". Conditions on the tables in between come later (decision of the user); the link format has room for them.
/// </param>
public sealed record RelationFilter(RelationMatch Match, IReadOnlyList<RelationFilterStep> Steps, IReadOnlyList<FilterCondition> Conditions)
{
    /// <summary>More steps than this are no longer readable in the filter bar, and each is one more join.</summary>
    public const int MaxSteps = 5;

    /// <summary>The tables of the path in its order, without the filtered table <paramref name="root"/>.</summary>
    public IReadOnlyList<TableRef> TablesFor(TableRef root) => [.. Steps.Select(s => s.TableFor(root))];

    /// <summary>The conditions that filter: neither they nor their group are switched off.</summary>
    [JsonIgnore]
    public IEnumerable<FilterCondition> ActiveConditions => FilterGroups.Active(Conditions);

    public bool SamePath(RelationFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Steps.Count == other.Steps.Count && Steps.Zip(other.Steps).All(p => p.First.SameAs(p.Second));
    }

    public bool SameAs(RelationFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        // Group ids only tell the groups of one list apart.
        return Match == other.Match && SamePath(other)
               && FilterCondition.Same(FilterGroups.Normalize(Conditions), FilterGroups.Normalize(other.Conditions));
    }

    /// <summary>
    /// A relation filter from a file that may have been edited by hand, repaired like the rows around it
    /// (<see cref="FilterCondition.FromFile"/>); null if its path cannot be read – the row then says it has no column.
    /// </summary>
    internal static RelationFilter? FromFile(RelationFilter filter)
    {
        var steps = (filter.Steps ?? []).OfType<RelationFilterStep>().ToList();
        if (steps.Count is 0 or > MaxSteps || steps.Count != filter.Steps!.Count || !Enum.IsDefined(filter.Match) || steps.Any(s => !Readable(s)))
        {
            return null;
        }

        return filter with { Steps = steps, Conditions = FilterCondition.FromFile((filter.Conditions ?? []).OfType<FilterCondition>().Where(c => c.Relation is null)) };
    }

    private static bool Readable(RelationFilterStep step) =>
        !string.IsNullOrEmpty(step.Table) && step.FromColumns is { Count: > 0 } from && step.ToColumns is { } to && from.Count == to.Count
        && from.Concat(to).All(c => !string.IsNullOrEmpty(c));
}

/// <summary>
/// What a relation filter needs beyond the filtered table: the structure of the tables on its path (types to bind the values
/// by), and – to check a filter from outside – the relationships the schema knows.
/// </summary>
/// <param name="DetailsOf">The structure of a table on a path; null while it is not loaded.</param>
public sealed record RelatedTables(Func<TableRef, TableDetails?> DetailsOf)
{
    /// <summary>Knows no table: a relation filter is refused, never left out.</summary>
    public static readonly RelatedTables None = new(_ => null);
}

/// <summary>The relationships a step of a relation filter can take from a table (WP-80): only those the schema knows (decision of the user).</summary>
/// <param name="ParentsOf">The relationships in which a table references others, an audit table's too (<see cref="SchemaCache.LinksOf"/>).</param>
/// <param name="ChildrenOf">The relationships in which others reference a table.</param>
public sealed record RelationLookup(Func<TableRef, IEnumerable<ForeignKeyInfo>> ParentsOf, Func<TableRef, IEnumerable<ForeignKeyInfo>> ChildrenOf)
{
    public static RelationLookup Of(SchemaCache schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return new(schema.LinksOf, schema.IncomingOf);
    }

    /// <summary>The relationship <paramref name="step"/> takes from <paramref name="from"/>, whatever its source or name; null if the schema knows none.</summary>
    public ForeignKeyInfo? Find(TableRef from, RelationFilterStep step, TableRef root)
    {
        ArgumentNullException.ThrowIfNull(step);
        var table = step.TableFor(root);
        return (step.ToChild ? ChildrenOf(from) : ParentsOf(from))
            .Where(r => (step.ToChild ? r.From : r.To) == table && SamePairs(r, step))
            .OrderByDescending(r => r.Enforced)
            .FirstOrDefault();
    }

    /// <summary>The first step the schema has no relationship for; null if it knows the whole path.</summary>
    public RelationFilterStep? Unknown(RelationFilter filter, TableRef root)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var from = root;
        foreach (var step in filter.Steps)
        {
            if (Find(from, step, root) is null)
            {
                return step;
            }

            from = step.TableFor(root);
        }

        return null;
    }

    /// <summary>
    /// The steps offered from <paramref name="from"/>: the tables it references first, then those that reference it; the inferred
    /// ones (WP-87) at the end of both (decision of the user). Two relationships over the same columns are one step.
    /// </summary>
    public IReadOnlyList<RelationStepChoice> StepsFrom(TableRef from, TableRef root)
    {
        var choices = ParentsOf(from).Select(r => new RelationStepChoice(RelationFilterStep.Of(r, toChild: false, root), r))
            .Concat(ChildrenOf(from).Select(r => new RelationStepChoice(RelationFilterStep.Of(r, toChild: true, root), r)))
            .OrderBy(c => c.Relation.IsInferred)
            .ThenBy(c => c.Step.ToChild)
            .ThenBy(c => c.Step.Table, StringComparer.Ordinal)
            .ThenBy(c => string.Join(',', c.Step.ToChild ? c.Step.ToColumns : c.Step.FromColumns), StringComparer.Ordinal);
        var distinct = new List<RelationStepChoice>();
        foreach (var choice in choices)
        {
            if (!distinct.Any(d => d.Step.SameAs(choice.Step)))
            {
                distinct.Add(choice);
            }
        }

        return distinct;
    }

    /// <summary>The same column pairs; their order is the constraint's and may differ between databases.</summary>
    private static bool SamePairs(ForeignKeyInfo relation, RelationFilterStep step)
    {
        var (from, to) = step.ToChild ? (relation.ToColumns, relation.FromColumns) : (relation.FromColumns, relation.ToColumns);
        return from.Count == step.FromColumns.Count && from.Zip(to).ToHashSet().SetEquals(step.FromColumns.Zip(step.ToColumns));
    }
}

/// <summary>A step to choose for a relation filter, with the relationship it takes (its source, for the mark of an inferred one).</summary>
public sealed record RelationStepChoice(RelationFilterStep Step, ForeignKeyInfo Relation);

/// <summary>What is wrong with a relation filter: with its path, or with rows of its conditions (by their index).</summary>
public sealed record RelationFilterProblem(string? Path, IReadOnlyDictionary<int, string> Conditions)
{
    /// <summary>The first problem as one text, for where the filter shows as one row.</summary>
    public string Text => Path ?? Conditions.OrderBy(p => p.Key).First().Value;
}
