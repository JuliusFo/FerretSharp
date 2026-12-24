namespace FerretSharp.Core.Oracle;

/// <summary>Text as an SQL literal – for statements FerretSharp shows or writes into scripts, never for values it runs (those are binds).</summary>
public static class OracleLiteral
{
    /// <summary><c>'O''Brien'</c>; <c>N'…'</c> in the national character set (NCHAR, NVARCHAR2, NCLOB). Null is <c>''</c> (Oracle: NULL).</summary>
    public static string Text(string? text, bool national = false) => (national ? "N'" : "'") + Escape(text ?? "") + "'";

    /// <summary>Bytes a literal holds (<c>MAX_STRING_SIZE = STANDARD</c>); a longer one is ORA-01704.</summary>
    public const int MaxBytes = 4000;

    /// <summary>
    /// Characters of one literal of <see cref="Script"/>: SQL*Plus leaves out lines longer than 4,999 characters (older ones
    /// 2,499) with a message only, the row was missing then.
    /// </summary>
    private const int PieceLength = 1000;

    /// <summary>
    /// A text for a script that runs elsewhere (deep review 3.83.0 copy-export-restore, A1, A5, A6): line breaks and other control
    /// characters as <c>CHR(10)</c>, long text in pieces on lines of their own, beyond <see cref="MaxBytes"/> as a CLOB. SQL*Plus
    /// ends a statement at a <c>;</c> before a line break and at an empty line, inside a literal too – the rest of the value ran
    /// as commands –, and the Windows clipboard turns a line feed into two characters.
    /// </summary>
    public static string Script(string text, bool national = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= PieceLength && !text.Any(IsCode))
        {
            return Text(text, national);
        }

        var pieces = new List<string>();
        for (var i = 0; i < text.Length;)
        {
            if (IsCode(text[i]))
            {
                pieces.Add($"{(national ? "NCHR" : "CHR")}({(int)text[i]})");
                i++;
                continue;
            }

            var end = i + 1;
            while (end < text.Length && end - i < PieceLength && !IsCode(text[end]))
            {
                end++;
            }

            if (end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]))
            {
                end++;
            }

            pieces.Add(Text(text[i..end], national));
            i = end;
        }

        if (IsLong(text, national))
        {
            pieces[0] = $"{(national ? "TO_NCLOB" : "TO_CLOB")}({pieces[0]})"; // the first makes the whole a CLOB
        }

        var script = new System.Text.StringBuilder(pieces[0]);
        var line = pieces[0].Length;
        foreach (var piece in pieces.Skip(1))
        {
            if (line + piece.Length > PieceLength)
            {
                script.Append("\r\n  ");
                line = 0;
            }

            script.Append("||").Append(piece);
            line += piece.Length + 2;
        }

        return script.ToString();
    }

    /// <summary>The text does not fit one literal: <see cref="Script"/> writes a CLOB. Counted as AL32UTF8 and AL16UTF16 store it.</summary>
    public static bool IsLong(string text, bool national = false) =>
        (national ? 2L * text.Length : System.Text.Encoding.UTF8.GetByteCount(text)) > MaxBytes;

    /// <summary>A tab stays as it is; every other control character is written by its code.</summary>
    private static bool IsCode(char c) => c < ' ' && c != '\t';

    /// <summary>The text between the quotes of a literal: each <c>'</c> doubled.</summary>
    public static string Escape(string text) => text.Replace("'", "''", StringComparison.Ordinal);
}
