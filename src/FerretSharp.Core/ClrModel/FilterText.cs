using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>
/// A filter row as text, <c>KUNDENART = Gewerbe</c> – the one way for the tab header, the preset tooltip, the links and the
/// notes of the LINQ export (review 3.40.0, A31 and B11: four copies, and only the tab header read enum and bool values as
/// members of the C# model).
/// </summary>
public static class FilterText
{
    /// <summary>Between the tables of a relation filter's path.</summary>
    public const string PathSeparator = " › ";

    /// <param name="presentation">The table's C# model; null shows the values as they are (what a link carries).</param>
    /// <param name="presentationOf">The C# model of the tables a relation filter leads to (WP-80); null as above.</param>
    /// <param name="keys">
    /// Names the foreign key's columns at each table of a relation filter's path: two relationships may lead to one table (invoice and
    /// delivery address), and the path alone reads alike (deep review 3.84.0 outside-input, OL11).
    /// </param>
    public static string Row(
        FilterCondition filter, TablePresentation? presentation = null, Func<TableRef, TablePresentation?>? presentationOf = null, bool keys = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Relation is { } relation)
        {
            return Relation(relation, presentation, presentationOf, keys);
        }

        return $"{filter.Column} {OperatorLabels.Label(filter.Op)} {string.Join("; ", filter.Values.Select(v => presentation?.FilterValueText(filter.Column, v) ?? v))}".TrimEnd();
    }

    /// <summary>The active filters of a list, one text each; a group (WP-50) as one: <c>(A | B)</c>, <c>¬(A | B)</c>.</summary>
    public static IEnumerable<string> Terms(
        IReadOnlyList<FilterCondition> filters, TablePresentation? presentation = null, Func<TableRef, TablePresentation?>? presentationOf = null)
    {
        foreach (var term in FilterGroups.Terms(filters))
        {
            var texts = term.Indexes.Select(i => Row(filters[i], presentation, presentationOf)).ToList();
            yield return term.Group switch
            {
                null => texts[0],
                { Kind: FilterGroupKind.None } => $"¬({string.Join(" | ", texts)})",
                _ when texts.Count == 1 => texts[0],
                _ => $"({string.Join(" | ", texts)})",
            };
        }
    }

    /// <summary><c>hat AUFTRAG › POSITION (MENGE &gt; 5, STATUS = OFFEN)</c></summary>
    private static string Relation(RelationFilter relation, TablePresentation? presentation, Func<TableRef, TablePresentation?>? presentationOf, bool keys)
    {
        var path = string.Join(PathSeparator, relation.Steps.Select(s =>
            (s.Owner is { } owner ? $"{owner}.{s.Table}" : s.Table) + (keys ? $" [{string.Join(", ", s.ToChild ? s.ToColumns : s.FromColumns)}]" : "")));
        var target = presentation is { } root && relation.Steps.Count > 0 ? presentationOf?.Invoke(relation.Steps[^1].TableFor(root.Details.Table.Ref)) : null;
        var conditions = string.Join(", ", Terms(relation.Conditions, target));
        return TextFormat.Format(relation.Match == RelationMatch.HasNone ? QueryText.RelationHasNone : QueryText.RelationHas,
            conditions.Length == 0 ? path : $"{path} ({conditions})");
    }
}
