using System.Globalization;
using System.Text;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

// Relation filters (WP-80, ADR 0076): "has an order with …" as one EXISTS over the whole path, "has none" as its negation.
public static partial class QueryBuilder
{
    /// <summary>
    /// What is wrong with a relation filter on <paramref name="table"/>; null if a statement can take it. Every table of the path
    /// has to be loaded: a filter that cannot be checked is refused, never left out.
    /// </summary>
    public static RelationFilterProblem? RelationProblem(TableDetails table, RelationFilter relation, RelatedTables? related)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(relation);
        if (relation.Steps.Count is 0 or > RelationFilter.MaxSteps)
        {
            return OfPath(relation.Steps.Count == 0 ? QueryText.RelationPathMissing : TextFormat.Format(QueryText.RelationTooManySteps, RelationFilter.MaxSteps));
        }

        if (relation.Conditions.Any(c => c.Relation is not null))
        {
            return OfPath(QueryText.RelationNested);
        }

        var from = table;
        foreach (var step in relation.Steps)
        {
            var target = step.TableFor(table.Table.Ref);
            if (related?.DetailsOf(target) is not { } details)
            {
                return OfPath(TextFormat.Format(QueryText.RelationTableNotLoaded, target.Name));
            }

            if (Missing(from, step.FromColumns) is { } left)
            {
                return OfPath(TextFormat.Format(QueryText.RelationColumnMissing, from.Table.Name, left));
            }

            if (Missing(details, step.ToColumns) is { } right)
            {
                return OfPath(TextFormat.Format(QueryText.RelationColumnMissing, target.Name, right));
            }

            from = details;
        }

        return Validate(from, relation.Conditions) is { Count: > 0 } errors ? new RelationFilterProblem(null, errors) : null;

        static RelationFilterProblem OfPath(string text) => new(text, new Dictionary<int, string>());

        static string? Missing(TableDetails details, IReadOnlyList<string> columns) => columns.FirstOrDefault(c => details.IndexOf(c) < 0);
    }

    private sealed partial class Builder
    {
        /// <summary>A line of the subquery, indented below the condition it stands in: the user reads this SQL.</summary>
        private const string Line = "\n          ";

        /// <summary>
        /// <c>EXISTS (SELECT 1 FROM "ORDERS" r1 JOIN "ITEMS" r2 ON … WHERE r1."CUSTOMER_ID" = t."ID" AND …)</c>. One subquery with
        /// joins instead of one per step: "has none" negates the whole path that way (decision of the user). EXISTS is never
        /// unknown, so a NULL on the way needs no care: it is no match.
        /// </summary>
        private string RelationCondition(RelationFilter relation, RelatedTables related, string asOf)
        {
            var root = table.Table.Ref;
            var sql = new StringBuilder(relation.Match == RelationMatch.HasNone ? "NOT EXISTS (" : "EXISTS (").Append(Line).Append("SELECT 1").Append(Line).Append("  FROM ");
            var plain = alias is null || plainNames;
            // The statement's own table: in a condition shown to the user (no alias) it is the alias every statement of the grid gives it.
            var from = alias ?? Alias;
            var where = "";
            for (var i = 0; i < relation.Steps.Count; i++)
            {
                var step = relation.Steps[i];
                var target = step.TableFor(root);
                var to = "r" + (i + 1).ToString(CultureInfo.InvariantCulture);
                var match = string.Join(" AND ", step.ToColumns.Zip(step.FromColumns).Select(p => $"{to}.{Named(p.First)} = {from}.{Named(p.Second)}"));
                sql.Append(i == 0 ? "" : Line + "  JOIN ")
                    .Append(plain ? OracleIdentifier.QualifyIfNeeded(target.Owner, target.Name) : OracleIdentifier.Qualify(target.Owner, target.Name))
                    .Append(asOf).Append(' ').Append(to);
                if (i == 0)
                {
                    where = match;
                }
                else
                {
                    sql.Append(" ON ").Append(match);
                }

                from = to;
            }

            var end = related.DetailsOf(relation.Steps[^1].TableFor(root))!; // checked by RelationProblem
            var conditions = new Builder(end, from, Parameters, literals, plain).Conditions(relation.Conditions);
            return sql.Append(Line).Append(" WHERE ").AppendJoin(Line + "   AND ", conditions.Prepend(where)).Append(')').ToString();
        }
    }
}
