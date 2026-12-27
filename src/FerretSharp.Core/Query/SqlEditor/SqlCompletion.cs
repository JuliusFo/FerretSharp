using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

public enum SqlCompletionKind
{
    Table,
    View,
    Synonym,
    Column,
    Keyword,

    /// <summary>A bind of the SQL (the header of a script, WP-89).</summary>
    Variable,
}

/// <param name="Label">What the list shows (<c>KUNDEN</c>, <c>KUNDE_ID</c>).</param>
/// <param name="InsertText">What goes into the editor: the name, quoted where Oracle needs it (<c>"Auftrag"</c>, <c>"DATE"</c>), maybe with a space after it.</param>
/// <param name="Detail">Type and C# names: <c>NUMBER(10) · KundeId · int</c>, <c>Tabelle · Entity Kunde</c>.</param>
/// <param name="Rank">Lower comes first: columns of the table before the dot, then other columns, tables, keywords.</param>
public sealed record SqlCompletionItem(string Label, string InsertText, SqlCompletionKind Kind, string? Detail, int Rank);

/// <summary>
/// Completion for the SQL editor (WP-17) from the schema cache: tables, views and synonyms after FROM, JOIN, INTO, UPDATE,
/// USING (and the commas of a FROM list); the columns of a table or alias after <c>name.</c>; otherwise the columns of all
/// tables the statement names, then keywords. Column lists come lazily from the cache (one dictionary query per table).
/// </summary>
public static class SqlCompletion
{
    private static readonly string[] Keywords =
    [
        "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "NULL", "IS NULL", "IS NOT NULL", "IN", "EXISTS", "BETWEEN", "LIKE", "JOIN",
        "LEFT JOIN", "INNER JOIN", "ON", "GROUP BY", "HAVING", "ORDER BY", "ASC", "DESC", "DISTINCT", "COUNT(*)", "CASE", "WHEN",
        "THEN", "ELSE", "END", "UNION ALL", "FETCH FIRST 100 ROWS ONLY", "OFFSET", "INSERT INTO", "VALUES", "UPDATE", "SET",
        "DELETE FROM", "MERGE INTO", "USING", "WITH", "SYSDATE", "SYSTIMESTAMP", "TRUNC", "NVL", "TO_DATE", "TO_CHAR", "UPPER",
    ];

    /// <summary>Keywords that are values or functions: a comma, a parenthesis or an operator usually follows, not a space.</summary>
    private static readonly HashSet<string> ValueKeywords = new(StringComparer.Ordinal)
    {
        "NULL", "ASC", "DESC", "END", "COUNT(*)", "FETCH FIRST 100 ROWS ONLY", "SYSDATE", "SYSTIMESTAMP", "TRUNC", "NVL", "TO_DATE",
        "TO_CHAR", "UPPER",
    };

    private static readonly HashSet<string> TableContext = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "JOIN", "INTO", "UPDATE", "USING", "TABLE",
    };

    /// <summary>Words that decide whether a comma separates tables (after FROM) or something else.</summary>
    private static readonly HashSet<string> ClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "WHERE", "SELECT", "GROUP", "ORDER", "HAVING", "SET", "ON", "VALUES", "BY", "RETURNING",
    };

    /// <param name="statement">The statement around the cursor (the one Ctrl+Enter would run).</param>
    /// <param name="offset">Cursor position in <paramref name="statement"/>.</param>
    /// <param name="atLineEnd">
    /// Nothing follows the cursor on its line (<see cref="AtLineEnd"/>): tables and clause keywords then end with a space, so
    /// typing goes on with the alias or the next word. Columns never do – a comma, parenthesis or operator usually follows.
    /// </param>
    /// <param name="present">The presentation of a table (C# names); <see cref="TablePresentation.Plain"/> without a model.</param>
    /// <param name="entityOf">The entity name of a table, for the detail of table items; null without one.</param>
    /// <param name="lowercaseNames">
    /// Tables, views, synonyms and columns go into the editor in lower case where Oracle reads them the same (<c>kunden</c>,
    /// <c>app.kunden</c>); quoted names keep their case (<c>"Kunden"</c>), keywords stay upper case. The label stays as the
    /// dictionary has it (setting "Names in lower case", feedback 2026-12-10).
    /// </param>
    public static async Task<IReadOnlyList<SqlCompletionItem>> ItemsAsync(
        string statement, int offset, bool atLineEnd, SchemaCache schema, Func<TableDetails, TablePresentation> present,
        Func<TableRef, string?> entityOf, bool lowercaseNames, CancellationToken cancellationToken)
    {
        var items = await ItemsAsync(statement, offset, schema, present, entityOf, cancellationToken);
        if (TypedAt(statement, offset).Quoted)
        {
            // Within quotes: the exact name with its quotes, no keyword and nothing behind it (deep review 3.84.0 sql-tools, A15).
            return [.. items.Where(i => i.Kind != SqlCompletionKind.Keyword).Select(i => i with { InsertText = AllQuoted(i.InsertText) })];
        }

        if (lowercaseNames)
        {
            items = [.. items.Select(i => i.Kind == SqlCompletionKind.Keyword ? i : i with { InsertText = LowerUnquoted(i.InsertText) })];
        }

        return atLineEnd
            ? items.Select(i => i.Kind != SqlCompletionKind.Column && !ValueKeywords.Contains(i.InsertText) ? i with { InsertText = i.InsertText + " " } : i).ToList()
            : items;
    }

    /// <summary>
    /// What an item replaces: the name being typed as Oracle reads it, up to the cursor – with its opening quote, and the closing one right
    /// behind the cursor. Monaco's own word ends at <c>"</c>, <c>$</c> and <c>#</c>: <c>"Auf</c> became <c>""Auftrag"</c>, <c>KUNDE#N</c>
    /// became <c>KUNDE#KUNDE#NR</c> (deep review 3.84.0 sql-tools, A15).
    /// </summary>
    public static (int Start, int End, bool Quoted) TypedAt(string statement, int offset)
    {
        ArgumentNullException.ThrowIfNull(statement);
        offset = Math.Clamp(offset, 0, statement.Length);
        if (SqlScript.Tokenize(statement[..offset]).LastOrDefault(t => t.End == offset && t.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
            is not { Length: > 0 } typed)
        {
            return (offset, offset, false);
        }

        // A quoted name that is closed before the cursor is complete: nothing of it is being typed.
        var quoted = typed.Kind == SqlTokenKind.QuotedIdentifier;
        return quoted && typed.Length > 1 && statement[offset - 1] == '"' ? (offset, offset, false)
            : (typed.Start, quoted && offset < statement.Length && statement[offset] == '"' ? offset + 1 : offset, quoted);
    }

    /// <summary>Every part of a name quoted: <c>APP."Kunden"</c> → <c>"APP"."Kunden"</c>.</summary>
    private static string AllQuoted(string names)
    {
        var parts = SqlScript.Tokenize(names).Where(t => t.Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier);
        return string.Join('.', parts.Select(p => OracleIdentifier.Quote(p.Value)));
    }

    /// <summary>
    /// SQL names in lower case outside quotes: <c>APP."Kunden".NAME</c> → <c>app."Kunden".name</c>. A part whose lower case
    /// Oracle would not read back as the same name (no upper case of its own) stays as it is.
    /// </summary>
    internal static string LowerUnquoted(string names)
    {
        var text = new StringBuilder(names.Length);
        var quoted = false;
        var start = 0;
        for (var i = 0; i <= names.Length; i++)
        {
            if (i < names.Length && names[i] != '"')
            {
                continue;
            }

            var part = names[start..i];
            var lower = part.ToLowerInvariant();
            text.Append(quoted || lower.ToUpperInvariant() != part ? part : lower);
            if (i < names.Length)
            {
                text.Append('"');
                quoted = !quoted;
            }

            start = i + 1;
        }

        return text.ToString();
    }

    /// <summary>The cursor is at the end of the text or of its line – already followed by a space, a comma or a word, a completion needs no space.</summary>
    public static bool AtLineEnd(string text, int cursor) => cursor >= text.Length || text[cursor] is '\r' or '\n';

    private static async Task<IReadOnlyList<SqlCompletionItem>> ItemsAsync(
        string statement, int offset, SchemaCache schema, Func<TableDetails, TablePresentation> present, Func<TableRef, string?> entityOf,
        CancellationToken cancellationToken)
    {
        offset = Math.Clamp(offset, 0, statement.Length);
        if (InsideCommentOrLiteral(statement, offset))
        {
            return [];
        }

        var tokens = SqlScript.Tokenize(statement[..offset]).Where(t => t.Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment)).ToList();
        var i = tokens.Count - 1;
        if (i >= 0 && tokens[i].End == offset && tokens[i].Kind is SqlTokenKind.Bind or SqlTokenKind.Number)
        {
            return []; // a bind's name or a number: with nothing to replace the whole list came up, and Enter made ":vonKUNDE_ID" of ":von" (code review of R31, 1)
        }

        if (i >= 0 && tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier && tokens[i].End == offset)
        {
            i--; // the word being typed: Monaco filters by it
        }

        // The tables of the query the cursor is in, then those around it: "k" of the other branch of a UNION was another table, a common
        // table expression or a link one of this schema (deep review 3.84.0 sql-tools, A16).
        var names = SqlNames.Of(statement);
        var uses = names.UsesFrom(names.Tokens.FindLastIndex(t => t.Start < offset)).Where(u => u.Name.End != offset).ToList(); // the name being typed is no table yet
        var context = new SqlSchemaContext(schema, present, entityOf, null);
        using var reads = new SqlDetailReads(context, automatic: false, cancellationToken);
        if (i >= 1 && tokens[i].IsSymbol(".") && tokens[i - 1].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
        {
            var qualifier = SqlAnalysis.Normalize(tokens[i - 1]);
            var use = uses.FirstOrDefault(u => u.Reference.Alias == qualifier) ?? uses.FirstOrDefault(u => u.Reference.Alias is null && u.Reference.Name == qualifier);
            if (use is not null)
            {
                return names.IsLocalTable(use) && Resolve(schema, use.Reference) is { } table ? await ColumnsAsync([table], reads, present, 0) : [];
            }

            return schema.Tables.Where(t => t.Owner == qualifier && t.Synonym is null)
                .Select(t => TableItem(t, Quote(t.Name), t.Name, entityOf)).ToList();
        }

        if (i >= 0 && (tokens[i].Kind == SqlTokenKind.Word && TableContext.Contains(tokens[i].Value)
                       || tokens[i].IsSymbol(",") && InFromList(tokens, i)))
        {
            return Tables(schema, entityOf);
        }

        var referenced = uses.Where(names.IsLocalTable).Select(u => Resolve(schema, u.Reference)).OfType<TableSummary>().DistinctBy(t => t.Ref).ToList();
        var items = new List<SqlCompletionItem>(await ColumnsAsync(referenced, reads, present, 1));
        if (uses.Count == 0)
        {
            items.AddRange(Tables(schema, entityOf));
        }

        items.AddRange(Keywords.Select(k => new SqlCompletionItem(k, k, SqlCompletionKind.Keyword, null, 4)));
        return items;
    }

    /// <summary>
    /// The object a reference names: an object of the owner given, or – as Oracle resolves an unqualified name – own table
    /// or view, then a private synonym, then a public one (WP-48: two synonyms of one name may lead to different objects).
    /// </summary>
    public static TableSummary? Resolve(SchemaCache schema, SqlTableReference reference) =>
        reference.Owner is { } owner
            ? schema.Find(new TableRef(owner, reference.Name)) ?? schema.Tables.FirstOrDefault(t => t.Owner == owner && t.Name == reference.Name)
            : schema.Find(new TableRef(schema.Owner, reference.Name))
              ?? schema.FindSynonym(reference.Name);

    /// <summary>A name as SQL: plain if Oracle reads it as written, quoted otherwise (<c>MixedCase</c>, reserved words).</summary>
    public static string Quote(string name) => OracleIdentifier.QuoteIfNeeded(name);

    private static List<SqlCompletionItem> Tables(SchemaCache schema, Func<TableRef, string?> entityOf) =>
        schema.Tables.Select(t => t.Synonym is not null || t.Owner == schema.Owner
                ? TableItem(t, Quote(t.DisplayName), t.DisplayName, entityOf)
                : TableItem(t, $"{Quote(t.Owner)}.{Quote(t.Name)}", $"{t.Owner}.{t.Name}", entityOf))
            .ToList();

    internal static SqlCompletionItem TableItem(TableSummary table, string insert, string label, Func<TableRef, string?> entityOf)
    {
        var kind = table switch
        {
            { Synonym: not null } => SqlCompletionKind.Synonym,
            { Kind: TableKind.View or TableKind.MaterializedView } => SqlCompletionKind.View,
            _ => SqlCompletionKind.Table,
        };
        var entity = entityOf(table.Ref) is { } name ? $" · Entity {name}" : "";
        return new SqlCompletionItem(label, insert, kind, KindText(table, target => target) + entity, 2);
    }

    /// <summary>
    /// What a table is, for the user: <c>Tabelle</c>, <c>View</c>, <c>Synonym für APP.KUNDEN</c>; <paramref name="target"/>
    /// writes the synonym's target (plain in the completion list, as code in the hover, WP-108).
    /// </summary>
    internal static string KindText(TableSummary table, Func<string, string> target) => table switch
    {
        { Synonym: { } synonym } =>
            TextFormat.Format(synonym.IsPublic ? QueryText.CompletionPublicSynonym : QueryText.CompletionSynonym, target($"{table.Owner}.{table.Name}")),
        { Kind: TableKind.View } => QueryText.CompletionView,
        { Kind: TableKind.MaterializedView } => QueryText.CompletionMaterializedView,
        _ => QueryText.CompletionTable,
    };

    private static async Task<List<SqlCompletionItem>> ColumnsAsync(
        IReadOnlyList<TableSummary> tables, SqlDetailReads reads, Func<TableDetails, TablePresentation> present, int rank)
    {
        var items = new List<SqlCompletionItem>();
        foreach (var table in tables)
        {
            if (await reads.GetAsync(table) is not { } details)
            {
                continue; // not readable, or not in time: the other tables and the keywords come all the same (A23)
            }

            var presentation = present(details);
            for (var c = 0; c < details.Columns.Count; c++)
            {
                var column = details.Columns[c];
                var property = presentation.PropertyOf(c) is { } p ? $" · {p.Name} · {TablePresentation.ClrTypeText(p)}" : "";
                var from = tables.Count > 1 ? $"{table.DisplayName} · " : "";
                items.Add(new SqlCompletionItem(column.Name, Quote(column.Name), SqlCompletionKind.Column, from + column.DisplayType + (column.IsInvisible ? " · INVISIBLE" : "") + property, rank));
            }
        }

        return items;
    }

    /// <summary>A comma whose nearest clause word (at the same parenthesis level) is FROM separates tables.</summary>
    private static bool InFromList(List<SqlToken> tokens, int i)
    {
        var depth = 0;
        for (var j = i - 1; j >= 0; j--)
        {
            if (tokens[j].IsSymbol(")"))
            {
                depth++;
            }
            else if (tokens[j].IsSymbol("("))
            {
                if (depth == 0)
                {
                    return false;
                }

                depth--;
            }
            else if (depth == 0 && tokens[j].Kind == SqlTokenKind.Word && ClauseWords.Contains(tokens[j].Value))
            {
                return tokens[j].IsWord("FROM");
            }
        }

        return false;
    }

    /// <summary>
    /// The cursor is in a comment or string: text typed there would become part of it. Probed by appending a word – a
    /// literal closed before the cursor does not swallow it, an open one (or a line comment) does.
    /// </summary>
    private static bool InsideCommentOrLiteral(string statement, int offset) =>
        SqlScript.Tokenize(statement[..offset] + " x")
            .Any(t => t.Kind is SqlTokenKind.Comment or SqlTokenKind.Text && t.Start < offset && t.End > offset);
}
