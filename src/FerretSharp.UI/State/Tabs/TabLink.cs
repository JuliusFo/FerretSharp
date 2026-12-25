using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// What a linked tab follows (WP-113): the focused row of its <see cref="Source"/> tab along <see cref="Relation"/>. Its
/// <see cref="Filters"/> are the jump's conditions for that row – ordinary filter conditions, ANDed after the tab's own
/// rows, so LINQ, SQL, links and the data diff take them like any other filter. Used from the UI thread only.
/// </summary>
/// <param name="resultSource">For a source with a query result: the row source the link was opened from (<see cref="SqlResultSource.Name"/>).</param>
/// <param name="filters">The conditions the tab starts with: the jump's, or those saved with the tab.</param>
/// <param name="confirmed">False: restored with a relationship of the C# model that is not loaded yet (<see cref="Confirmed"/>).</param>
public sealed class TabLink(WorkspaceTab source, FkLink relation, string? resultSource, IReadOnlyList<FilterCondition> filters, bool confirmed = true)
{
    public WorkspaceTab Source { get; } = source;

    public FkLink Relation { get; private set; } = relation;

    /// <summary>
    /// False while the relationship is the one saved in the file and the schema does not know it yet: the C# model's
    /// relationships come in the background after connecting (review WP-113). Until <see cref="Confirm"/> the tab keeps its
    /// saved conditions and does not follow; it is saved with the link as before.
    /// </summary>
    public bool Confirmed { get; private set; } = confirmed;

    public string? ResultSource { get; } = resultSource;

    /// <summary>The conditions on the tab's table for the row followed last.</summary>
    public IReadOnlyList<FilterCondition> Filters { get; private set; } = filters;

    /// <summary>Why the tab does not follow the source's focused row (it keeps the rows it shows); null while it follows.</summary>
    public LinkHold? Hold { get; private set; }

    /// <summary>
    /// Follows <paramref name="row"/> (the source's focused row; null changes nothing). <paramref name="pendingHere"/>: the tab
    /// has pending changes – new conditions would read them away, so it stays. True if the conditions or the hold changed.
    /// </summary>
    public bool Follow(FocusedRow? row, bool pendingHere)
    {
        if (row is null || !Confirmed)
        {
            return false;
        }

        var (next, hold) = Next(row);
        var moves = next is not null && !FilterCondition.Same(next, Filters);
        if (moves && pendingHere)
        {
            hold = new LinkHold(LinkHoldReason.PendingHere);
            moves = false;
        }

        var changed = hold != Hold;
        Hold = hold;
        if (moves)
        {
            Filters = next!;
            return true;
        }

        return changed;
    }

    /// <summary>The tab kept its rows after all, those of <paramref name="shown"/>: a cell was open when the source moved (deep review 3.84.0 write path, A16).</summary>
    public void StayWith(IReadOnlyList<FilterCondition> shown, LinkHoldReason why)
    {
        Filters = shown;
        Hold = new LinkHold(why);
    }

    /// <summary>The relationship as the schema has it now (the C# model loaded): the link follows from here on.</summary>
    public void Confirm(FkLink relation)
    {
        Relation = relation;
        Confirmed = true;
    }

    /// <summary>The conditions for <paramref name="row"/>, or why there are none.</summary>
    private (IReadOnlyList<FilterCondition>? Filters, LinkHold? Hold) Next(FocusedRow row)
    {
        TableDetails table;
        RowData values;
        switch (row)
        {
            case FocusedTableRow focused when focused.Table.Table.Ref == Relation.RowTable:
                if (focused.Row.IsNew)
                {
                    return (null, new LinkHold(LinkHoldReason.NewRow));
                }

                // A pending key is no filter (ui-grid.md): it is not in the database the linked tab reads.
                var key = Relation.RowColumns.Select(focused.Table.IndexOf).Where(i => i >= 0);
                if (focused.Row.Change is { } change && key.Any(i => change.StageOf(i) == ChangeStage.Pending))
                {
                    return (null, new LinkHold(LinkHoldReason.KeyPending));
                }

                table = focused.Table;
                values = focused.Row.Current(focused.Table.Columns.Count);
                break;
            case FocusedResultRow result when result.Sources.SourceFor(Relation, ResultSource) is { } source:
                table = source.Projection;
                values = source.Project(result.Row);
                break;
            default:
                return (null, new LinkHold(LinkHoldReason.NotShown));
        }

        var jump = Relation.For(table, values);
        return jump.IsAvailable ? (jump.Filters, null) : (null, new LinkHold(LinkHoldReason.NoKey, jump.Unavailable));
    }
}

/// <summary>Why a linked tab stays where it is (WP-113).</summary>
public enum LinkHoldReason
{
    /// <summary>The focused row is a new one: it has no key in the database yet.</summary>
    NewRow,

    /// <summary>A key value of the focused row is typed but not written.</summary>
    KeyPending,

    /// <summary>The focused row has no value to filter by (NULL, a type that cannot be compared); the detail says which.</summary>
    NoKey,

    /// <summary>The source no longer shows the link's columns (a query changed and run anew).</summary>
    NotShown,

    /// <summary>The linked tab has pending changes: reading other rows would hide them.</summary>
    PendingHere,

    /// <summary>A cell of the linked tab is being edited and its value cannot be taken: reading other rows would drop it.</summary>
    CellOpen,
}

/// <param name="Detail">For <see cref="LinkHoldReason.NoKey"/>: why the jump is not possible (<see cref="FkJump.Unavailable"/>).</param>
public sealed record LinkHold(LinkHoldReason Reason, string? Detail = null)
{
    public string Text => Reason switch
    {
        LinkHoldReason.NewRow => GridText.Link_HoldNewRow,
        LinkHoldReason.KeyPending => GridText.Link_HoldKeyPending,
        LinkHoldReason.NoKey => TextFormat.Format(GridText.Link_HoldNoKey, Detail),
        LinkHoldReason.NotShown => GridText.Link_HoldNotShown,
        LinkHoldReason.CellOpen => GridText.Link_HoldCellOpen,
        _ => GridText.Link_HoldPendingHere,
    };
}
