using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Audit;

/// <summary>Reads what the schema has of a table's audit objects, by the names the template gives them (WP-26).</summary>
public static class AuditLoader
{
    /// <summary>
    /// The audit table (only a table counts – a view of that name is a name taken), its comment and the trigger with its
    /// state and columns, all fresh from the dictionary, not from the cached lists: a trigger turns invalid without the list
    /// noticing (a dropped column, ADR 0021), and a colleague may have added the column the plan wants to add (ORA-01430 after
    /// the table itself had changed; review 3.83.0 schema-compare-audit, A35).
    /// </summary>
    public static async Task<AuditState> LoadAsync(SchemaCache schema, AuditNames names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(names);
        TableDetails? audit = null;
        string? comment = null;
        if (schema.Find(names.AuditTable) is { Kind: TableKind.Table, Synonym: null } table)
        {
            audit = await schema.RereadDetailsAsync(table, cancellationToken);
            comment = (await schema.GetObjectInfoAsync(table, cancellationToken)).Comment;
        }

        AuditTriggerState? trigger = null;
        var unit = schema.FindPlSql(new PlSqlRef(names.AuditTable.Owner, names.Trigger, PlSqlKind.Trigger));
        if (unit is not null || audit is not null)
        {
            // Not in the list: made since the schema was read, or hidden – ALL_OBJECTS hides a trigger from a user with SELECT grants
            // alone, ALL_TRIGGERS does not (measured, A30). Hidden it is only without a status (code review of R19, 10).
            unit ??= new PlSqlObjectSummary(names.AuditTable.Owner, names.Trigger, PlSqlKind.Trigger, "", null);
            var info = await schema.GetPlSqlInfoAsync(unit, cancellationToken);
            if (info is { Status: "N/A", Trigger: { } seen })
            {
                trigger = new AuditTriggerState(seen.Table, Valid: true, seen.Enabled, []) { StateHidden = true };
            }
            else if (info.Status != "N/A")
            {
                var columns = await schema.GetTriggerColumnsAsync(unit.Owner, unit.Name, cancellationToken);
                trigger = new AuditTriggerState(info.Trigger?.Table, info.Status == "VALID", info.Trigger?.Enabled ?? false, columns);
            }
        }

        return new AuditState(audit, trigger, comment);
    }
}
