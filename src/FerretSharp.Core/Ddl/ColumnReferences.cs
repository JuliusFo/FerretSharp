using FerretSharp.Core.Query;

namespace FerretSharp.Core.Ddl;

/// <summary>Which columns an expression names (a virtual column's, a check's, a function-based index's) – read, not parsed.</summary>
internal static class ColumnReferences
{
    /// <summary>
    /// Those of <paramref name="columns"/> (dictionary names) the expression names: quoted ones exactly, plain ones upper-cased
    /// as Oracle reads them; a word before a bracket is a function.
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
                SqlTokenKind.Word when i + 1 >= tokens.Count || !tokens[i + 1].IsSymbol("(") => tokens[i].Value.ToUpperInvariant(),
                _ => null,
            };
            if (name is not null && names.Contains(name))
            {
                found.Add(name);
            }
        }

        return found;
    }
}
