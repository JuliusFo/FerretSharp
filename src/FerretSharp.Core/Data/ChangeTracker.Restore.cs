using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// A row of a data diff to set back to the start point (WP-78): a deleted row with its values then, a changed one with its
/// values then and now, an added one with its values now. Values whole – LOBs as text or bytes, not as preview.
/// </summary>
/// <param name="Then">The row at the start point (deleted, changed); null for an added row.</param>
/// <param name="Now">The row as the workspace reads it now (changed, added); null for a deleted row.</param>
public sealed record RestoreRow(DiffStatus Status, RowData? Then, RowData? Now);

/// <summary>What setting rows back to a start point did (WP-78): rows now pending, and those left as they are with why.</summary>
/// <param name="Restored">Rows with a pending change now: an INSERT, UPDATE or DELETE each.</param>
/// <param name="AlreadyChanged">Rows the tab has changes of already: left alone, the user's work comes first.</param>
/// <param name="NotRestorable">Rows a value of could not be written back (a LONG or XMLTYPE that was not NULL, a number too precise).</param>
public sealed record RestoreResult(int Restored, int AlreadyChanged, int NotRestorable)
{
    /// <summary>The rows that changed in the tab, to draw again: keys of existing rows, ids of new ones.</summary>
    public IReadOnlyList<RowChange> Changes { get; init; } = [];

    /// <summary>The new rows of the tab that bring back deleted ones (<see cref="RowChange.BringsBack"/>).</summary>
    public IReadOnlyList<RowChange> BroughtBack => [.. Changes.Where(c => c.BringsBack is not null)];
}

// Setting rows back to a start point (WP-78, ADR 0048): the data diff's rows become pending changes of the tab – a deleted row
// an INSERT, a changed one an UPDATE to its values then, an added one a DELETE. Written the usual way (flush, undo, commit):
// no new write path.
public sealed partial class ChangeTracker
{
    /// <summary>
    /// Why the rows of <paramref name="table"/> cannot be set back at all; null if they can. A deleted row of a table with
    /// <c>GENERATED ALWAYS AS IDENTITY</c> cannot get its old id back (ORA-32795), and a new one would break what refers to it.
    /// </summary>
    public static string? RestoreUnavailable(TableDetails table, bool deletedRows) =>
        table.Table.Kind != TableKind.Table ? OracleText.NotEditableView
        : QueryBuilder.RowKeyOf(table) == RowKeyKind.None ? OracleText.NotEditableNoRowKey
        : deletedRows && table.Columns.FirstOrDefault(c => c.IsIdentity && c.IdentityAlways) is { } identity
            ? TextFormat.Format(DataText.RestoreIdentityAlways, identity.Name)
            : null;

    /// <summary>
    /// Sets <paramref name="rows"/> back to their start point as pending changes, in one step of the edit history (Ctrl+Z takes
    /// them all back). Rows the tab has changes of are left alone. Columns that cannot be written are left out: virtual ones,
    /// identity columns generated always, LONG and object types (a row whose value there was not NULL is left alone).
    /// </summary>
    /// <exception cref="Connections.RefusedException">The table's rows cannot be set back (<see cref="RestoreUnavailable"/>).</exception>
    public RestoreResult Restore(IReadOnlyList<RestoreRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        Gate.ThrowIfHeld();
        if (RestoreUnavailable(Table, rows.Any(r => r.Status == DiffStatus.Deleted)) is { } why)
        {
            throw new Connections.RefusedException(why);
        }

        var before = new List<RowState>();
        var changes = new List<RowChange>();
        var (already, notRestorable) = (0, 0);
        foreach (var row in rows)
        {
            if ((row.Now is { } now && _rows.Find(now.Key) is not null) || (row.Status == DiffStatus.Deleted && row.Then is { } gone && NewRowHas(gone)))
            {
                already++;
                continue;
            }

            switch (row.Status)
            {
                case DiffStatus.Deleted when row.Then is { } then:
                    if (!Writable(then, all: true, compareTo: null, out var values))
                    {
                        notRestorable++;
                        continue;
                    }

                    var added = new RowChange(RowKey.None.Instance, null) { BringsBack = then.Key };
                    foreach (var (column, value) in values)
                    {
                        added.Set(column, value, equalsExpected: false);
                        if (value is null)
                        {
                            added.WriteNull(column); // NULL as it was, not the column's default (R11 A5)
                        }
                    }

                    _rows.AddNew(added);
                    before.Add(RowState.Untouched(added));
                    changes.Add(added);
                    break;

                case DiffStatus.Changed when row.Then is { } then && row.Now is { } current:
                    if (!Writable(then, all: false, compareTo: current, out var changed))
                    {
                        notRestorable++;
                        continue;
                    }

                    var change = new RowChange(current.Key, current.Values);
                    foreach (var (column, value) in changed)
                    {
                        change.Set(column, value, EqualsExpected(change, column, value));
                    }

                    if (!change.HasPending)
                    {
                        // As read, the row is as it was again. With fractions of a second beyond what .NET holds, or another time zone
                        // region of the same offset (R20), the diff may have seen a difference the values no longer show: left alone
                        // and counted, not dropped silently (review of WP-78).
                        if (Table.Columns.Any(c => ColumnCategories.LosesFractionsWhenRead(c) || HoldsRegion(c)))
                        {
                            notRestorable++;
                        }

                        continue;
                    }

                    before.Add(RowState.Untouched(change));
                    _rows.Keep(change);
                    changes.Add(change);
                    break;

                case DiffStatus.Added when row.Now is { } current:
                    var deleted = new RowChange(current.Key, current.Values) { Deleted = ChangeStage.Pending };
                    before.Add(RowState.Untouched(deleted));
                    _rows.Keep(deleted);
                    changes.Add(deleted);
                    break;
            }
        }

        Remember(before);
        return new RestoreResult(changes.Count, already, notRestorable) { Changes = changes };
    }

    /// <summary>
    /// The values of <paramref name="row"/> to write back: every writable column (<paramref name="all"/>, an INSERT – NULLs
    /// too, written as NULL and not left to the default, R11 A5) or those that differ from <paramref name="compareTo"/> (an UPDATE).
    /// False if a value cannot be written: a LONG or object type that was not NULL, a number beyond decimal.
    /// </summary>
    private bool Writable(RowData row, bool all, RowData? compareTo, out List<(int Column, object? Value)> values)
    {
        values = [];
        for (var i = 0; i < Table.Columns.Count; i++)
        {
            var column = Table.Columns[i];
            var value = row.Values[i];
            if (column.IsVirtual || (column.IsIdentity && column.IdentityAlways))
            {
                continue; // computed by the database; an identity generated always keeps its value
            }

            if (compareTo is not null && OracleTypeMapper.ValuesEqual(value, compareTo.Values[i]))
            {
                continue;
            }

            if (value is NotNullMarker || !OracleTypeMapper.IsEditableValue(value) || (value is not null && !ExactlyWritable(column)))
            {
                return false;
            }

            if (QueryBuilder.ProjectionOf(column) == Projection.NullMarker)
            {
                continue; // NULL then: a LONG or object type is not compared and left as it is
            }

            if (value is null && !column.Nullable)
            {
                // Never NULL into a NOT NULL column: it was added since the start point and reads NULL then (review of WP-78) –
                // the whole write failed with ORA-01407; an INSERT leaves it to the default.
                continue;
            }

            values.Add((i, value));
        }

        return true;
    }

    /// <summary>
    /// A value of the column comes back exactly as read (review of WP-78): types the grid never writes (INTERVAL, BINARY_DOUBLE …)
    /// do not, nor fractions of a second beyond what .NET holds, nor a time zone region (read as a fixed offset). LOBs and
    /// identity columns by default are written here although the grid does not take them typed.
    /// </summary>
    internal static bool ExactlyWritable(ColumnInfo column) =>
        (OracleTypeMapper.IsEditableType(column) || OracleTypeMapper.IsLob(column))
        && !ColumnCategories.LosesFractionsWhenRead(column)
        && !HoldsRegion(column);

    /// <summary>A time zone region is read as its offset only.</summary>
    private static bool HoldsRegion(ColumnInfo column) =>
        ColumnCategories.Of(column) == ColumnCategory.TimestampWithTimeZone && !OracleTypeMapper.IsLocalTimeZone(column);

    private void NoteCommitted()
    {
        foreach (var change in _rows.All) // an inserted row is no longer among the new ones
        {
            change.NoteCommitted();
        }
    }

    /// <summary>
    /// A new row of the tab is <paramref name="row"/> brought back before – by ROWID a second one would simply be there twice
    /// (review 3.83.0 copy-export-restore, A18) –, or, not inserted yet, has its primary key already: it would collide (ORA-00001).
    /// </summary>
    private bool NewRowHas(RowData row) =>
        _rows.All.Any(n => n.Deleted is null && row.Key.Equals(n.BringsBack))
        || row.Key is RowKey.PrimaryKey key && _rows.NewRows.Any(n => !n.IsInserted
            && new RowKey.PrimaryKey([.. Table.PrimaryKey.Select(name => n.ValueOf(Table.IndexOf(name)))]).Equals(key));
}
