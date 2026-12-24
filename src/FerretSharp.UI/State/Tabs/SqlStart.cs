using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.UI.State;

/// <summary>
/// What a run of the SQL editor started with (review 3.83.0 SQL run, B1): the text with cursor or selection and the variables of that
/// moment. Types, binds, the result's header and the history take only this. The text was held before, the values were read
/// from the tab again: one changed while the run waited for a column's type was written, and a script's later statements were listed
/// with values they had not run with (A3).
/// </summary>
/// <param name="untyped">Variables taken as text because their column was not read yet.</param>
/// <param name="valuesFrom">The columns the values came from (<see cref="SqlTab.ValuesFrom"/>).</param>
public sealed class SqlStart(
    string text, int start, int end, IReadOnlyList<SqlVariable> variables, IEnumerable<string> untyped, IReadOnlyDictionary<string, ColumnInfo>? valuesFrom)
{
    public string Text { get; } = text;

    public int Start { get; } = start;

    public int End { get; } = end;

    public IReadOnlyList<SqlVariable> Variables { get; private set; } = variables;

    public IReadOnlyDictionary<string, ColumnInfo>? ValuesFrom { get; } = valuesFrom;

    /// <summary>The variables whose type is still to be read; one leaves with <see cref="TakeType"/>.</summary>
    public HashSet<string> Untyped { get; } = new(untyped, StringComparer.OrdinalIgnoreCase);

    /// <summary>The column of <paramref name="bind"/> is known: its type, or none – then it stays a text.</summary>
    public void TakeType(string bind, SqlVariable? suggested)
    {
        Untyped.Remove(bind);
        Variables = WithType(Variables, bind, suggested);
    }

    /// <summary>The variables of one statement, as its binds take them.</summary>
    public IReadOnlyList<SqlVariable> Of(SqlStatementInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return [.. Variables.Where(v => info.Binds.Contains(v.Name, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// The variables of a tab with those of a history entry taken over: its values, and its variables the tab does not have. One without
    /// a value – on Prod none has one – takes nothing away: a typed value was gone with it (review 3.83.0 SQL run, A10).
    /// </summary>
    public static IReadOnlyList<SqlVariable> WithValues(IReadOnlyList<SqlVariable> variables, IReadOnlyList<SqlVariable> entry)
    {
        static bool Same(SqlVariable a, SqlVariable b) => string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        var taken = entry.Where(e => e.Value.Length > 0 || !variables.Any(v => Same(v, e))).ToList();
        return [.. variables.Where(v => !taken.Exists(e => Same(v, e))), .. taken];
    }

    /// <summary>The variables with the suggested type for a <paramref name="bind"/> that is a text; the values stay.</summary>
    public static IReadOnlyList<SqlVariable> WithType(IReadOnlyList<SqlVariable> variables, string bind, SqlVariable? suggested) =>
        suggested is null
            ? variables
            : [.. variables.Select(v => v.Type == SqlVariableType.Text && string.Equals(v.Name, bind, StringComparison.OrdinalIgnoreCase)
                ? v with { Type = suggested.Type } : v)];
}
