using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Ddl;

/// <summary>
/// Text helpers for creating a trigger safely (WP-26, ADR 0021): first <c>DISABLE</c>, then – only if it compiled –
/// <c>ALTER TRIGGER … ENABLE</c>. Built on the SQL editor's tokenizer, not a parser: it reads the header of a
/// <c>CREATE [OR REPLACE] TRIGGER</c> (<see cref="SqlStatementKind.Trigger"/>) up to where the body starts.
/// </summary>
public static class TriggerDdl
{
    /// <summary>
    /// <paramref name="createTrigger"/> with <c>DISABLE</c> in its header, where Oracle expects it: after timing, events,
    /// <c>ON</c>, <c>REFERENCING</c>, <c>FOR EACH ROW</c>, <c>FOLLOWS</c>/<c>PRECEDES</c>, before the first top-level
    /// <c>WHEN</c>, <c>DECLARE</c>, <c>BEGIN</c>, <c>COMPOUND</c>, <c>CALL</c> or <c>&lt;&lt;label&gt;&gt;</c>. It goes right
    /// behind the last word of the header, so no line of the body moves (compile errors keep their line and column). The
    /// rest of the text stays as it is.
    /// </summary>
    /// <returns>
    /// Null if the statement is no trigger on a table or view, if its header already says <c>ENABLE</c> or <c>DISABLE</c>
    /// (the user's choice stays, and nothing is enabled afterwards), or if its body cannot be found.
    /// </returns>
    public static string? WithDisable(string createTrigger)
    {
        ArgumentNullException.ThrowIfNull(createTrigger);
        return Header(createTrigger) is { Stated: null, InsertAt: var at }
            ? string.Concat(createTrigger.AsSpan(0, at), " DISABLE", createTrigger.AsSpan(at))
            : null;
    }

    /// <summary>
    /// What the header of a <c>CREATE TRIGGER</c> says about its state: true for <c>ENABLE</c>, false for <c>DISABLE</c>,
    /// null if it says nothing (Oracle creates it enabled) or the statement is no trigger on a table or view.
    /// </summary>
    public static bool? StatedEnabled(string createTrigger) => Header(createTrigger)?.Stated;

    /// <summary>
    /// The name of the trigger a <c>CREATE [OR REPLACE] TRIGGER</c> creates, in dictionary form (unquoted → upper case,
    /// quoted → as written), with its owner if the statement names one; null for any other statement.
    /// </summary>
    public static (string? Owner, string Name)? NameOf(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = SqlTokenizer.Significant(sql);
        return NameAt(tokens) is { } name ? (name.Owner, name.Name) : null;
    }

    /// <summary><c>CREATE TRIGGER IF NOT EXISTS …</c> (23ai): does nothing if the trigger exists.</summary>
    public static bool IfNotExists(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = SqlTokenizer.Significant(sql);
        if (NameAt(tokens) is null)
        {
            return false;
        }

        var i = tokens.FindIndex(t => t.IsWord("TRIGGER")) + 1;
        return i + 2 < tokens.Count && tokens[i].IsWord("IF") && tokens[i + 1].IsWord("NOT") && tokens[i + 2].IsWord("EXISTS");
    }

    /// <summary><c>ALTER TRIGGER "OWNER"."NAME" ENABLE</c>: switches on a trigger that compiled.</summary>
    public static string Enable(string owner, string name) => OracleDdl.EnableTrigger(owner, name);

    /// <summary><c>ALTER TRIGGER "OWNER"."NAME" DISABLE</c>: the trigger stays, but no longer fires (WP-70, explorer menu).</summary>
    public static string Disable(string owner, string name) => OracleDdl.DisableTrigger(owner, name);

    /// <summary>The trigger's name (and owner) and the index of the first token after it; null if this is no trigger.</summary>
    private static (string? Owner, string Name, int Next)? NameAt(List<SqlToken> tokens)
    {
        if (tokens.Count == 0 || SqlClassifier.KindOf(tokens) != SqlStatementKind.Trigger)
        {
            return null;
        }

        // The classifier found TRIGGER among CREATE's modifiers (OR REPLACE, EDITIONABLE …): the first one is the object type.
        var i = tokens.FindIndex(t => t.IsWord("TRIGGER")) + 1;
        if (i + 2 < tokens.Count && tokens[i].IsWord("IF") && tokens[i + 1].IsWord("NOT") && tokens[i + 2].IsWord("EXISTS"))
        {
            i += 3;
        }

        if (NameOf(tokens, i) is not { } first)
        {
            return null;
        }

        return i + 2 < tokens.Count && tokens[i + 1].IsSymbol(".") && NameOf(tokens, i + 2) is { } second
            ? (first, second, i + 3)
            : (null, first, i + 1);
    }

    private static string? NameOf(List<SqlToken> tokens, int i) => i < tokens.Count ? tokens[i].Kind switch
    {
        SqlTokenKind.Word => tokens[i].Value.ToUpperInvariant(),
        SqlTokenKind.QuotedIdentifier => tokens[i].Value,
        _ => null,
    } : null;

    /// <summary>
    /// Reads the header: whether it says ENABLE/DISABLE, and where DISABLE would go (the end of its last token). Null if
    /// this is no trigger or its body cannot be found.
    /// </summary>
    private static (bool? Stated, int InsertAt)? Header(string sql)
    {
        var tokens = SqlTokenizer.Significant(sql);
        if (NameAt(tokens) is not { Next: var start })
        {
            return null;
        }

        bool? stated = null;
        foreach (var i in HeaderWords(tokens, start))
        {
            if (tokens[i].IsWord("ENABLE") || tokens[i].IsWord("DISABLE"))
            {
                stated = tokens[i].IsWord("ENABLE");
            }
            else if (IsBodyStart(tokens, i))
            {
                return (stated, tokens[i - 1].End);
            }
        }

        return null;
    }

    /// <summary>
    /// The tokens from <paramref name="start"/> on that are words of the header or start the body, without what stands in brackets
    /// and without names: the columns behind <c>OF</c>, the table behind <c>ON</c>, the aliases of <c>REFERENCING</c>, the triggers
    /// it follows. A table called ENABLE was taken for the word, and its trigger was created switched on (review 3.83.0
    /// schema-compare-audit, A44; Oracle takes such names unquoted, measured).
    /// </summary>
    private static IEnumerable<int> HeaderWords(List<SqlToken> tokens, int start)
    {
        var depth = 0;
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                yield return i;
                if (tokens[i].IsWord("OF") || tokens[i].IsWord("ON") || tokens[i].IsWord("AS") || tokens[i].IsWord("FOLLOWS") || tokens[i].IsWord("PRECEDES"))
                {
                    i = AfterNames(tokens, i + 1) - 1;
                }
            }
        }
    }

    /// <summary>The index behind a list of names (<c>A, B</c>, <c>OWNER.T</c>) at <paramref name="i"/>.</summary>
    private static int AfterNames(List<SqlToken> tokens, int i)
    {
        while (NameOf(tokens, i) is not null)
        {
            i++;
            if (i >= tokens.Count || !(tokens[i].IsSymbol(",") || tokens[i].IsSymbol(".")))
            {
                return i;
            }

            i++;
        }

        return i;
    }

    /// <summary>The table or view the trigger is on, as the statement names it; null if it is no such trigger.</summary>
    public static (string? Owner, string Name)? TableOf(string createTrigger)
    {
        ArgumentNullException.ThrowIfNull(createTrigger);
        var tokens = SqlTokenizer.Significant(createTrigger);
        if (NameAt(tokens) is not { Next: var start })
        {
            return null;
        }

        var on = HeaderWords(tokens, start).TakeWhile(i => !IsBodyStart(tokens, i)).Where(i => tokens[i].IsWord("ON")).Select(i => i + 1).FirstOrDefault();
        return on == 0 || NameOf(tokens, on) is not { } first ? null
            : on + 2 < tokens.Count && tokens[on + 1].IsSymbol(".") && NameOf(tokens, on + 2) is { } second ? (first, second)
            : (null, first);
    }

    /// <summary>
    /// The columns the trigger reads as <c>:new</c>/<c>:old</c> – by whatever names <c>REFERENCING</c> gives them – or names in
    /// <c>UPDATE OF</c>: what <c>ALL_TRIGGER_COLS</c> will list (measured, <c>.claude/rules/plsql-dictionary.md</c>).
    /// </summary>
    public static IReadOnlySet<string> ColumnsOf(string createTrigger)
    {
        ArgumentNullException.ThrowIfNull(createTrigger);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        var tokens = SqlTokenizer.Significant(createTrigger);
        if (NameAt(tokens) is not { Next: var start })
        {
            return columns;
        }

        var rows = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NEW", "OLD" };
        foreach (var i in HeaderWords(tokens, start).TakeWhile(i => !IsBodyStart(tokens, i)).ToList())
        {
            if (i > 0 && tokens[i].IsWord("OF") && tokens[i - 1].IsWord("UPDATE"))
            {
                for (var k = i + 1; k < AfterNames(tokens, i + 1); k++)
                {
                    if (NameOf(tokens, k) is { } name)
                    {
                        columns.Add(name);
                    }
                }
            }
            else if (tokens[i].IsWord("NEW") || tokens[i].IsWord("OLD"))
            {
                // REFERENCING NEW [AS] n OLD [AS] o
                var alias = i + 1 < tokens.Count && tokens[i + 1].IsWord("AS") ? i + 2 : i + 1;
                if (NameOf(tokens, alias) is { } row)
                {
                    rows.Add(row);
                }
            }
        }

        for (var i = start; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].Kind == SqlTokenKind.Bind && rows.Contains(tokens[i].Value) && tokens[i + 1].IsSymbol(".") && NameOf(tokens, i + 2) is { } column)
            {
                columns.Add(column);
            }
        }

        return columns;
    }

    /// <summary>The statement names <paramref name="column"/> somewhere outside literals and comments.</summary>
    public static bool Names(string createTrigger, string column)
    {
        ArgumentNullException.ThrowIfNull(createTrigger);
        var tokens = SqlTokenizer.Significant(createTrigger);
        return Enumerable.Range(0, tokens.Count).Any(i => NameOf(tokens, i) == column);
    }

    /// <summary>
    /// Where a compile error of the trigger is in <paramref name="createTrigger"/> (offset into the text); null if the error
    /// lies outside it. Oracle counts a trigger's error lines from its body – the line of DECLARE/BEGIN is line 1 (WP-26,
    /// experiment against Oracle 23), on that line the column from the body's start, on later lines from the line's start.
    /// </summary>
    public static int? ErrorOffset(string createTrigger, int line, int column)
    {
        ArgumentNullException.ThrowIfNull(createTrigger);
        if (BodyStart(createTrigger) is not { } body || line < 1 || column < 1)
        {
            return null;
        }

        var offset = body;
        for (var n = 1; n < line; n++)
        {
            offset = createTrigger.IndexOf('\n', offset) + 1;
            if (offset == 0)
            {
                return null;
            }
        }

        offset += column - 1;
        return offset < createTrigger.Length ? offset : null;
    }

    /// <summary>
    /// The errors of a trigger with their places in its source as <c>ALL_SOURCE</c> holds it, header included (R29): Oracle counts them from
    /// the body (<see cref="ErrorOffset"/>). One whose place is not in the source stays as it is.
    /// </summary>
    /// <param name="source">The lines of the source; it begins with <c>TRIGGER</c>, without <c>CREATE</c>.</param>
    public static IReadOnlyList<PlSqlError> SourcePositions(IReadOnlyList<PlSqlError> errors, IReadOnlyList<string> source)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(source);
        const string Create = "CREATE ";
        var text = Create + string.Join('\n', source);
        if (errors.Count == 0 || BodyStart(text) is not { } body)
        {
            return errors;
        }

        var before = text.AsSpan(0, body);
        var lines = before.Count('\n');
        var indent = body - (before.LastIndexOf('\n') + 1) - (lines == 0 ? Create.Length : 0);
        return [.. errors.Select(e => e.Line < 1 ? e : e with { Line = e.Line + lines, Column = e.Line == 1 ? e.Column + indent : e.Column })];
    }

    /// <summary>The offset of the body (DECLARE, BEGIN, a label, COMPOUND, CALL) – past a WHEN condition; null if there is none.</summary>
    private static int? BodyStart(string sql)
    {
        var tokens = SqlTokenizer.Significant(sql);
        if (NameAt(tokens) is not { Next: var start })
        {
            return null;
        }

        return HeaderWords(tokens, start).Where(i => !tokens[i].IsWord("WHEN") && IsBodyStart(tokens, i)).Select(i => (int?)tokens[i].Start).FirstOrDefault();
    }

    /// <summary>WHEN (condition) or the body: a PL/SQL block (optionally labelled), a compound trigger or a CALL.</summary>
    private static bool IsBodyStart(List<SqlToken> tokens, int i) =>
        tokens[i].IsWord("WHEN") || tokens[i].IsWord("DECLARE") || tokens[i].IsWord("BEGIN") || tokens[i].IsWord("COMPOUND")
        || tokens[i].IsWord("CALL") || (tokens[i].IsSymbol("<") && i + 1 < tokens.Count && tokens[i + 1].IsSymbol("<"));
}
