using System.Globalization;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Scripts;

/// <summary>
/// A script started from a cell (WP-84): its text, its variables with the cell's value – or the marked rows' values, for a
/// list parameter – for the target's parameter, the parameters still without a value, and whether it may run at once.
/// </summary>
/// <param name="Text">The script's SQL; with several values for a list parameter spread over one bind per value.</param>
/// <param name="Variables">One per bind of <see cref="Text"/>, typed by the script's <c>@param</c>; the target's with the value(s).</param>
/// <param name="Missing">Parameters other than the target's: the dialog asks for them before it runs.</param>
/// <param name="Spread">The text is spread (<see cref="SqlBindLists"/>): the tab is not linked to the file.</param>
/// <param name="Values">How many values the target's parameter got.</param>
/// <param name="ReadOnly">
/// Every statement of the script is a query: it runs at once (decision of the user, also on Prod – it only reads, like a jump
/// along a foreign key). Otherwise the tab only opens with the values; nothing that writes runs from a menu.
/// </param>
public sealed record ScriptTargetRun(
    string Text, IReadOnlyList<SqlVariable> Variables, IReadOnlyList<ScriptParameter> Missing, bool Spread, int Values, bool ReadOnly)
{
    /// <summary>
    /// The run of the script <paramref name="header"/> + <paramref name="body"/> by <paramref name="target"/> for cells of
    /// <paramref name="column"/>: <paramref name="values"/> holds the clicked cell's value first, then those of the other
    /// marked rows. A plain parameter takes the clicked cell's; a list parameter all of them (NULL left out, each value
    /// once). Null with <paramref name="refusal"/> if nothing can be handed on (NULL, a LOB, a float), the file no longer
    /// has the target, or the list does not fit.
    /// </summary>
    /// <param name="remembered">Values typed before for the other parameters (the dialog fills them in).</param>
    public static ScriptTargetRun? Of(
        ScriptHeader header, string body, ScriptTarget target, ColumnInfo column, IReadOnlyList<object?> values,
        IReadOnlyDictionary<string, string> remembered, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(remembered);
        // The file may have changed since the menu was built (a pull): only a target it still has counts.
        if (!header.Targets.Contains(target)
            || header.Parameters.FirstOrDefault(p => string.Equals(p.Name, target.Parameter, StringComparison.OrdinalIgnoreCase)) is not { } parameter)
        {
            refusal = ScriptText.Target_Gone;
            return null;
        }

        var texts = Texts(parameter, column, values, out refusal);
        if (texts is null)
        {
            return null;
        }

        var given = new Dictionary<string, IReadOnlyList<string?>> { [parameter.Name] = texts };
        if (ScriptRun.Prepare(body, header.Parameters, given, remembered, out var problem) is not { } run)
        {
            refusal = problem?.Detail;
            return null;
        }

        refusal = null;
        var others = header.Parameters.Where(p => p != parameter).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A CHAR value comes without its padding: as text Oracle compares it with a CHAR column as it is and finds nothing; bound as CHAR it is
        // found there and in a VARCHAR2 column (deep review 3.84.0 sql-tools, A12).
        IReadOnlyList<SqlVariable> variables = OracleTypes.IsFixedChar(column.DataType)
            ? [.. run.Variables.Select(v => v.Type == SqlVariableType.Text && !others.Contains(v.Name) ? v with { Type = SqlVariableType.Char } : v)]
            : run.Variables;
        return new ScriptTargetRun(run.Text, variables, run.Missing, run.Spread, texts.Count, IsReadOnly(body))
        {
            ValuesFrom = run.Variables.Where(v => !others.Contains(v.Name)).ToDictionary(v => v.Name, _ => column, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// The binds of the target's parameter (one per value of a spread list), each with the column its value comes from: a
    /// text bind the script compares with no column follows it (R12 review, 2) – before A3 the target's column made it
    /// national, whatever the script did with it.
    /// </summary>
    public IReadOnlyDictionary<string, ColumnInfo> ValuesFrom { get; init; } = new Dictionary<string, ColumnInfo>();

    /// <summary>Why the cell's value cannot be handed to a script; null if it can.</summary>
    public static string? Refusal(ColumnInfo column, object? value)
    {
        ArgumentNullException.ThrowIfNull(column);
        return value is null or DBNull ? ScriptText.Target_ValueIsNull
            : FkNavigation.FilterValue(column, value) is null ? ScriptText.Target_ValueNotPassable
            : null;
    }

    /// <summary>The script has statements and all of them are plain queries – no FOR UPDATE (<see cref="SqlStatementInfo.IsQuery"/>).</summary>
    public static bool IsReadOnly(string body)
    {
        var statements = SqlScript.Statements(body);
        return statements.Count > 0 && statements.All(s => SqlScript.Analyze(s.Text).IsQuery);
    }

    /// <summary>
    /// The value texts the parameter gets: the clicked cell's, or for a list parameter every value of the marked rows once
    /// (in their order, NULL left out). Null with <paramref name="refusal"/> if there is none to give.
    /// </summary>
    private static List<string?>? Texts(ScriptParameter parameter, ColumnInfo column, IReadOnlyList<object?> values, out string? refusal)
    {
        var given = parameter.List ? values.Where(v => v is not (null or DBNull)).ToList() : values.Take(1).ToList();
        if (given.Count == 0)
        {
            refusal = ScriptText.Target_ValueIsNull;
            return null;
        }

        var texts = new List<string?>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in given)
        {
            if (Refusal(column, value) is { } problem)
            {
                refusal = problem;
                return null;
            }

            var text = PassedText(parameter, column, value!);
            if (seen.Add(text))
            {
                texts.Add(text);
            }
        }

        refusal = null;
        return texts;
    }

    /// <summary>
    /// The value's filter text (<see cref="FkNavigation.FilterValue"/>); a decimal for a text parameter keeps its decimal
    /// point: the script compares it as text or lets the session convert it, and the filter text has a comma since the code
    /// review of the feedback branch (K1) – "4711,5" no longer found "4711.5" (second pass, K-b). A number parameter reads both.
    /// </summary>
    private static string PassedText(ScriptParameter parameter, ColumnInfo column, object value) =>
        parameter.Type is SqlVariableType.Text or SqlVariableType.Char && value is decimal number
            ? number.ToString(CultureInfo.InvariantCulture)
            : FkNavigation.FilterValue(column, value)!;
}
