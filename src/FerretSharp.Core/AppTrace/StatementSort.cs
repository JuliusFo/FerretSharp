namespace FerretSharp.Core.AppTrace;

/// <summary>How recorded statements are sorted (all descending): the "App statements" page and the agents' tool.</summary>
public enum StatementSort
{
    Time,
    Count,
    Average,
    Max,
    Rows,
}

/// <summary>Review 3.75.0, B3: the page and the agents' tool each sorted the statements of a recording themselves.</summary>
public static class StatementSorting
{
    /// <summary>
    /// <paramref name="statements"/> by <paramref name="sort"/>, descending; equal ones keep their order – a snapshot comes by
    /// time, then by text (<see cref="RecordingSnapshot.Statements"/>).
    /// </summary>
    public static IEnumerable<StatementTotals> Sorted(IEnumerable<StatementTotals> statements, StatementSort sort) => sort switch
    {
        StatementSort.Count => statements.OrderByDescending(s => s.Count),
        StatementSort.Average => statements.OrderByDescending(s => s.Average),
        StatementSort.Max => statements.OrderByDescending(s => s.Max),
        StatementSort.Rows => statements.OrderByDescending(s => s.Rows),
        _ => statements.OrderByDescending(s => s.Time),
    };
}
