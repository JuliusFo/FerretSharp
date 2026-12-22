namespace FerretSharp.Core.Query;

/// <summary>Which point a bound of a date filter is: a value as typed, the start of its day, or the start of the day after.</summary>
public enum DateBoundKind
{
    AsTyped,

    /// <summary>The start of the value's day – the value itself for a date without time; in C# with a parameter <c>p.Date</c>.</summary>
    Day,

    /// <summary>The start of the day after the value's.</summary>
    NextDay,
}

/// <summary>A bound of a <see cref="DateRange"/>.</summary>
/// <param name="Value">The filter's value it is taken from: 0 the first, 1 the second (between).</param>
public readonly record struct DateBound(int Value, DateBoundKind Kind)
{
    /// <summary>The bound for the values <paramref name="first"/> and <paramref name="second"/>.</summary>
    public FilterDate Of(FilterDate first, FilterDate? second)
    {
        var date = Value == 0 ? first : second ?? throw new InvalidOperationException("A bound of the second value needs it.");
        return Kind == DateBoundKind.NextDay ? date.NextDay : date;
    }
}

/// <summary>How a column is compared with the bounds of a <see cref="DateRange"/>.</summary>
public enum DateComparison
{
    Equal,
    NotEqual,
    Greater,
    GreaterOrEqual,
    Less,
    LessOrEqual,

    /// <summary>From and to included (<c>BETWEEN</c>).</summary>
    Between,

    /// <summary>From included, to not: a whole day or days.</summary>
    Within,

    /// <summary>Before from or from to on – not within; NULL counts as not equal.</summary>
    Outside,

    /// <summary>Before from; NULL counts as not equal: <see cref="Outside"/> a last day, which has no day after it.</summary>
    Before,

    /// <summary>Every date, not NULL: up to and including the last day.</summary>
    Any,

    /// <summary>No date: after the last day.</summary>
    None,
}

/// <summary>
/// What a date filter compares, decided once for the grid's SQL (<c>QueryBuilder</c>) and the C# of <c>LinqFilter</c>
/// (review 3.76.0 structure, A17 step 1: both decided it each, for literals and for parameters): a date without time means
/// the whole day – "= 1.10." covers 00:00 to before 2.10., "&gt; 1.10." starts on 2.10.
/// </summary>
/// <param name="To">The second bound for <see cref="DateComparison.Between"/>, <see cref="DateComparison.Within"/> and <see cref="DateComparison.Outside"/>.</param>
public readonly record struct DateRange(DateComparison Comparison, DateBound From, DateBound? To = null)
{
    /// <summary>
    /// The range of <paramref name="op"/> with <paramref name="first"/> (and <paramref name="second"/> for between); null for
    /// an operator that is no comparison of dates (contains, in – each of its values is an <see cref="FilterOperator.Equals"/>).
    /// </summary>
    public static DateRange? Of(FilterOperator op, FilterDate first, FilterDate? second = null)
    {
        var day = first.DateOnly;
        if (day && first.IsLastDay && op is FilterOperator.Equals or FilterOperator.NotEquals or FilterOperator.Gt or FilterOperator.Lte
            || op == FilterOperator.Between && second is { DateOnly: true, IsLastDay: true })
        {
            return ToTheEnd(op);
        }

        static DateBound First(DateBoundKind kind) => new(0, kind);
        return op switch
        {
            FilterOperator.Equals => day
                ? new DateRange(DateComparison.Within, First(DateBoundKind.Day), First(DateBoundKind.NextDay))
                : new DateRange(DateComparison.Equal, First(DateBoundKind.AsTyped)),
            FilterOperator.NotEquals => day
                ? new DateRange(DateComparison.Outside, First(DateBoundKind.Day), First(DateBoundKind.NextDay))
                : new DateRange(DateComparison.NotEqual, First(DateBoundKind.AsTyped)),
            FilterOperator.Gt => day
                ? new DateRange(DateComparison.GreaterOrEqual, First(DateBoundKind.NextDay))
                : new DateRange(DateComparison.Greater, First(DateBoundKind.AsTyped)),
            FilterOperator.Gte => new DateRange(DateComparison.GreaterOrEqual, First(day ? DateBoundKind.Day : DateBoundKind.AsTyped)),
            FilterOperator.Lt => new DateRange(DateComparison.Less, First(day ? DateBoundKind.Day : DateBoundKind.AsTyped)),
            FilterOperator.Lte => day
                ? new DateRange(DateComparison.Less, First(DateBoundKind.NextDay))
                : new DateRange(DateComparison.LessOrEqual, First(DateBoundKind.AsTyped)),
            FilterOperator.Between when second is { } to => to.DateOnly
                ? new DateRange(DateComparison.Within, First(DateBoundKind.AsTyped), new DateBound(1, DateBoundKind.NextDay))
                : new DateRange(DateComparison.Between, First(DateBoundKind.AsTyped), new DateBound(1, DateBoundKind.AsTyped)),
            _ => null,
        };
    }

    /// <summary>
    /// The ranges that would need the day after 31.12.9999 (review 3.83.0, A3: the filter threw, and with it the tab stayed
    /// broken): nothing comes later, so the upper bound falls away.
    /// </summary>
    private static DateRange ToTheEnd(FilterOperator op) => op switch
    {
        FilterOperator.Equals => new DateRange(DateComparison.GreaterOrEqual, new DateBound(0, DateBoundKind.Day)),
        FilterOperator.NotEquals => new DateRange(DateComparison.Before, new DateBound(0, DateBoundKind.Day)),
        FilterOperator.Gt => new DateRange(DateComparison.None, new DateBound(0, DateBoundKind.Day)),
        FilterOperator.Lte => new DateRange(DateComparison.Any, new DateBound(0, DateBoundKind.Day)),
        _ => new DateRange(DateComparison.GreaterOrEqual, new DateBound(0, DateBoundKind.AsTyped)), // between
    };
}
