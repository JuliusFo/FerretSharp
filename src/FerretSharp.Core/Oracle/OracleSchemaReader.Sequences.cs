using FerretSharp.Core.Quality;
using FerretSharp.Core.Query;
using static FerretSharp.Core.Oracle.OracleReading;

namespace FerretSharp.Core.Oracle;

/// <summary>The sequences of a schema and what fills which key column (WP-43, ADR 0077).</summary>
public sealed partial class OracleSchemaReader
{
    private const string SequencesSql = """
        SELECT sequence_name, last_number, increment_by, cache_size, cycle_flag, scale_flag, min_value, max_value, order_flag
          FROM all_sequences
         WHERE sequence_owner = :owner
        """;

    // Only a column that is a key on its own: anywhere else a number handed out twice is no ORA-00001. DATA_DEFAULT is LONG
    // (DATA_DEFAULT_VC only since 23).
    private const string KeyColumnsSql = """
        SELECT c.table_name, cc.column_name, c.constraint_type, ic.sequence_name, ic.generation_type, tc.default_on_null, tc.data_default
          FROM all_constraints c
          JOIN all_cons_columns cc
            ON cc.owner = c.owner AND cc.constraint_name = c.constraint_name AND cc.table_name = c.table_name
          JOIN all_tab_cols tc
            ON tc.owner = c.owner AND tc.table_name = c.table_name AND tc.column_name = cc.column_name AND tc.data_type = 'NUMBER'
          LEFT JOIN all_tab_identity_cols ic
            ON ic.owner = c.owner AND ic.table_name = c.table_name AND ic.column_name = cc.column_name
         WHERE c.owner = :owner
           AND c.constraint_type IN ('P', 'U')
           AND c.status = 'ENABLED'
           AND c.table_name NOT LIKE 'BIN$%'
           AND cc.position = 1
           AND NOT EXISTS (SELECT 1 FROM all_cons_columns more
                            WHERE more.owner = c.owner AND more.constraint_name = c.constraint_name AND more.table_name = c.table_name AND more.position = 2)
        """;

    // COLUMN_USAGE 'NEW OUT' or 'NEW IN OUT': the trigger writes :new.column (measured, Oracle 23). An audit trigger that takes a number
    // for its own table only reads the key ('NEW IN'). Only VALID ones, as in TriggerColumnsSql.
    private const string TriggerSequencesSql = """
        SELECT DISTINCT t.table_name, t.trigger_name, tc.column_name, d.referenced_owner, d.referenced_name
          FROM all_triggers t
          JOIN all_trigger_cols tc
            ON tc.trigger_owner = t.owner AND tc.trigger_name = t.trigger_name AND tc.table_owner = t.table_owner AND tc.table_name = t.table_name
           AND tc.column_usage LIKE '%NEW%OUT%'
          JOIN all_dependencies d
            ON d.owner = t.owner AND d.name = t.trigger_name AND d.type = 'TRIGGER' AND d.referenced_type = 'SEQUENCE'
          JOIN all_objects o
            ON o.owner = t.owner AND o.object_name = t.trigger_name AND o.object_type = 'TRIGGER' AND o.status = 'VALID'
         WHERE t.table_owner = :owner
           AND t.owner = :owner
           AND t.base_object_type = 'TABLE'
           AND t.status = 'ENABLED'
           AND t.trigger_type LIKE 'BEFORE%'
           AND t.triggering_event LIKE '%INSERT%'
        """;

    public async Task<IReadOnlyList<SequenceInfo>> GetSequenceNumbersAsync(string owner, CancellationToken cancellationToken) =>
        await session.ReadListAsync(SequencesSql, [new QueryParameter("owner", owner)], reader =>
            new SequenceInfo(reader.GetString(0), reader.GetDecimal(1), reader.GetDecimal(2), reader.GetDecimal(3), reader.GetString(4) == "Y", Text(reader, 5) == "Y")
            {
                MinValue = reader.GetDecimal(6), MaxValue = reader.GetDecimal(7), IsOrdered = Text(reader, 8) == "Y",
            }, cancellationToken, many: true);

    public async Task<SequenceFacts> GetSequencesAsync(string owner, CancellationToken cancellationToken)
    {
        QueryParameter[] parameters = [new("owner", owner)];
        var sequences = await GetSequenceNumbersAsync(owner, cancellationToken);
        if (sequences.Count == 0)
        {
            return new([], [], []);
        }

        var keys = await session.ReadListAsync(KeyColumnsSql, parameters, reader =>
            new KeyColumn(reader.GetString(0), reader.GetString(1), reader.GetString(2) == "P", Text(reader, 3), Text(reader, 4) == "ALWAYS",
                Text(reader, 5) == "YES", Text(reader, 6)), cancellationToken, many: true);
        var triggers = await session.ReadListAsync(TriggerSequencesSql, parameters, reader =>
            new TriggerSequence(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)), cancellationToken, many: true);
        return new(sequences, keys, triggers);
    }
}
