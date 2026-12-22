using System.Text;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// The primary key of a written row from the values written (WP-85): the write path reads the row back over its ROWID for
/// the key Oracle stored, but a row a policy hides (VPD) cannot be read back. Its ROWID as key found no row after the
/// reload – the grid keys rows by primary key – and the change hung on nothing. A trigger that rewrites the key stays unseen
/// this way; the read back is always tried first.
/// </summary>
public static class WrittenKey
{
    /// <summary>
    /// The key the row of <paramref name="operation"/> has after it was written: an update's old key with its changed key
    /// columns, an insert's key columns; values as a read returns them (CHAR blank-padded). Null if the table is not keyed by
    /// its primary key or an insert leaves a key column to the database (identity, trigger, default).
    /// </summary>
    public static RowKey? Of(TableDetails table, PendingOperation operation)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(operation);
        if (QueryBuilder.RowKeyOf(table) != RowKeyKind.PrimaryKey || operation.Kind == OperationKind.Delete)
        {
            return null;
        }

        var old = operation.Key as RowKey.PrimaryKey;
        var values = new List<object?>(table.PrimaryKey.Count);
        for (var i = 0; i < table.PrimaryKey.Count; i++)
        {
            var index = table.IndexOf(table.PrimaryKey[i]);
            if (index >= 0 && operation.Values.TryGetValue(index, out var written) && written is not null)
            {
                values.Add(AsRead(table.Columns[index], written));
            }
            else if (operation.Kind == OperationKind.Update && old is not null && i < old.Values.Count)
            {
                values.Add(old.Values[i]);
            }
            else
            {
                return null;
            }
        }

        return new RowKey.PrimaryKey(values);
    }

    /// <summary>
    /// A value as typed in the form a read returns it: CHAR and NCHAR filled with blanks to their length; a time as the column
    /// stores it – DATE without fractions, TIMESTAMP(n) rounded to n digits (review of WP-85), TIMESTAMP(8/9) as
    /// <see cref="PreciseTimestamp"/> (a key keeps all its digits). Also for finding a row read by a key typed elsewhere (an
    /// agent's proposal, review of WP-99 M3).
    /// </summary>
    public static object AsRead(ColumnInfo column, object value) =>
        value is DateTime time ? PreciseTimestamp.AsKey(column, Stored(column, time))! : AsStored(column, value);

    /// <summary>
    /// A value as typed in the form the database stores and a read returns it: CHAR and NCHAR filled with blanks, DATE without
    /// fractions, TIMESTAMP(n) rounded to n digits (unlike <see cref="AsRead"/> a time stays a <see cref="DateTime"/>). For
    /// comparing a written value with the next read (review 3.75.0 write path, A4).
    /// </summary>
    public static object AsStored(ColumnInfo column, object value)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (value is DateTime time)
        {
            return Stored(column, time);
        }

        if (value is DateTimeOffset zoned)
        {
            return ValueInput.TryWithOffset(Stored(column, zoned.DateTime), zoned.Offset, out var rounded) ? rounded : value;
        }

        if (value is not string text || !OracleTypes.IsFixedChar(column.DataType) || column.Length is not { } length)
        {
            return value;
        }

        var used = OracleTypes.LengthInBytes(column) ? Encoding.UTF8.GetByteCount(text) : text.Length;
        return used < length ? text + new string(' ', length - used) : text;
    }

    /// <summary>A time as Oracle stores it in <paramref name="column"/>: DATE cuts the fraction off, TIMESTAMP(n) rounds to n digits.</summary>
    private static DateTime Stored(ColumnInfo column, DateTime time)
    {
        var category = ColumnCategories.Of(column);
        var digits = category switch
        {
            ColumnCategory.Date => 0,
            ColumnCategory.Timestamp or ColumnCategory.TimestampWithTimeZone => ColumnCategories.FractionalDigits(column),
            _ => ColumnCategories.ReadFractionalDigits,
        };
        if (digits >= ColumnCategories.ReadFractionalDigits)
        {
            return time;
        }

        var unit = (long)Math.Pow(10, ColumnCategories.ReadFractionalDigits - digits); // ticks of the last digit kept
        var fraction = time.Ticks % unit;
        var whole = time.Ticks - fraction;
        var truncated = category == ColumnCategory.Date; // DATE cuts off, TIMESTAMP rounds half up
        var up = !truncated && fraction * 2 >= unit && whole <= DateTime.MaxValue.Ticks - unit; // else beyond 9999: Oracle refuses it
        return new DateTime(up ? whole + unit : whole, time.Kind);
    }
}
