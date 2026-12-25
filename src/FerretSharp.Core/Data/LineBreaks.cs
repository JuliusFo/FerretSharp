namespace FerretSharp.Core.Data;

/// <summary>
/// Text from the text boxes of the page: a browser hands every line break back as LF, whatever the value had (deep review 3.84.0 write
/// path, A3: opening a cell and leaving it again turned CRLF into LF).
/// </summary>
public static class LineBreaks
{
    private static readonly System.Buffers.SearchValues<char> s_breaks = System.Buffers.SearchValues.Create("\r\n");

    /// <summary>The value has a line break: a box of one line would drop it.</summary>
    public static bool In(object? value) => value is string text && text.AsSpan().ContainsAny(s_breaks);

    /// <summary>
    /// <paramref name="typed"/> with the line breaks of the value it was typed over: that very value if nothing else differs, CRLF
    /// throughout if it had only those. Breaks of both kinds in an edited text stay as the browser gives them.
    /// </summary>
    public static string Keep(string? before, string typed)
    {
        ArgumentNullException.ThrowIfNull(typed);
        if (before is null || !before.Contains('\r', StringComparison.Ordinal))
        {
            return typed;
        }

        var text = Lf(typed);
        if (text == Lf(before))
        {
            return before;
        }

        return Lf(before).Replace("\n", "\r\n", StringComparison.Ordinal) == before ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : typed;
    }

    /// <summary>As a text box does it: CRLF and a lone CR become LF, nothing else is a line break there.</summary>
    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
