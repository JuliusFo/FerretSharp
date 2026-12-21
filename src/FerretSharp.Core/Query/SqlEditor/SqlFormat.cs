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
/// <param name="LeftAsIs">
/// Statements left as they are: PL/SQL and other kinds that are not formatted (<see cref="SqlFormat.IsFormatted"/>), those the
/// formatter could not read, and those whose tokens it would have changed.
/// </param>
public sealed record SqlFormatResult(IReadOnlyList<SqlFormatEdit> Edits, int Formatted, int LeftAsIs)
{
    public static readonly SqlFormatResult Nothing = new([], 0, 0);

    /// <summary>The text with the edits applied.</summary>
    public string Apply(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length + 64);
        var at = 0;
        foreach (var edit in Edits)
        {
            builder.Append(text, at, edit.Start - at).Append(edit.Text);
            at = edit.Start + edit.Length;
        }

        return builder.Append(text, at, text.Length - at).ToString();
    }
}

/// <summary>
/// Formatting a script (WP-111, ADR 0070): the script is cut into its statements here (<see cref="SqlSplitter"/>), each
/// statement's code goes to an <see cref="ISqlFormatter"/> on its own, and what comes back replaces it only if its tokens
/// are the same apart from blanks and the case of words (<see cref="SameTokens"/>). Everything between the statements stays
/// as it is: the header lines of a script (WP-77/89), comments above a statement, <c>;</c>, <c>/</c> lines and blank lines.
/// </summary>
public static class SqlFormat
{
    /// <summary>
    /// The edits that format <paramref name="text"/> – only the selection <c>[selectionStart, selectionEnd)</c> if it holds
    /// more than blanks, taken as a script of its own; offsets are those of <paramref name="text"/>.
    /// </summary>
    public static async Task<SqlFormatResult> FormatAsync(string text, int selectionStart, int selectionEnd, ISqlFormatter formatter,
        SqlFormatOptions options, CancellationToken cancellationToken)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionEnd = Math.Clamp(selectionEnd, selectionStart, text.Length);
        var offset = 0;
        if (selectionEnd > selectionStart && !text.AsSpan(selectionStart, selectionEnd - selectionStart).IsWhiteSpace())
        {
            offset = selectionStart;
            text = text[selectionStart..selectionEnd];
        }

        var statements = SqlSplitter.Split(text);
        var pieces = new List<SqlStatement>();
        var leftAsIs = 0;
        foreach (var statement in statements)
        {
            if (CodeOf(statement) is { } code && IsFormatted(code.Text))
            {
                pieces.Add(code);
            }
            else if (SqlClassifier.KindOf(statement.Text) != SqlStatementKind.Empty)
            {
                leftAsIs++;
            }
        }

        if (pieces.Count == 0)
        {
            return new SqlFormatResult([], 0, leftAsIs);
        }

        var formatted = await formatter.FormatAsync([.. pieces.Select(p => p.Text)], options, cancellationToken);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new List<SqlFormatEdit>();
        var taken = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (i >= formatted.Count || formatted[i] is not { } result || !SameTokens(piece.Text, result))
            {
                leftAsIs++;
                continue;
            }

            taken++;
            var laidOut = Indented(result.Trim(), LeadOf(text, piece.Start), newLine);
            if (!string.Equals(laidOut, piece.Text, StringComparison.Ordinal))
            {
                edits.Add(new SqlFormatEdit(piece.Start + offset, piece.Length, laidOut));
            }
        }

        return new SqlFormatResult(edits, taken, leftAsIs);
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
    /// unquoted name is upper case to Oracle anyway), comments line by line without the blanks at either end (the formatter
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
