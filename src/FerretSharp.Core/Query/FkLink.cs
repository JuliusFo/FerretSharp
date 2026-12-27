using FerretSharp.Core.Data;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>
/// The relationship a linked tab follows (WP-113): a foreign key and the direction to go along it. The tab's rows are those
/// <see cref="FkNavigation"/> jumps to from the row with the focus in its source – the same filters as the jump, built anew
/// whenever that row changes.
/// </summary>
public sealed record FkLink(ForeignKeyInfo ForeignKey, JumpDirection Direction)
{
    /// <summary>The table of the rows the link follows: the referencing one (outgoing) or the referenced one (incoming).</summary>
    public TableRef RowTable => Direction == JumpDirection.Outgoing ? ForeignKey.From : ForeignKey.To;

    /// <summary>The table the linked tab shows.</summary>
    public TableRef Target => Direction == JumpDirection.Outgoing ? ForeignKey.To : ForeignKey.From;

    /// <summary>The columns of <see cref="RowTable"/> the filters take their values from.</summary>
    public IReadOnlyList<string> RowColumns => Direction == JumpDirection.Outgoing ? ForeignKey.FromColumns : ForeignKey.ToColumns;

    /// <summary>The jump from one row of <see cref="RowTable"/> (<paramref name="table"/> may be the projection of a result).</summary>
    public FkJump For(TableDetails table, RowData row) => Direction == JumpDirection.Outgoing
        ? FkNavigation.Outgoing(table, row, ForeignKey)
        : FkNavigation.Incoming(table, row, ForeignKey);

    /// <summary>
    /// <paramref name="other"/> is the same relationship – by name, tables, columns and source; a relationship read again
    /// (schema reload, restart) is another object with other lists.
    /// </summary>
    public bool Is(ForeignKeyInfo other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ForeignKey.Name == other.Name && ForeignKey.Source == other.Source && SameColumns(other);
    }

    /// <summary><paramref name="other"/> connects the same tables over the same columns, whatever its name and source.</summary>
    private bool SameColumns(ForeignKeyInfo other)
    {
        var fk = ForeignKey;
        return fk.From == other.From && fk.To == other.To
               && fk.FromColumns.SequenceEqual(other.FromColumns, StringComparer.Ordinal)
               && fk.ToColumns.SequenceEqual(other.ToColumns, StringComparer.Ordinal);
    }

    /// <summary>
    /// The link with the relationship as the schema has it now (<paramref name="outgoing"/> of its row table, e.g.
    /// <see cref="SchemaCache.LinksOf"/>, or <paramref name="incoming"/>); null if it is gone (dropped, model unlinked).
    /// An inferred relationship (WP-87) gives way to one over the same columns from another source: a constraint or the C#
    /// model that relates the column now replaces the guess, and the link follows it. One of the C# model may have another name now: a name
    /// two of them share gets its columns (code review of R30, 4).
    /// </summary>
    public FkLink? In(Func<TableRef, IEnumerable<ForeignKeyInfo>> outgoing, Func<TableRef, IEnumerable<ForeignKeyInfo>> incoming)
    {
        ArgumentNullException.ThrowIfNull(outgoing);
        ArgumentNullException.ThrowIfNull(incoming);
        var candidates = Direction == JumpDirection.Outgoing ? outgoing(ForeignKey.From) : incoming(ForeignKey.To);
        var list = candidates.ToList();
        var now = list.FirstOrDefault(Is) ?? (ForeignKey.IsInferred ? list.FirstOrDefault(SameColumns)
            : ForeignKey.Source == FkSource.ClrModel ? list.FirstOrDefault(r => r.Source == FkSource.ClrModel && SameColumns(r)) : null);
        return now is null ? null : this with { ForeignKey = now };
    }
}
