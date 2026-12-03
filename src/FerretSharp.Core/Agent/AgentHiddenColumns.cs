using System.Text.RegularExpressions;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// The columns of a connection that agents never read (WP-99 M2, <see cref="Connections.ConnectionProfile.AgentHiddenColumns"/>):
/// one pattern per line – <c>OWNER.TABLE.COLUMN</c>, <c>TABLE.COLUMN</c> or <c>COLUMN</c> – with <c>*</c> for any characters,
/// case ignored. A column a pattern hides does not exist for <c>query_table</c> and <c>count</c>: not read, not filtered or
/// sorted by. A free query (<c>run_select</c>) is only checked by name – a tripwire, no parser (like the read gate).
/// </summary>
public sealed class AgentHiddenColumns
{
    public static readonly AgentHiddenColumns None = new([]);

    private readonly IReadOnlyList<Pattern> _patterns;

    private AgentHiddenColumns(IReadOnlyList<Pattern> patterns) => _patterns = patterns;

    /// <summary>How many patterns there are.</summary>
    public int Count => _patterns.Count;

    /// <summary>The patterns of a text as the dialog keeps it (one per line; also <c>;</c> or <c>,</c>); blank lines are skipped.</summary>
    public static AgentHiddenColumns Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return None;
        }

        var patterns = Lines(text)
            .Select(Pattern.Of)
            .OfType<Pattern>()
            .ToList();
        return patterns.Count == 0 ? None : new AgentHiddenColumns(patterns);
    }

    /// <summary>The entries of a text that are no pattern (too many dots, empty parts), for the dialog to point out.</summary>
    public static IReadOnlyList<string> Invalid(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [.. Lines(text).Where(line => Pattern.Of(line) is null)];

    /// <summary>
    /// Both lists together, as one text: what an import keeps (the patterns of this computer and those of the file – hiding
    /// more is never looser) and what the agent tools use when the open and the saved profile differ.
    /// </summary>
    public static string? Union(params string?[] texts)
    {
        var lines = texts.Where(t => !string.IsNullOrWhiteSpace(t)).SelectMany(t => Lines(t!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Whether a pattern hides <paramref name="column"/> of <paramref name="table"/> (also reached by a synonym).</summary>
    public bool Hides(TableSummary table, string column) =>
        _patterns.Any(p => p.Matches(table.Owner, table.Name, column)
                           || table.Synonym is { } synonym && p.Matches(synonym.Owner, synonym.Name, column));

    /// <summary>Whether a pattern's column part matches <paramref name="name"/>, whatever table it names (free queries).</summary>
    public bool HidesName(string name) => _patterns.Any(p => p.MatchesColumn(name));

    /// <summary>
    /// The first name in <paramref name="sql"/> that a pattern's column part matches – any word, quoted name or word inside a
    /// text literal (<c>DBMS_XMLGEN.GETXML('SELECT EMAIL …')</c>); null if none. Conservative: a table or alias of the same
    /// name counts as well.
    /// </summary>
    public string? FirstNameIn(string sql)
    {
        if (_patterns.Count == 0)
        {
            return null;
        }

        foreach (var token in SqlTokenizer.Tokenize(sql))
        {
            IEnumerable<string> words = token.Kind switch
            {
                SqlTokenKind.Word => [token.Value],
                SqlTokenKind.QuotedIdentifier => Word.Matches(token.Value).Select(m => m.Value).Prepend(token.Value),
                SqlTokenKind.Text => Word.Matches(token.Value).Select(m => m.Value),
                _ => [],
            };
            if (words.FirstOrDefault(HidesName) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    private static readonly Regex Word = new(@"[\p{L}\p{N}_$#]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static IEnumerable<string> Lines(string text) =>
        text.Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>One pattern: owner and table are null when not given (any).</summary>
    private sealed class Pattern(Regex? owner, Regex? table, Regex column)
    {
        public static Pattern? Of(string line)
        {
            var parts = line.Replace("\"", "", StringComparison.Ordinal).Split('.');
            if (parts.Length > 3 || parts.Any(p => p.Trim().Length == 0))
            {
                return null;
            }

            var column = Glob(parts[^1]);
            return parts.Length switch
            {
                1 => new Pattern(null, null, column),
                2 => new Pattern(null, Glob(parts[0]), column),
                _ => new Pattern(Glob(parts[0]), Glob(parts[1]), column),
            };
        }

        public bool Matches(string owner, string table, string column) =>
            MatchesColumn(column)
            && (_table is null || _table.IsMatch(table))
            && (_owner is null || _owner.IsMatch(owner));

        public bool MatchesColumn(string column) => _column.IsMatch(column);

        private readonly Regex? _owner = owner;
        private readonly Regex? _table = table;
        private readonly Regex _column = column;

        /// <summary><c>*</c> for any characters, everything else literally; whole name, case ignored.</summary>
        private static Regex Glob(string part) =>
            new("^" + string.Join(".*", part.Trim().Split('*').Select(Regex.Escape)) + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
