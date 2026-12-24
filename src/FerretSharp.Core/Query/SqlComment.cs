namespace FerretSharp.Core.Query;

/// <summary>
/// Text as an SQL line comment: every physical line starts with <c>-- </c>. A quoted name or a value may hold a line break,
/// and the rest was an executable line in a script pasted into another connection (review of R8: the INSERT script's header
/// and the bind values of "Copy as SQL", as <c>DdlScript.Render</c> since review 3.54.0, A11).
/// </summary>
public static class SqlComment
{
    /// <summary>
    /// A comment inside a statement: <c>*/</c> in a quoted name of the database would end it, and the rest of the name run
    /// (deep review 3.83.0 copy-export-restore, A11).
    /// </summary>
    public static string Block(string text) =>
        "/* " + text.ReplaceLineEndings(" ").Replace("*/", "* /", StringComparison.Ordinal) + " */";

    public static string Of(string text, string newLine) =>
        "-- " + string.Join(newLine + "-- ", text.ReplaceLineEndings("\n").Split('\n'));
}
