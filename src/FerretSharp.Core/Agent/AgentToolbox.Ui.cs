using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Agent;

/// <summary>A change of propose_changes as the agent sends it: op by name, key and values by column (name or C# property).</summary>
public sealed record AgentChangeInput(string? Op, IReadOnlyList<AgentNamedValue>? Key, IReadOnlyList<AgentNamedValue>? Values);

/// <param name="Text">The value as text; null is NULL.</param>
public sealed record AgentNamedValue(string Column, string? Text);

/// <summary>What a tool that acts in the window did, for the agent.</summary>
public sealed record AgentDone(string Message);

/// <summary>
/// The tools that act in the window (WP-99 M3, ADR 0058): only on a connection that allows it in its dialog
/// (<see cref="ConnectionProfile.AgentUi"/>) – and through <see cref="IAgentUi"/> only. They check what the agent sends against
/// the schema here (Core, tested); the window decides what depends on its state (the workspace, its pending changes, how many
/// tabs agents opened). Nothing is run or written: a tab reads like one the user opens, SQL waits in the editor, proposed changes
/// become pending only if the user accepts them, and never on Prod.
/// </summary>
public sealed partial class AgentToolbox
{
    /// <summary>The most rows one proposal holds: the dialog lists each of them.</summary>
    public const int MaxProposedRows = 100;

    /// <summary>The longest reason a proposal gives.</summary>
    public const int MaxReason = 2000;

    /// <summary>
    /// The most text one proposal carries – keys, values and reason together (review of WP-99 M3: 100 rows of 200,000 characters
    /// each made a dialog the window could hardly draw). Proposal (not confirmed).
    /// </summary>
    public const int MaxProposalText = 200_000;

    /// <summary>How many tabs agents opened may be open at once (decision of the user, 2026-12-04: no dialog, but a limit).</summary>
    public const int MaxAgentTabs = 5;

    /// <summary>Opens a table or view with filters and sort order in a new tab of the connection's active workspace.</summary>
    public async Task<AgentDone> OpenTabAsync(
        string? connection, string? table, IReadOnlyList<AgentFilter> filters, IReadOnlyList<AgentSort> sorts, CancellationToken cancellationToken)
    {
        var (c, schema, bridge) = ResolveUi(connection);
        var summary = FindTable(c, schema, table);
        if (filters.Count > MaxFilters)
        {
            throw new AgentException($"At most {MaxFilters} filters.");
        }

        var full = await schema.GetDetailsAsync(summary, cancellationToken);
        var hiddenColumns = AgentHiddenColumns.Parse(c.Profile.AgentHiddenColumns);
        var visible = full.Columns.Where(col => !hiddenColumns.Hides(summary, col.Name)).ToList();
        var presentation = TablePresentation.Create(full, c.Mapping, ClrNameDisplay.Off);
        string ColumnName(string? text) => FindColumn(full, presentation, visible, summary, text);

        var conditions = filters.Select(f => Condition(f, ColumnName(f.Column), presentation, full)).ToList();
        var sortSpecs = sorts.Select(s => new SortSpec(ColumnName(s.Column), s.Descending)).ToList();
        if (sortSpecs.FirstOrDefault(s => !ColumnCategories.IsSortable(ColumnCategories.Of(full.Columns[full.IndexOf(s.Column)]))) is { } unsortable)
        {
            throw new AgentException($"{Name(summary.Ref)} cannot be sorted by \"{unsortable.Column}\" (LOB, LONG or object type).");
        }

        var errors = QueryBuilder.Validate(full, conditions);
        if (errors.Count > 0)
        {
            throw new AgentException($"Filter not usable: {string.Join(" ", errors.Values)}");
        }

        return new AgentDone(await bridge.OpenTableAsync(new AgentTableRequest(c.Profile.Id, summary.Ref, conditions, sortSpecs), cancellationToken));
    }

    /// <summary>Puts SQL into a new editor tab of the connection's active workspace; nothing runs – the user reads and runs it.</summary>
    public async Task<AgentDone> PutSqlInEditorAsync(string? connection, string? sql, CancellationToken cancellationToken)
    {
        var (c, _, bridge) = ResolveUi(connection);
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new AgentException("Give the SQL to put into the editor.");
        }

        return new AgentDone(await bridge.OpenSqlAsync(new AgentSqlRequest(c.Profile.Id, sql.Trim()), cancellationToken));
    }

    /// <summary>
    /// Changes of one table for the user to review: updates and deletes by the primary key, inserts with their values. Checked
    /// here against the table (columns the agent may see, writable, values the column takes); the window shows them in a dialog,
    /// and only what the user accepts becomes pending – never written, never on Prod.
    /// </summary>
    public async Task<AgentDone> ProposeChangesAsync(
        string? connection, string? table, IReadOnlyList<AgentChangeInput> changes, string? reason, CancellationToken cancellationToken)
    {
        var (c, schema, bridge) = ResolveUi(connection);
        if (c.Profile.Kind == ConnectionKind.Prod)
        {
            throw new AgentException("propose_changes is not available on Prod connections.");
        }

        var summary = FindTable(c, schema, table);
        if (changes.Count == 0)
        {
            throw new AgentException("Give at least one change.");
        }

        if (changes.Count > MaxProposedRows)
        {
            throw new AgentException($"At most {MaxProposedRows} changes in one proposal.");
        }

        if (reason is { Length: > MaxReason })
        {
            throw new AgentException($"The reason is longer than {MaxReason} characters.");
        }

        Unseen(reason, "The reason");

        var full = await schema.GetDetailsAsync(summary, cancellationToken);
        if (summary.Kind != TableKind.Table || QueryBuilder.RowKeyOf(full) != RowKeyKind.PrimaryKey)
        {
            throw new AgentException($"{Name(summary.Ref)} takes no proposed changes: only a table with a primary key does.");
        }

        var hiddenColumns = AgentHiddenColumns.Parse(c.Profile.AgentHiddenColumns);
        var visible = full.Columns.Where(col => !hiddenColumns.Hides(summary, col.Name)).ToList();
        if (full.PrimaryKey.Any(k => visible.All(v => v.Name != k)))
        {
            throw new AgentException($"{Name(summary.Ref)} takes no proposed changes on this connection: its key is hidden from agents.");
        }

        var presentation = TablePresentation.Create(full, c.Mapping, ClrNameDisplay.Off);
        var rows = new List<AgentProposedRow>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var size = reason?.Length ?? 0;
        foreach (var (change, index) in changes.Select((x, i) => (x, i + 1)))
        {
            var kind = change.Op?.Trim().ToLowerInvariant() switch
            {
                "update" => AgentChangeKind.Update,
                "insert" => AgentChangeKind.Insert,
                "delete" => AgentChangeKind.Delete,
                _ => throw new AgentException($"Change {index}: op must be update, insert or delete."),
            };
            var values = Values(change.Values ?? [], kind, index);
            IReadOnlyList<string>? key = null;
            if (kind == AgentChangeKind.Insert)
            {
                if (change.Key is { Count: > 0 })
                {
                    throw new AgentException($"Change {index}: an insert has no key; give the key columns among its values.");
                }
            }
            else
            {
                key = Key(change.Key ?? [], index);
                if (!keys.Add(string.Join('\u0001', key)))
                {
                    throw new AgentException($"Change {index}: the row is changed twice in this proposal; give one change per row.");
                }
            }

            rows.Add(new AgentProposedRow(kind, key, values));
            size += (key?.Sum(k => k.Length) ?? 0) + values.Sum(v => v.Text?.Length ?? 0);
            if (size > MaxProposalText)
            {
                throw new AgentException($"The proposal carries more than {MaxProposalText} characters; propose fewer or shorter changes.");
            }
        }

        return new AgentDone(await bridge.ProposeChangesAsync(
            new AgentProposal(c.Profile.Id, summary.Ref, full.PrimaryKey, rows, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()), cancellationToken));

        string ColumnName(string? text) => FindColumn(full, presentation, visible, summary, text);

        List<string> Key(IReadOnlyList<AgentNamedValue> given, int index)
        {
            var byColumn = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var value in given)
            {
                var column = ColumnName(value.Column);
                if (!full.PrimaryKey.Contains(column))
                {
                    throw new AgentException($"Change {index}: {column} is not a column of the primary key ({string.Join(", ", full.PrimaryKey)}).");
                }

                if (string.IsNullOrWhiteSpace(value.Text) || !byColumn.TryAdd(column, Typed(column, value.Text!, index)))
                {
                    throw new AgentException($"Change {index}: give each key column once, not null.");
                }
            }

            return full.PrimaryKey.Select(k => byColumn.TryGetValue(k, out var text)
                ? text
                : throw new AgentException($"Change {index}: the key needs {string.Join(", ", full.PrimaryKey)}.")).ToList();
        }

        List<AgentProposedValue> Values(IReadOnlyList<AgentNamedValue> given, AgentChangeKind kind, int index)
        {
            if (kind == AgentChangeKind.Delete)
            {
                return given.Count == 0 ? [] : throw new AgentException($"Change {index}: a delete takes the key only, no values.");
            }

            if (given.Count == 0)
            {
                throw new AgentException($"Change {index}: give the values to {(kind == AgentChangeKind.Insert ? "insert" : "set")}.");
            }

            var values = new List<AgentProposedValue>();
            foreach (var value in given)
            {
                var column = ColumnName(value.Column);
                var info = full.Columns[full.IndexOf(column)];
                if (values.Any(v => v.Column == column))
                {
                    throw new AgentException($"Change {index}: {column} is given twice.");
                }

                if (kind == AgentChangeKind.Update && full.PrimaryKey.Contains(column))
                {
                    throw new AgentException($"Change {index}: {column} is part of the key; a proposal does not change keys.");
                }

                if (OracleTypeMapper.NotEditableReason(full, info) is { } notEditable)
                {
                    throw new AgentException($"Change {index}: {column}: {notEditable}");
                }

                if (OracleTypeMapper.IsLob(info))
                {
                    throw new AgentException($"Change {index}: {column} is a LOB; a proposal does not set LOBs.");
                }

                // An empty text is NULL in Oracle (and in the grid): the dialog shows it as NULL, not as nothing (review of WP-99 M3).
                values.Add(new AgentProposedValue(column, string.IsNullOrEmpty(value.Text) ? null : Typed(column, value.Text, index)));
            }

            return values;
        }

        // The value as the grid takes it: an enum or bool member by its name turned into the value stored, then checked like a typed cell.
        string Typed(string column, string text, int index)
        {
            Unseen(text, $"Change {index}: {column}");
            var at = full.IndexOf(column);
            var typed = presentation.ValuesOf(at) is { } table
                ? table.Options.FirstOrDefault(o => Same(o.Name, text.Trim()) || o.Member is { } member && Same(member, text.Trim()))?.Value ?? text
                : text;
            var parsed = OracleTypeMapper.Parse(full.Columns[at], typed);
            return parsed.IsValid ? typed : throw new AgentException($"Change {index}: {column}: {parsed.Error}");
        }
    }

    /// <summary>
    /// Refuses characters the dialog would not show for what they are (review of WP-99 M3): control characters other than line
    /// breaks and tabs, and format characters – bidi overrides that turn the text around, zero-width ones that hide in it. The
    /// user decides from what they read; it must be what becomes pending.
    /// </summary>
    private static void Unseen(string? text, string what)
    {
        // By code point: tag characters (U+E0000…) hide whole texts and come as surrogate pairs (second review of WP-99 M3).
        var at = 0;
        while (text is not null && at < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(at), out var rune, out var used) != System.Buffers.OperationStatus.Done)
            {
                throw new AgentException($"{what} holds a broken character (a lone surrogate); a proposal shows the user only what they can read.");
            }

            if (rune.Value is not ('\n' or '\r' or '\t')
                && Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format)
            {
                throw new AgentException($"{what} holds the invisible character U+{rune.Value:X4}; a proposal shows the user only what they can read.");
            }

            at += used;
        }
    }

    /// <summary>A released connection the agent may act on in the window, with its schema and the window's side of the bridge.</summary>
    private (AgentConnection Connection, SchemaCache Schema, IAgentUi Ui) ResolveUi(string? connection)
    {
        var (c, schema) = Resolve(connection);
        if (!c.Profile.AgentUi)
        {
            throw new AgentException(
                $"The connection \"{c.Profile.Name}\" does not let agents act in the window: that needs \"Agents may act in the window\" in its dialog in FerretSharp.");
        }

        return ui is { } bridge ? (c, schema, bridge) : throw new AgentException("FerretSharp has no window to act in.");
    }
}
