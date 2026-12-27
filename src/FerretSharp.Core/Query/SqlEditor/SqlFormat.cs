namespace FerretSharp.Core.Query;

/// <summary>How formatting writes keywords (WP-111).</summary>
public enum SqlKeywordCase
{
    /// <summary><c>SELECT … FROM</c> (default).</summary>
    Upper,

    /// <summary><c>select … from</c>.</summary>
    Lower,

    /// <summary>As they were written.</summary>
    AsWritten,
}

/// <param name="KeywordCase">How keywords, data types and built-in functions are written.</param>
/// <param name="Indent">Blanks per level: 2 or 4 (anything else counts as 4).</param>
public sealed record SqlFormatOptions(SqlKeywordCase KeywordCase = SqlKeywordCase.Upper, int Indent = 4)
{
    public static readonly SqlFormatOptions Default = new();

    /// <summary>The indent formatting uses: 2 or 4.</summary>
    public int Blanks => Indent == 2 ? 2 : 4;
}

/// <summary>
/// Formats single statements (WP-111, ADR 0070): in the app <c>sql-formatter</c> in the WebView. It gets one statement at a
/// time, never a script – no <c>;</c> between statements, no <c>/</c> lines, no header lines.
/// </summary>
public interface ISqlFormatter
{
    /// <summary>The formatted text of each statement, in the same order; null where the formatter could not read one.</summary>
    Task<IReadOnlyList<string?>> FormatAsync(IReadOnlyList<string> statements, SqlFormatOptions options, CancellationToken cancellationToken);
}

/// <summary>A piece of text replaced by formatting: <c>[Start, Start + Length)</c> of the text that was formatted.</summary>
public sealed record SqlFormatEdit(int Start, int Length, string Text);

/// <param name="Edits">In text order, not overlapping; empty when nothing changed.</param>
/// <param name="Formatted">Statements handed to the formatter and taken back (also those it left as they were).</param>
/// <param name="OtherKinds">
/// Statements of kinds that are not formatted (<see cref="SqlFormat.IsFormatted"/>): PL/SQL, <c>CALL</c>, triggers …; not
/// counted are those with nothing to lay out (<c>COMMIT</c>, <c>ALTER SESSION</c>).
/// </param>
/// <param name="Unreadable">
/// Statements left as they are because the formatter could not read them, would have changed their tokens, or would have
/// moved where the script is cut into statements.
/// </param>
/// <param name="TooLarge">Statements longer than <see cref="SqlFormat.MaxStatementLength"/>: not handed to the formatter.</param>
public sealed record SqlFormatResult(IReadOnlyList<SqlFormatEdit> Edits, int Formatted, int OtherKinds = 0, int Unreadable = 0, int TooLarge = 0)
{
    /// <summary>Statements left as they are, for whatever reason.</summary>
    public int LeftAsIs => OtherKinds + Unreadable + TooLarge;

    /// <summary>The text with the edits applied.</summary>
    public string Apply(string text) => SqlFormat.Apply(text, Edits);
}

/// <summary>
/// Formatting a script (WP-111, ADR 0070): the script is cut into its statements here (<see cref="SqlSplitter"/>), each
/// statement's code goes to an <see cref="ISqlFormatter"/> on its own, and what comes back replaces it only if its tokens
/// are the same apart from blanks and the case of words (<see cref="SameTokens"/>) and the script still cuts into the same
/// statements. Comments keep their text as written, also the lines of a block comment. Everything between the statements
/// stays as it is: the header lines of a script (WP-77/89), comments above a statement, <c>;</c>, <c>/</c> lines and blank
/// lines.
/// </summary>
public static class SqlFormat
{
    /// <summary>
    /// Longer statements are not formatted: sql-formatter runs on the WebView's UI thread and needs about a second for a
    /// megabyte (an IN list of an ORM) – the window would stand still (review WP-111; limit decided by the user 2026-12-21).
    /// </summary>
    public const int MaxStatementLength = 200_000;

    /// <summary>Parentheses and <c>CASE</c> within one another; people write a handful, a generator a few dozen.</summary>
    public const int MaxDepth = 100;

    /// <summary>
    /// The edits that format <paramref name="text"/>. With a selection (<c>[selectionStart, selectionEnd)</c> not empty)
    /// only the statements whose code it touches, each as a whole – a selection inside a string literal formats the
    /// statement around it, never the literal's text (review WP-111); without one, every statement.
    /// </summary>
    public static async Task<SqlFormatResult> FormatAsync(string text, int selectionStart, int selectionEnd, ISqlFormatter formatter,
        SqlFormatOptions options, CancellationToken cancellationToken)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionEnd = Math.Clamp(selectionEnd, selectionStart, text.Length);
        var selected = selectionEnd > selectionStart;
        var pieces = new List<SqlStatement>();
        var (otherKinds, tooLarge, tooDeep) = (0, 0, 0);
        foreach (var statement in SqlSplitter.Split(text))
        {
            var code = CodeOf(statement);
            if (selected && (code is null || code.End <= selectionStart || code.Start >= selectionEnd))
            {
                continue;
            }

            if (code is not null && IsFormatted(code.Text))
            {
                if (code.Length > MaxStatementLength)
                {
                    tooLarge++;
                }
                else if (!IsNestedSoundly(code.Text))
                {
                    tooDeep++;
                }
                else
                {
                    pieces.Add(code);
                }
            }
            else if (SqlClassifier.KindOf(statement.Text) is not (SqlStatementKind.Empty or SqlStatementKind.TransactionControl
                or SqlStatementKind.SessionControl))
            {
                otherKinds++;
            }
        }

        if (pieces.Count == 0)
        {
            return new SqlFormatResult([], 0, otherKinds, tooDeep, tooLarge);
        }

        var formatted = await formatter.FormatAsync([.. pieces.Select(p => p.Text)], options, cancellationToken);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new List<SqlFormatEdit>();
        var (taken, unreadable) = (0, tooDeep);
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (i >= formatted.Count || formatted[i] is not { } result || !SameTokens(piece.Text, result))
            {
                unreadable++;
                continue;
            }

            var laidOut = Indented(AsWritten(piece.Text, result.Trim()), LeadOf(text, piece.Start), newLine);
            if (!CutsAlone(laidOut))
            {
                unreadable++;
                continue;
            }

            taken++;
            if (!string.Equals(laidOut, piece.Text, StringComparison.Ordinal))
            {
                edits.Add(new SqlFormatEdit(piece.Start, piece.Length, laidOut));
            }
        }

        // The net under CutsAlone: if the script still cuts differently, nothing changes – one more split of the whole text,
        // never one per edit (that took minutes for a script of thousands of statements, second review WP-111).
        if (!CutsTheSame(text, edits))
        {
            (taken, unreadable, edits) = (taken - edits.Count, unreadable + edits.Count, []);
        }

        return new SqlFormatResult(edits, taken, otherKinds, unreadable, tooLarge);
    }

    /// <summary>
    /// Every parenthesis closed and nothing deeper than <see cref="MaxDepth"/>: sql-formatter tries every reading of what stays
    /// open – 400 open parentheses (418 characters, from a shared script) held the window for four seconds, 900 for twelve
    /// (review 3.83.0, A24). It could not have read them anyway.
    /// </summary>
    private static bool IsNestedSoundly(string statement)
    {
        var (open, cases) = (0, 0);
        foreach (var token in SqlTokenizer.Significant(statement))
        {
            open += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            cases += token.IsWord("CASE") ? 1 : token.IsWord("END") && cases > 0 ? -1 : 0; // END is no reserved word: also a name
            if (open < 0 || open > MaxDepth || cases > MaxDepth)
            {
                return false;
            }
        }

        return open == 0;
    }

    /// <summary>The text with the edits (in text order, not overlapping) applied.</summary>
    public static string Apply(string text, IReadOnlyList<SqlFormatEdit> edits)
    {
        var builder = new System.Text.StringBuilder(text.Length + 64);
        var at = 0;
        foreach (var edit in edits)
        {
            builder.Append(text, at, edit.Start - at).Append(edit.Text);
            at = edit.Start + edit.Length;
        }

        return builder.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// The splitter reads line starts too: <c>BEGIN</c> or <c>DECLARE</c> at the start of a line opens a block, a line of only
    /// <c>/</c> ends a statement. The formatter puts a column named <c>begin</c> at the start of a line (review WP-111) – the
    /// statement would run into the next one, also later when <c>;</c> and another statement are added behind the last
    /// one. So a laid-out statement must stay one statement with a <c>;</c> and another statement behind it.
    /// </summary>
    private static bool CutsAlone(string laidOut) => SqlSplitter.Split(laidOut + ";\nselect 1 from dual;").Count == 2;

    /// <summary>The text with the edits cuts into as many statements as before, each with the same tokens.</summary>
    private static bool CutsTheSame(string text, IReadOnlyList<SqlFormatEdit> edits)
    {
        if (edits.Count == 0)
        {
            return true;
        }

        var before = SqlSplitter.Split(text);
        var after = SqlSplitter.Split(Apply(text, edits));
        return before.Count == after.Count && before.Zip(after).All(pair => SameTokens(pair.First.Text, pair.Second.Text));
    }

    /// <summary>
    /// The formatted text with each comment as it was written (the formatter indents the lines of a block comment anew);
    /// <paramref name="formatted"/> has the same tokens as <paramref name="original"/> (<see cref="SameTokens"/>). A line
    /// comment without its <c>\r</c>: the line break after it is laid out like the others. Words whose case counts (<see cref="CaseCounts"/>)
    /// as they were written, too.
    /// </summary>
    private static string AsWritten(string original, string formatted)
    {
        var tokens = SqlTokenizer.Tokenize(original);
        var comments = new Queue<string>(tokens.Where(t => t.Kind == SqlTokenKind.Comment)
            .Select(t => t.Value.StartsWith("--", StringComparison.Ordinal) ? t.Value.TrimEnd('\r') : t.Value));
        var words = new Queue<string?>(CaseCounts(tokens));
        if (comments.Count == 0 && words.All(w => w is null))
        {
            return formatted;
        }

        var builder = new System.Text.StringBuilder(formatted.Length + 16);
        foreach (var token in SqlTokenizer.Tokenize(formatted))
        {
            if (token.Kind == SqlTokenKind.Comment)
            {
                builder.Append(comments.Dequeue());
            }
            else if (token.Kind == SqlTokenKind.Word && words.Dequeue() is { } written)
            {
                builder.Append(written);
            }
            else
            {
                builder.Append(formatted, token.Start, token.Length); // Value drops the quotes of names and the colon of binds
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Per word of the statement how it was written if Oracle reads its case, else null (measured against Oracle 23; deep review 3.84.0
    /// sql-tools, A13): inside a JSON function – <c>JSON_TABLE(… COLUMNS (name))</c> reads the key <c>name</c>, not <c>NAME</c>, and
    /// <c>JSON_OBJECT(name)</c> writes it – and a password without quotes. "Upper case" gave empty columns and another password.
    /// </summary>
    private static IEnumerable<string?> CaseCounts(IReadOnlyList<SqlToken> tokens)
    {
        var depth = 0;
        var json = 0; // the depth inside the outermost JSON function; 0 outside
        SqlToken? before = null;
        SqlToken? beforeThat = null;
        var password = false;
        foreach (var token in tokens.Where(t => t.Kind is not (SqlTokenKind.Space or SqlTokenKind.Comment)))
        {
            if (token.IsSymbol("("))
            {
                depth++;
                if (json == 0 && before is { Kind: SqlTokenKind.Word } function
                    && (function.Value.StartsWith("JSON", StringComparison.OrdinalIgnoreCase) || function.IsWord("COLUMNS"))) // t NESTED doc COLUMNS (name)
                {
                    json = depth;
                }
            }
            else if (token.IsSymbol(")"))
            {
                json = json == depth ? 0 : json;
                depth--;
            }
            else if (token.Kind == SqlTokenKind.Word)
            {
                // IDENTIFIED BY new [REPLACE old]
                var secret = before?.IsWord("BY") == true && beforeThat?.IsWord("IDENTIFIED") == true || password && before?.IsWord("REPLACE") == true;
                password = secret || password && token.IsWord("REPLACE");
                yield return json > 0 || secret ? token.Value : null;
            }

            (beforeThat, before) = (before, token);
        }
    }

    /// <summary>
    /// Kinds that are formatted: queries, DML and DDL without a PL/SQL body. PL/SQL blocks, <c>CALL</c>, PL/SQL objects and
    /// triggers stay as they are – <c>sql-formatter</c> lays them out badly (WP-111). So does a statement holding a
    /// <c>;</c>: one that runs into a block (<see cref="SqlStatementInfo.RunsIntoBlock"/>).
    /// </summary>
    public static bool IsFormatted(string statement)
    {
        var tokens = SqlTokenizer.Significant(statement);
        return tokens.Count > 0 && !tokens.Any(t => t.IsSymbol(";"))
            && SqlClassifier.KindOf(tokens) is SqlStatementKind.Query or SqlStatementKind.Insert or SqlStatementKind.Update
                or SqlStatementKind.Delete or SqlStatementKind.Merge or SqlStatementKind.Ddl;
    }

    /// <summary>
    /// The same statement apart from blanks: the tokens without spaces are the same, words compared without case (an
    /// unquoted name is upper case to Oracle anyway; where it is not, <see cref="AsWritten"/> puts the case back), comments line by line without the blanks at either end (the formatter
    /// indents the lines of a block comment anew); string literals, quoted names, binds, numbers and symbols exactly. A
    /// formatter that joined a line comment with the code after it, or split <c>&lt;&gt;</c>, fails here.
    /// </summary>
    public static bool SameTokens(string before, string after)
    {
        var a = SqlTokenizer.Tokenize(before).Where(t => t.Kind != SqlTokenKind.Space).ToList();
        var b = SqlTokenizer.Tokenize(after).Where(t => t.Kind != SqlTokenKind.Space).ToList();
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Kind != b[i].Kind || !Same(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Same(SqlToken a, SqlToken b) => a.Kind switch
    {
        SqlTokenKind.Word => string.Equals(a.Value, b.Value, StringComparison.OrdinalIgnoreCase),
        SqlTokenKind.Comment => string.Equals(CommentLines(a.Value), CommentLines(b.Value), StringComparison.Ordinal),
        _ => string.Equals(a.Value, b.Value, StringComparison.Ordinal),
    };

    private static string CommentLines(string comment) =>
        string.Join('\n', comment.Split('\n').Select(line => line.Trim()));

    /// <summary>The statement from its first to its last code token: comments above it and after it stay outside.</summary>
    private static SqlStatement? CodeOf(SqlStatement statement)
    {
        var code = SqlTokenizer.Significant(statement.Text);
        if (code.Count == 0)
        {
            return null;
        }

        var start = code[0].Start;
        var end = code[^1].End;
        return new SqlStatement(statement.Start + start, end - start, statement.Text[start..end]);
    }

    /// <summary>The blanks before the statement on its first line, if nothing else stands there; its other lines get them too.</summary>
    private static string LeadOf(string text, int start)
    {
        var lineStart = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
        var lead = text[lineStart..start];
        return lead.AsSpan().IsWhiteSpace() ? lead : "";
    }

    /// <summary>
    /// The formatter's line breaks as the script's (<paramref name="newLine"/>), blanks at line ends dropped and
    /// <paramref name="lead"/> before each further line – only between tokens: a line break inside a string literal, a
    /// quoted name or a comment stays exactly as it is (it is part of the value).
    /// </summary>
    private static string Indented(string formatted, string lead, string newLine)
    {
        var builder = new System.Text.StringBuilder(formatted.Length + 64);
        foreach (var token in SqlTokenizer.Tokenize(formatted))
        {
            var written = formatted.AsSpan(token.Start, token.Length);
            if (token.Kind != SqlTokenKind.Space || !written.Contains('\n'))
            {
                builder.Append(written);
                continue;
            }

            for (var i = written.Count('\n'); i > 0; i--)
            {
                builder.Append(newLine);
            }

            builder.Append(lead).Append(written[(written.LastIndexOf('\n') + 1)..]);
        }

        return builder.ToString();
    }
}
