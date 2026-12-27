using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Agent;

/// <summary>
/// The columns of a connection that agents never read (WP-99 M2, <see cref="Connections.ConnectionProfile.AgentHiddenColumns"/>):
/// one pattern per line – <c>OWNER.TABLE.COLUMN</c>, <c>TABLE.COLUMN</c> or <c>COLUMN</c> – with <c>*</c> for any characters,
/// case ignored. A column a pattern hides does not exist for <c>query_table</c> and <c>count</c>: not read, not filtered or
/// sorted by. A connection with patterns has no <c>run_select</c> (<see cref="AgentToolbox.RunSelectRefusal"/>): a free query
/// reaches a column without naming it.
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
        string.IsNullOrWhiteSpace(text) ? [] : [.. Lines(text).Where(line => Pattern.Of(line) is null || !VisibleText.IsClean(line))];

    /// <summary>
    /// Both lists together, as one text: what an import keeps (the patterns of this computer and those of the file – hiding
    /// more is never looser) and what the agent tools use when the open and the saved profile differ.
    /// </summary>
    public static string? Union(params string?[] texts)
    {
        var lines = texts.Where(t => !string.IsNullOrWhiteSpace(t)).SelectMany(t => Lines(t!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Whether <paramref name="text"/> has a pattern that <paramref name="before"/> has not.</summary>
    public static bool Adds(string? text, string? before) =>
        Lines(text ?? "").Except(Lines(before ?? ""), StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>Whether a pattern hides <paramref name="column"/> of <paramref name="table"/>, by its own name or a synonym.</summary>
    /// <remarks>Of a table of the own schema the lists hold no synonym: the dialog says to take the table's own name.</remarks>
    /// <param name="others">
    /// The further synonyms (<see cref="SchemaCache.OtherSynonymsOf(TableRef)"/>): a pattern on one of them stopped hiding, without a word,
    /// once somebody created another synonym the table is shown by (code review of R29).
    /// </param>
    public bool Hides(TableSummary table, IEnumerable<SynonymInfo> others, string column) =>
        _patterns.Any(p => p.Matches(table.Owner, table.Name, column)
                           || (table.Synonym is { } shown ? others.Prepend(shown) : others).Any(s => p.Matches(s.Owner, s.Name, column)));

    private static IEnumerable<string> Lines(string text) =>
        text.Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>One pattern: owner and table are null when not given (any).</summary>
    private sealed class Pattern(string? owner, string? table, string column)
    {
        public static Pattern? Of(string line)
        {
            // Read without characters nobody sees: with one it fits no column, though it looks as if it hid one. A saved one hides what the
            // user meant – dropped, it opened run_select again; saving it is refused (Invalid).
            var parts = VisibleText.Clean(line).Replace("\"", "", StringComparison.Ordinal).Split('.');
            if (parts.Length > 3 || parts.Any(p => p.Trim().Length == 0))
            {
                return null;
            }

            var column = parts[^1].Trim();
            return parts.Length switch
            {
                1 => new Pattern(null, null, column),
                2 => new Pattern(null, parts[0].Trim(), column),
                _ => new Pattern(parts[0].Trim(), parts[1].Trim(), column),
            };
        }

        /// <summary>Whole names, <c>*</c> for any characters, case ignored (<see cref="NamePattern"/>, linear: review WP-99 M2).</summary>
        public bool Matches(string owner, string table, string column) =>
            Fits(_column, column) && (_table is null || Fits(_table, table)) && (_owner is null || Fits(_owner, owner));

        /// <summary>Also a name that holds an invisible character itself: the pattern is read without them.</summary>
        private static bool Fits(string pattern, string name) => NamePattern.Fits(pattern, name) || NamePattern.Fits(pattern, VisibleText.Clean(name));

        private readonly string? _owner = owner;
        private readonly string? _table = table;
        private readonly string _column = column;
    }
}
