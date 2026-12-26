using FerretSharp.Core.Query;

namespace FerretSharp.Core.Workspaces;

/// <summary>A statement run in the SQL editor (WP-17).</summary>
/// <param name="Rows">Rows read (queries: the rows loaded first) or changed (DML); null after an error.</param>
/// <param name="MoreRows">A query had more rows than were loaded.</param>
/// <param name="Changed">DML: <see cref="Rows"/> were changed.</param>
/// <param name="Error">The error (ORA code and message) if it failed.</param>
/// <param name="Variables">Bind variables as used; on Prod connections without values.</param>
public sealed partial record SqlHistoryEntry(
    string Sql,
    DateTimeOffset ExecutedAt,
    TimeSpan Elapsed,
    int? Rows,
    bool MoreRows,
    bool Changed,
    string? Error,
    IReadOnlyList<SqlVariable> Variables)
{
    /// <summary>DDL that ran (WP-22): it changed the schema and was committed at once. Absent in older files: false.</summary>
    public bool Ddl { get; init; }

    /// <summary>
    /// The entry without bind values (Prod: values are not kept, as in logs and error dialogs) – also of an error only the code:
    /// Oracle 23 writes the row's values into its message.
    /// </summary>
    public SqlHistoryEntry WithoutValues() => this with
    {
        Variables = Variables.Select(v => v with { Value = "" }).ToList(),
        Error = Error is { } error && Code().Match(error) is { Success: true } code ? code.Value : Error,
    };

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Z]{3}-\d{5}")]
    private static partial System.Text.RegularExpressions.Regex Code();
}

/// <summary>
/// The SQL editor's history, one file per connection (<c>history\{id}.json</c>), newest first, at most
/// <see cref="MaxEntries"/> and <see cref="MaxCharacters"/>. Running the same statement again replaces its last entry instead of
/// adding one.
/// </summary>
public sealed class SqlHistoryStore(string directory) : HistoryFileStore<SqlHistoryEntry>(directory, FileVersion)
{
    public const int MaxEntries = 500;

    /// <summary>
    /// The statements and values together: the file is written anew after each statement, and large blocks run again and again made
    /// it tens of megabytes (review 3.84.0 saved-state, GS4). The newest stays, however long. Proposal, not confirmed.
    /// </summary>
    public const int MaxCharacters = 5_000_000;
    private const int FileVersion = 1;

    protected override void Add(List<SqlHistoryEntry> entries, SqlHistoryEntry entry)
    {
        if (entries.Count > 0 && Same(entries[0].Sql, entry.Sql))
        {
            entries.RemoveAt(0);
        }

        entries.Insert(0, entry);
        if (entries.Count > MaxEntries)
        {
            entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        }

        var characters = 0L;
        var tooMuch = entries.FindIndex(e => (characters += e.Sql.Length + (e.Error?.Length ?? 0) + e.Variables.Sum(v => (long)v.Value.Length)) > MaxCharacters);
        if (tooMuch >= 0)
        {
            tooMuch = Math.Max(tooMuch, 1);
            entries.RemoveRange(tooMuch, entries.Count - tooMuch);
        }
    }

    /// <summary>
    /// A file edited by hand: an entry without its statement is left out, a missing value is empty. The next statement met the null
    /// after it had run, and ended as an unexpected error (review 3.84.0 saved-state, GS9).
    /// </summary>
    protected override IReadOnlyList<SqlHistoryEntry> Normalize(IEnumerable<SqlHistoryEntry> entries) =>
        [.. entries.Where(e => e.Sql is not null).Select(e => e.Variables?.All(v => v is { Name: not null, Value: not null }) == true
            ? e
            : e with { Variables = [.. (e.Variables ?? []).Where(v => v is { Name: not null }).Select(v => v with { Value = v.Value ?? "" })] })];

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.Ordinal);
}
