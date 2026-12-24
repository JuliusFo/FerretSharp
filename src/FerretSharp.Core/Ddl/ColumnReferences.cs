using FerretSharp.Core.Query;

namespace FerretSharp.Core.Ddl;

/// <summary>Which columns an expression names (a virtual column's, a check's, a function-based index's) – read, not parsed.</summary>
internal static class ColumnReferences
{
    /// <summary>
    /// Those of <paramref name="columns"/> (dictionary names) the expression names: quoted ones exactly, plain ones upper-cased
    /// as Oracle reads them; a word before a bracket is a function, <c>YEAR</c> in <c>EXTRACT(YEAR FROM …)</c> no column.
    /// </summary>
    public static IReadOnlySet<string> In(string? expression, IEnumerable<string> columns)
    {
        var names = columns.ToHashSet(StringComparer.Ordinal);
        var tokens = SqlTokenizer.Significant(expression ?? "");
        var found = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < tokens.Count; i++)
        {
            var name = tokens[i].Kind switch
            {
                SqlTokenKind.QuotedIdentifier => tokens[i].Value,
                SqlTokenKind.Word when !IsKeyword(tokens, i) => tokens[i].Value.ToUpperInvariant(),
                _ => null,
            };
            if (name is not null && names.Contains(name))
            {
                found.Add(name);
            }
        }

        return found;
    }

    /// <summary>A function, the type of a literal (<c>TIMESTAMP '…'</c>), or the unit of EXTRACT or an interval – all of them may be column names too.</summary>
    private static bool IsKeyword(IReadOnlyList<SqlToken> tokens, int at)
    {
        bool Is(int i, string word) => i >= 0 && i < tokens.Count && tokens[i].Kind == SqlTokenKind.Word && tokens[i].Value.Equals(word, StringComparison.OrdinalIgnoreCase);
        if (at + 1 < tokens.Count && (tokens[at + 1].Kind == SqlTokenKind.Text || (tokens[at + 1].IsSymbol("(") && !IsUnit())))
        {
            return true;
        }

        return IsUnit();

        bool IsUnit() => tokens[at].Value.ToUpperInvariant() is "YEAR" or "MONTH" or "DAY" or "HOUR" or "MINUTE" or "SECOND"
            && ((at >= 2 && tokens[at - 1].IsSymbol("(") && Is(at - 2, "EXTRACT"))
                || (at >= 2 && tokens[at - 1].Kind == SqlTokenKind.Text && Is(at - 2, "INTERVAL"))
                || Is(at - 1, "TO"));
    }
}
