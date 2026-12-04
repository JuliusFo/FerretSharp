using FerretSharp.Core.Schema;

namespace FerretSharp.Core.ClrModel;

/// <summary>Which section of the model report an entry comes from (<see cref="ModelReportIssues"/>).</summary>
public enum ModelIssueKind
{
    /// <summary>A table without entity that counts as missing (<see cref="ModelReport.MissingTables"/>).</summary>
    TableWithoutEntity,

    /// <summary>A column of a mapped table without property.</summary>
    ColumnWithoutProperty,

    /// <summary>An entity without table, a property without column, a name in another letter case.</summary>
    ModelWithoutMatch,

    /// <summary>A property whose column does not fit it.</summary>
    Mismatch,

    /// <summary>A relationship only the C# model has.</summary>
    ModelOnlyRelation,

    /// <summary>A declared foreign key the C# model has no relationship for.</summary>
    DbOnlyRelation,
}

/// <summary>An entry of the model report, flat: what changed since the last visit is the set of keys (WP-47).</summary>
/// <param name="Key">Stable across runs: section and what the entry is about, never its message.</param>
/// <param name="Subject">What it is about as shown: <c>KUNDEN.EMAIL</c>, <c>Kunde.Email</c>, a relationship.</param>
/// <param name="Detail">The report's message where it has one (mismatches, model without match); null otherwise.</param>
/// <param name="Table">The table to open for it; null if there is none in the schema.</param>
public sealed record ModelIssue(string Key, ModelIssueKind Kind, string Subject, string? Detail, TableRef? Table);

/// <summary>The entries of a <see cref="ModelReport"/> as <see cref="ModelIssue"/>s (WP-47), in the report's order.</summary>
public static class ModelReportIssues
{
    public static IReadOnlyList<ModelIssue> Of(ModelReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var issues = new List<ModelIssue>();
        foreach (var table in report.MissingTables)
        {
            issues.Add(new($"table|{table.Table.Ref}", ModelIssueKind.TableWithoutEntity, table.Table.DisplayName, null, table.Table.Ref));
        }

        foreach (var column in report.Columns)
        {
            var table = column.Entity.Table;
            issues.Add(new($"column|{table.Ref}|{column.Column.Name}", ModelIssueKind.ColumnWithoutProperty,
                $"{table.DisplayName}.{column.Column.Name}", null, table.Ref));
        }

        foreach (var issue in report.ModelWithoutMatch)
        {
            var subject = issue.Property is { } property ? $"{ShortName(issue.Entity)}.{property}" : ShortName(issue.Entity) ?? issue.Table?.Name ?? "";
            issues.Add(new($"model|{issue.Kind}|{issue.Entity}|{issue.Property}|{issue.Table}|{issue.Column}", ModelIssueKind.ModelWithoutMatch,
                subject, issue.Message, issue.Table));
        }

        foreach (var mismatch in report.Mismatches)
        {
            issues.Add(new($"mismatch|{mismatch.Kind}|{mismatch.Table.Ref}|{mismatch.Column.Name}|{mismatch.Entity.Name}.{mismatch.Property.Name}",
                ModelIssueKind.Mismatch, $"{ShortName(mismatch.Entity.Name)}.{mismatch.Property.Name}", mismatch.Message, mismatch.Table.Ref));
        }

        foreach (var relation in report.ModelOnly)
        {
            var fk = relation.Relation;
            issues.Add(new($"model-only|{SchemaCache.PairsOf(fk)}", ModelIssueKind.ModelOnlyRelation, Describe(fk), null, fk.From));
        }

        foreach (var relation in report.DbOnly)
        {
            var fk = relation.ForeignKey;
            issues.Add(new($"db-only|{fk.From}|{fk.Name}", ModelIssueKind.DbOnlyRelation, $"{fk.Name}: {Describe(fk)}", null, fk.From));
        }

        return issues;
    }

    /// <summary><c>AUFTRAG (KUNDE_ID) → KUNDEN (ID)</c>.</summary>
    private static string Describe(ForeignKeyInfo fk) =>
        $"{fk.From.Name} ({string.Join(", ", fk.FromColumns)}) → {fk.To.Name} ({string.Join(", ", fk.ToColumns)})";

    /// <summary>The class name of a CLR full name (<c>Shop.Model.Kunde</c> → <c>Kunde</c>).</summary>
    private static string? ShortName(string? clrName) => clrName is null ? null : clrName[(clrName.LastIndexOf('.') + 1)..];
}
