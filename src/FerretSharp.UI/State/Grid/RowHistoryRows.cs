using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>Which rows have a history to show (WP-124) and what the dialog shows of it.</summary>
public static class RowHistoryRows
{
    /// <summary>Why the row with <paramref name="key"/> has no history to show; null if it can have one.</summary>
    public static string? Unavailable(TableDetails table, RowKey? key) =>
        table.Table.Kind == TableKind.View ? GridText.RowHistory_NoViews
        : !RowHistory.Offered(table) ? GridText.RowHistory_NoKey
        : key is not RowKey.PrimaryKey ? GridText.RowHistory_NewRow
        : null;

    /// <summary>The same for the focused row of a table tab (the command palette).</summary>
    public static string? Unavailable(TableTab tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        return tab.Mode != TabMode.Data ? ShellText.Palette_NotInThisTab
            : tab.Focus.Row is FocusedTableRow { Table: var table, Row: var row } ? Unavailable(table, row.Loaded?.Key)
            : GridText.RowHistory_NoRow;
    }

    /// <summary>
    /// The columns in <paramref name="order"/>, the grid's. With <paramref name="onlyChanged"/> those that changed in a version shown – all of them if none
    /// did: a row only inserted or deleted has values to show, too.
    /// </summary>
    public static IReadOnlyList<int> Columns(RowHistory history, IReadOnlyList<int> order, bool onlyChanged)
    {
        ArgumentNullException.ThrowIfNull(history);
        var changed = history.Entries.SelectMany(e => e.Changed).ToHashSet();
        return onlyChanged && changed.Count > 0 ? [.. order.Where(changed.Contains)] : order;
    }

    /// <summary>Whether "only changed columns" makes a difference.</summary>
    public static bool CanNarrow(RowHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var changed = history.Entries.SelectMany(e => e.Changed).Distinct().Count();
        return changed > 0 && changed < history.Table.Columns.Count;
    }

    /// <summary>The key for the title ("KUNDE_ID 7"); the row itself may have no version at all.</summary>
    public static string KeyText(TableDetails table, RowKey.PrimaryKey key) => string.Join(" · ",
        table.PrimaryKey.Select((name, i) => $"{name} {(table.IndexOf(name) is >= 0 and var c ? CellFormatter.Format(table.Columns[c], key.Values[i]) : null) ?? "NULL"}"));

    /// <summary>Columns of which only whether they hold a value is known (LONG, XMLTYPE, object types): a change of their value does not show.</summary>
    public static IReadOnlyList<string> NotCompared(TableDetails table) => NamesOf(table, p => p == Projection.NullMarker);

    /// <summary>LOB columns: compared as the grid shows them, a CLOB by its beginning and its length, a BLOB by its length.</summary>
    public static IReadOnlyList<string> PartlyCompared(TableDetails table) => NamesOf(table, p => p is Projection.ClobPreview or Projection.BlobLength);

    private static IReadOnlyList<string> NamesOf(TableDetails table, Func<Projection, bool> read)
    {
        ArgumentNullException.ThrowIfNull(table);
        return [.. table.Columns.Where(c => read(QueryBuilder.ProjectionOf(c))).Select(c => c.Name)];
    }

    /// <summary>Since when the history reads, and why not longer.</summary>
    public static string Since(RowHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return TextFormat.Format(history.Start switch
        {
            RowHistoryStart.Ddl => GridText.RowHistory_SinceDdl,
            RowHistoryStart.Undo => GridText.RowHistory_SinceUndo,
            _ => GridText.RowHistory_Since,
        }, TimeText.Exact(history.From));
    }
}
