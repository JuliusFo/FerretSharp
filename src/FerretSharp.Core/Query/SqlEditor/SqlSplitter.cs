using System.Text.RegularExpressions;

namespace FerretSharp.Core.Query;

/// <summary>A statement of a script: where it is and its text without the terminating <c>;</c>.</summary>
public sealed record SqlStatement(int Start, int Length, string Text)
{
    public int End => Start + Length;
}

/// <summary>
/// The statements of a script (WP-17, part of <see cref="SqlScript"/> since R4b): separated by <c>;</c> or a line with only
/// <c>/</c>, the statement at the cursor, the statements of a selection.
/// </summary>
public static class SqlSplitter
{
    private static readonly Regex BlankLine = new(@"\n[ \t\r\f\v]*\n", RegexOptions.CultureInvariant);

    /// <summary>Words after a column named <c>begin</c> or <c>declare</c> that never start a PL/SQL statement.</summary>
    private static readonly HashSet<string> ContinuesSql = new(StringComparer.OrdinalIgnoreCase)
    {
        "FROM", "AS", "AND", "OR", "IS", "IN", "NOT", "BETWEEN", "LIKE", "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "MINUS",
        "INTERSECT", "EXCEPT", "ASC", "DESC", "NULLS", "THEN", "ELSE", "END", "WHEN", "OVER", "KEEP", "CONNECT", "START", "INTO",
        "OFFSET", "RETURNING", "JOIN", "ON",
    };

    /// <summary>
    /// Words of <see cref="ContinuesSql"/> that end a SQL statement (<c>begin DESC;</c>) and are reserved in PL/SQL – never
    /// a call like <c>keep;</c> (fourth review).
    /// </summary>
    private static readonly HashSet<string> EndsSql = new(StringComparer.OrdinalIgnoreCase) { "ASC", "DESC", "END" };

    /// <summary>
    /// The statements of a script, separated by <c>;</c> or a line with only <c>/</c> (SQL*Plus). A blank line separates
    /// nothing (decision of the user, ADR 0014: a view laid out with blank lines was cut apart); a statement without
    /// <c>;</c> runs on to the next one. Comments directly above a statement belong to it; parts with only comments are no
    /// statement. A block – a trigger or another PL/SQL object, <c>BEGIN</c>/<c>DECLARE</c> – holds <c>;</c> and ends only
    /// at a <c>/</c> line or at the end of the text (WP-26), its text with the <c>;</c> after its <c>END</c>.
    /// </summary>
    /// <remarks>
    /// A block behind a statement without <c>;</c> must not fall apart at its inner <c>;</c> – each piece of its body would
    /// run as a statement of its own (review of <c>fix-sql-split-at-semicolon</c>, decision of the user): the
    /// <c>CREATE</c> of a PL/SQL object starts a statement of its own – except as a system privilege (<c>GRANT CREATE
    /// PROCEDURE, CREATE TRIGGER TO …</c>, <see cref="NamesPrivilege"/>);
    /// a <c>BEGIN</c>/<c>DECLARE</c> block at the start of a line keeps the statement before it up to the <c>/</c> line, as
    /// one statement that <see cref="SqlStatementInfo.RunsIntoBlock"/> refuses.
    /// A comment on the line of the <c>;</c> before it belongs to no statement: with the next one, Ctrl+Enter at the end of
    /// <c>SELECT …; -- note</c> ran the DELETE below (review 3.83.0 SQL run, A6).
    /// </remarks>
    public static IReadOnlyList<SqlStatement> Split(string text)
    {
        var statements = new List<SqlStatement>();
        var tokens = SqlTokenizer.Tokenize(text);
        int? start = null;
        var first = 0;
        var end = 0;
        var codeEnd = 0;
        int? commentsAbove = null;
        var hasCode = false;
        bool? block = null;
        var behindEnd = false; // on the line of a ";", nothing but comments since

        void Close()
        {
            if (start is { } s && hasCode)
            {
                statements.Add(new SqlStatement(s, end - s, text[s..end]));
            }

            start = null;
            hasCode = false;
            block = null;
            commentsAbove = null;
        }

        // Decided at the first ";": by then a block's header has been read (its body is the first thing to hold a ";"). Cut
        // at its first ";", a trigger would reach Oracle as a broken one and stop all DML on its table.
        bool InBlock(int i) => hasCode && (block ??= IsBlock(tokens, first, i));

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == SqlTokenKind.Space)
            {
                behindEnd &= !token.Value.Contains('\n', StringComparison.Ordinal);
                continue;
            }

            if (token.IsSymbol("/") && AloneOnLine(text, token))
            {
                Close();
                continue;
            }

            if (token.Kind == SqlTokenKind.Comment && behindEnd)
            {
                continue;
            }

            if (token.IsSymbol(";"))
            {
                if (InBlock(i))
                {
                    end = codeEnd = token.End;
                    commentsAbove = null;
                    continue;
                }

                Close();
                behindEnd = true;
                continue;
            }

            behindEnd = false;
            if (hasCode && CreatesBlock(tokens, i) && !NamesPrivilege(tokens, first, i) && !InBlock(i))
            {
                // The comment lines directly above it go with it.
                end = codeEnd;
                var from = commentsAbove ?? i;
                Close();
                (start, first) = (tokens[from].Start, from);
            }

            if (start is null)
            {
                (start, first) = (token.Start, i);
            }

            end = token.End;
            if (token.Kind == SqlTokenKind.Comment)
            {
                commentsAbove ??= hasCode && StartsLine(tokens, i) ? i : null;
            }
            else
            {
                (codeEnd, commentsAbove, hasCode) = (token.End, null, true);
            }
        }

        Close();
        return statements;
    }

    private static bool IsBlock(IReadOnlyList<SqlToken> tokens, int from, int to)
    {
        var significant = SignificantIn(tokens, from, to);
        return significant.Count > 0
            && (IsBlock(SqlClassifier.KindOf(significant)) || SqlClassifier.DeclaresFunction(significant) || HasBlockStart(tokens, from, to));
    }

    /// <summary>
    /// <c>BEGIN</c> or <c>DECLARE</c> at the start of a line after the statement's first word and outside parentheses,
    /// followed by a word that does not continue SQL (<see cref="ContinuesSql"/>) – or does, but is a PL/SQL variable or
    /// call (<c>offset := 0</c>, <c>keep;</c>) – or a label (<c>&lt;&lt;</c>, two tokens): the block behind a statement
    /// without <c>;</c>. A column named <c>begin</c> at the start of a line followed by an alias looks the same – then the
    /// statement is refused, never cut. Not found: <c>BEGIN</c> on the line of the statement before it, or behind a
    /// statement with a parenthesis left open (ADR 0021).
    /// </summary>
    private static bool HasBlockStart(IReadOnlyList<SqlToken> tokens, int from, int to)
    {
        var depth = 0;
        for (var i = from + 1; i < to; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                depth++;
            }
            else if (tokens[i].IsSymbol(")"))
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && (tokens[i].IsWord("BEGIN") || tokens[i].IsWord("DECLARE")) && StartsLine(tokens, i)
                && SignificantIn(tokens, i + 1, to + 1, most: 2) is [var next, var second]
                && ((next.Kind == SqlTokenKind.Word && (!ContinuesSql.Contains(next.Value) || second.IsSymbol(":=")
                        || (second.IsSymbol(";") && !EndsSql.Contains(next.Value))))
                    || (next.IsSymbol("<") && second.IsSymbol("<"))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The <c>CREATE</c> of a trigger or another PL/SQL object (<c>CREATE [OR REPLACE] [EDITIONABLE] PACKAGE …</c>).</summary>
    private static bool CreatesBlock(IReadOnlyList<SqlToken> tokens, int i) =>
        tokens[i].IsWord("CREATE") && IsBlock(SqlClassifier.KindOf(SignificantIn(tokens, i, Math.Min(tokens.Count, i + 32))));

    /// <summary>
    /// The <c>CREATE</c> at <paramref name="i"/> is a privilege or an audited action: right behind <c>GRANT</c>, <c>REVOKE</c>,
    /// <c>AUDIT</c>, <c>NOAUDIT</c>, <c>PRIVILEGES</c> or <c>ACTIONS</c>, or behind a comma of such a statement – which was cut in
    /// two, the second part up to the next <c>/</c> line (review 3.83.0 SQL run, A7). A <c>GRANT</c> without <c>;</c> before a
    /// <c>CREATE TRIGGER</c> still ends there.
    /// </summary>
    private static bool NamesPrivilege(IReadOnlyList<SqlToken> tokens, int first, int i)
    {
        var before = i - 1;
        while (before > first && tokens[before].Kind is SqlTokenKind.Space or SqlTokenKind.Comment)
        {
            before--;
        }

        // The statement counts too: a table may be called ACTIONS, and a trigger behind it without ";" fell apart (code review R17, 4).
        return (tokens[before].IsSymbol(",") || (tokens[before].Kind == SqlTokenKind.Word && PrivilegeWords.Contains(tokens[before].Value)))
            && SignificantIn(tokens, first, i, most: 2) is [var word, ..] start
            && (GrantWords.Contains(word.Value) || ((word.IsWord("CREATE") || word.IsWord("ALTER")) && start.Count > 1 && start[1].IsWord("AUDIT")));
    }

    /// <summary>Statements that name system privileges or audited actions, besides <c>CREATE</c> and <c>ALTER AUDIT POLICY</c>.</summary>
    private static readonly HashSet<string> GrantWords = new(StringComparer.OrdinalIgnoreCase) { "GRANT", "REVOKE", "AUDIT", "NOAUDIT" };

    /// <summary>Words a system privilege or an audited action follows.</summary>
    private static readonly HashSet<string> PrivilegeWords = new([.. GrantWords, "PRIVILEGES", "ACTIONS"], StringComparer.OrdinalIgnoreCase);

    private static bool StartsLine(IReadOnlyList<SqlToken> tokens, int i) =>
        i == 0 || (tokens[i - 1].Kind == SqlTokenKind.Space && tokens[i - 1].Value.Contains('\n', StringComparison.Ordinal));

    /// <param name="most">Stops after that many: for the next two words, not the rest of the script for each <c>BEGIN</c>.</param>
    private static List<SqlToken> SignificantIn(IReadOnlyList<SqlToken> tokens, int from, int to, int most = int.MaxValue)
    {
        var significant = new List<SqlToken>();
        for (var i = from; i < to && significant.Count < most; i++)
        {
            if (tokens[i].Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment))
            {
                significant.Add(tokens[i]);
            }
        }

        return significant;
    }

    private static bool IsBlock(SqlStatementKind kind) =>
        kind is SqlStatementKind.Trigger or SqlStatementKind.SystemTrigger or SqlStatementKind.PlSqlObject or SqlStatementKind.PlSql;

    /// <summary>
    /// What Ctrl+Enter runs: the selection if it holds more than whitespace, otherwise the statement at the cursor – the
    /// one containing it (or just ending before it on the same line), else the nearest one not separated by a blank line.
    /// </summary>
    public static SqlStatement? StatementAt(string text, int selectionStart, int selectionEnd)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionEnd = Math.Clamp(selectionEnd, selectionStart, text.Length);
        if (selectionEnd > selectionStart && Split(text[selectionStart..selectionEnd]) is { Count: > 0 } selected)
        {
            // A selection of one statement runs as written; one spanning several runs its first and says so elsewhere.
            var first = selected[0];
            return first with { Start = first.Start + selectionStart };
        }

        var statements = Split(text);
        var cursor = selectionStart;
        foreach (var statement in statements)
        {
            if (cursor >= statement.Start && cursor <= statement.End)
            {
                return statement;
            }
        }

        // "SELECT 1 FROM dual;|" or the line below it: the statement just written.
        var before = statements.LastOrDefault(s => s.End <= cursor);
        if (before is not null && !BlankLine.IsMatch(text[before.End..cursor]))
        {
            return before;
        }

        var after = statements.FirstOrDefault(s => s.Start >= cursor);
        return after is not null && !BlankLine.IsMatch(text[cursor..after.Start]) ? after : null;
    }

    /// <summary>
    /// The text with its last statement ended, so that a statement appended after it stays one of its own: a <c>;</c>
    /// right after the statement's last code (before a comment that follows it), a <c>/</c> line after a block. Unchanged
    /// if it already ends at a <c>;</c> or a <c>/</c> line, or holds no statement.
    /// </summary>
    public static string Terminated(string text) => Terminated(text, LineEndOf(text, "\n"));

    private static string Terminated(string text, string newLine)
    {
        if (Split(text) is not [.., var last])
        {
            return text;
        }

        var rest = SqlTokenizer.Tokenize(text[last.End..]);
        if (rest.Any(t => t.IsSymbol(";") || (t.IsSymbol("/") && AloneOnLine(text, t with { Start = t.Start + last.End }))))
        {
            return text;
        }

        // A statement that runs into a block holds its ";" and ends only at a "/" line, as a block does.
        var code = SqlTokenizer.Significant(last.Text);
        if (IsBlock(SqlClassifier.KindOf(code)) || code.Any(t => t.IsSymbol(";")))
        {
            return text[..last.End] + newLine + "/" + text[last.End..];
        }

        var end = last.Start + code[^1].End;
        return text[..end] + ";" + text[end..];
    }

    /// <summary>
    /// The script with <paramref name="statement"/> appended after a blank line, both ended (<see cref="Terminated"/>) –
    /// what the SQL history adds; <c>Start</c> is where the statement begins. New line breaks are the script's, without
    /// any the platform's: Monaco turns inserted ones into its own, and <c>Start</c> would no longer fit (review).
    /// </summary>
    public static (string Text, int Start) Append(string script, string statement)
    {
        var newLine = LineEndOf(script, Environment.NewLine);
        var before = Terminated(script.TrimEnd(), newLine);
        var prefix = before.Length == 0 ? "" : before + newLine + newLine;
        return (prefix + Terminated(statement.Trim(), newLine) + newLine, prefix.Length);
    }

    /// <summary>
    /// The script with <paramref name="statement"/> in place of <c>[start, end)</c> – the selection, or the cursor when
    /// both are the same (a script inserted from the library, WP-77): the text before it ended (<see cref="Terminated"/>)
    /// and a blank line after it, the inserted one ended, the text after it on its own line. <c>Start</c> is where the
    /// inserted statement begins. Line breaks as in <see cref="Append"/>.
    /// </summary>
    public static (string Text, int Start) Insert(string script, int start, int end, string statement)
    {
        start = Math.Clamp(start, 0, script.Length);
        end = Math.Clamp(end, start, script.Length);
        var newLine = LineEndOf(script, Environment.NewLine);
        var before = script[..start];
        var after = script[end..];
        var prefix = before.Trim().Length == 0 ? "" : Terminated(before.TrimEnd(), newLine) + newLine + newLine;
        var suffix = after.Trim().Length == 0 ? newLine : newLine + newLine + after.TrimStart();
        return (prefix + Terminated(statement.Trim(), newLine) + suffix, prefix.Length);
    }

    /// <summary>
    /// The statement of <paramref name="script"/> with exactly the text of <paramref name="statement"/> (a result's statement
    /// taken back into the editor, WP-81): the one still where it was, else the first; null if the script no longer has it.
    /// </summary>
    public static SqlStatement? Find(string script, SqlStatement statement)
    {
        var same = Split(script).Where(s => string.Equals(s.Text, statement.Text, StringComparison.Ordinal)).ToList();
        return same.FirstOrDefault(s => s.Start == statement.Start) ?? same.FirstOrDefault();
    }

    /// <summary>
    /// Where a statement taken back into the editor goes (WP-81, review): at the cursor, but never inside a statement –
    /// <see cref="Insert"/> would end the text before the cursor and cut it in two. Inside one – also after its code with
    /// only blanks before the cursor, ahead of its <c>;</c> or <c>/</c> line (second review: that one was left on its own) –
    /// behind it: where the next statement starts, else at the end of the script. Inside a comment that belongs to no statement (on
    /// the line of a <c>;</c>) behind that one: its rest became code (code review R17, 2).
    /// </summary>
    public static int InsertionPoint(string script, int cursor)
    {
        cursor = Math.Clamp(cursor, 0, script.Length);
        var statements = Split(script);
        // A span, not a substring: each statement before the cursor would copy the script up to it (third review).
        if (statements.FirstOrDefault(s => s.Start < cursor && (cursor <= s.End || script.AsSpan(s.End, cursor - s.End).IsWhiteSpace())) is not { } inside)
        {
            return SqlTokenizer.Tokenize(script).FirstOrDefault(t => t.Kind == SqlTokenKind.Comment && t.Start < cursor && cursor < t.End) is { Length: > 0 } comment
                ? comment.End
                : cursor;
        }

        return statements.FirstOrDefault(s => s.Start >= inside.End)?.Start ?? script.Length;
    }

    private static string LineEndOf(string text, string otherwise) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n', StringComparison.Ordinal) ? "\n" : otherwise;

    /// <summary>How many statements a selection holds.</summary>
    public static int CountStatements(string text) => Split(text).Count;

    /// <summary>
    /// What "Run script" (Alt+X) runs: the statements of the selection if it holds more than whitespace, otherwise
    /// all of the text – with positions in <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<SqlStatement> StatementsIn(string text, int selectionStart, int selectionEnd)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionEnd = Math.Clamp(selectionEnd, selectionStart, text.Length);
        if (selectionEnd > selectionStart && Split(text[selectionStart..selectionEnd]) is { Count: > 0 } selected)
        {
            return selected.Select(s => s with { Start = s.Start + selectionStart }).ToList();
        }

        return Split(text);
    }

    internal static bool AloneOnLine(string text, SqlToken token)
    {
        // Only up to the next character that is no blank: a line of 100,000 characters "1/1/1/…" was copied for each "/"
        // (review 3.83.0 SQL run, A23: 2.6 s with every pause in typing).
        var before = token.Start - 1;
        while (before >= 0 && text[before] != '\n' && char.IsWhiteSpace(text[before]))
        {
            before--;
        }

        var after = token.End;
        while (after < text.Length && text[after] != '\n' && char.IsWhiteSpace(text[after]))
        {
            after++;
        }

        return (before < 0 || text[before] == '\n') && (after == text.Length || text[after] == '\n');
    }
}
