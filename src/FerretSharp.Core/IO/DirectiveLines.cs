using System.Text.RegularExpressions;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.IO;

/// <summary>An error in a line of a text the user writes (a script's header, an audit template); line 0 for the whole text.</summary>
public sealed record LineError(int Line, string Message)
{
    public override string ToString() => Line > 0 ? TextFormat.Format(CoreText.ErrorInLine, Line, Message) : Message;
}

/// <summary>
/// The frame of texts with directive lines (<c>-- @name value</c>): the header of a SQL script (WP-84) and an audit template
/// (WP-43). One way to split lines and one pattern for a directive – review 3.76.0 structure, A21: the pattern stood twice,
/// and audit templates split at fewer line breaks than scripts, so line numbers could disagree with the editor's.
/// </summary>
public static partial class DirectiveLines
{
    /// <summary>A name in a directive: plain (letters, digits, <c>_ $ #</c>) or in double quotes; groups <c>quoted</c> and <c>plain</c>.</summary>
    public const string Name = @"(?:""(?<quoted>[^""]+)""|(?<plain>[\p{L}\p{N}_$#]+))";

    /// <summary>The lines of <paramref name="text"/> (<see cref="Split"/>).</summary>
    public static string[] Read(string text) => Split(text).Lines;

    /// <summary>
    /// The lines of <paramref name="text"/> with their offsets – split where <see cref="string.ReplaceLineEndings()"/> splits
    /// (CR, LF, CRLF, NEL, LS, FF, PS), as the editor counts lines.
    /// </summary>
    public static ((int Start, int Length)[] Spans, string[] Lines) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<(int Start, int Length)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (IsLineBreak(text[i]))
            {
                spans.Add((start, i - start));
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
            }
        }

        spans.Add((start, text.Length - start));
        return ([.. spans], [.. spans.Select(s => text.Substring(s.Start, s.Length))]);
    }

    /// <summary>A character that ends a line (<see cref="Split"/>).</summary>
    public static bool IsLineBreak(char c) => c is '\r' or '\n' or '\f' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>A directive line: <c>-- @name</c>, optionally followed by its value.</summary>
    [GeneratedRegex(@"^\s*--\s*@(?<name>[A-Za-z][A-Za-z-]*)(\s+(?<value>.*))?\s*$")]
    public static partial Regex Directive();
}
