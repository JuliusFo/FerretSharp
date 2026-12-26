using FerretSharp.Core.Resources;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace FerretSharp.Core.ClrModel;

/// <summary>One file a change writes: a changed one with the hash it was read with, or a new one.</summary>
/// <param name="Relative">Its path below the work clone, as shown.</param>
/// <param name="Original">The file as read; null for a new file.</param>
/// <param name="Format">How it is written (for a changed file the one it has).</param>
public sealed record FileChange(string Path, string Relative, CodeFile? Original, string NewText, CodeFileFormat Format)
{
    private IReadOnlyList<DiffHunk>? _diff;

    public bool IsNew => Original is null;

    /// <summary>The changed lines with some around them.</summary>
    public IReadOnlyList<DiffHunk> Diff => _diff ??= LineDiff.Of(Original?.Text, NewText);
}

/// <summary>
/// What a designer change comes to in the C# project (WP-41, ADR 0050): the files with their new text, notes on what is
/// left to do by hand, and problems that keep anything from being written.
/// </summary>
/// <param name="Root">The work clone the paths lie below.</param>
public sealed record CodeChangePlan(string Root, IReadOnlyList<FileChange> Files, IReadOnlyList<string> Notes, IReadOnlyList<string> Problems)
{
    /// <summary>For a new entity: the folders it and its configuration can go to, and the ones chosen.</summary>
    public NewEntityPlaces? Places { get; init; }

    /// <summary>Something to write and nothing against it.</summary>
    public bool CanWrite => Files.Count > 0 && Problems.Count == 0;
}

/// <summary>
/// Folders (relative to the work clone) that hold entity classes and configuration classes, most used first, with the one
/// each new file goes to (WP-41: the most used, or the one the user chose).
/// </summary>
public sealed record NewEntityPlaces(IReadOnlyList<string> EntityFolders, string EntityFolder, IReadOnlyList<string> ConfigurationFolders, string ConfigurationFolder);

/// <summary>
/// The text changes collected for the files of a plan: insertions and removals at positions of the text as read. A change
/// keeps everything else of the file as it is – Roslyn finds the places, the text around them is not printed anew.
/// </summary>
internal sealed class FileEdits(string root)
{
    private readonly Dictionary<ScannedFile, List<TextChange>> _changes = [];

    /// <summary>Whole lines that go (<see cref="RemoveLines"/>); the blank lines around them are settled when all changes are known.</summary>
    private readonly Dictionary<ScannedFile, List<TextSpan>> _lines = [];

    /// <summary>Nodes that go and share their line with another member or statement (<see cref="RemoveLines"/>), settled then too.</summary>
    private readonly Dictionary<ScannedFile, List<TextSpan>> _shared = [];
    private readonly List<FileChange> _created = [];

    public string Root => root;

    public void Insert(ScannedFile file, int position, string text) => Add(file, new TextChange(new TextSpan(position, 0), text));

    /// <summary>As <see cref="Insert"/>, but the same text at the same place only once (a <c>using</c> two changes need).</summary>
    public void InsertOnce(ScannedFile file, int position, string text)
    {
        if (!_changes.TryGetValue(file, out var changes) || !changes.Contains(new TextChange(new TextSpan(position, 0), text)))
        {
            Insert(file, position, text);
        }
    }

    /// <summary>
    /// <paramref name="line"/> on a line of its own below <paramref name="node"/>, indented like it – or right behind it where more
    /// follows on its line: "after the line" was outside the class or lambda whose brace closes there (deep review 3.84.0
    /// code-write, GW-2).
    /// </summary>
    public void InsertAfter(ScannedFile file, SyntaxNode node, string line)
    {
        var text = file.File.Text;
        InsertLine(file, node.Span.End, IndentAt(text, node.SpanStart), line);
    }

    /// <summary>
    /// A property below <paramref name="after"/>, with a blank line between if most <paramref name="siblings"/> have one (seen in the app:
    /// it stuck to the one above in a file with blank lines throughout).
    /// </summary>
    public void InsertProperty(ScannedFile file, SyntaxNode after, IReadOnlyList<SyntaxNode> siblings, string line)
    {
        var text = file.File.Text;
        var gaps = siblings.Zip(siblings.Skip(1), (a, b) => text[a.Span.End..b.SpanStart].Split('\n')).ToList();
        var blank = gaps.Count(g => g.Length > 2 && g[1..^1].Any(string.IsNullOrWhiteSpace)) * 2 > gaps.Count && NextLine(text, after.Span.End) is not null;
        InsertLine(file, after.Span.End, IndentAt(text, after.SpanStart), line, blank);
    }

    /// <summary><paramref name="line"/> as the first one behind an opening brace, one level deeper than <paramref name="owner"/>.</summary>
    public void InsertInto(ScannedFile file, SyntaxToken openBrace, SyntaxNode owner, string line) =>
        InsertLine(file, openBrace.Span.End, IndentAt(file.File.Text, owner.SpanStart) + file.File.Format.Indent, line);

    private void InsertLine(ScannedFile file, int behind, string indent, string line, bool blankAbove = false)
    {
        if (NextLine(file.File.Text, behind) is { } next)
        {
            Insert(file, next, (blankAbove ? file.File.Format.NewLine : "") + indent + line + file.File.Format.NewLine);
        }
        else
        {
            Insert(file, behind, " " + line);
        }
    }

    /// <summary>
    /// Where the next line starts if only blanks and comments follow <paramref name="position"/> – past the end of a comment over
    /// several lines, which would take a new line in; null if code follows, or the text ends.
    /// </summary>
    private static int? NextLine(string text, int position)
    {
        for (var at = position; at < text.Length;)
        {
            if (text[at] == '\n')
            {
                return at + 1;
            }

            if (string.CompareOrdinal(text, at, "//", 0, 2) == 0)
            {
                var end = text.IndexOf('\n', at);
                return end < 0 ? null : end + 1;
            }

            if (string.CompareOrdinal(text, at, "/*", 0, 2) == 0 && text.IndexOf("*/", at + 2, StringComparison.Ordinal) is >= 0 and var close)
            {
                at = close + 2;
            }
            else if (char.IsWhiteSpace(text[at]))
            {
                at++;
            }
            else
            {
                return null;
            }
        }

        return null;
    }

    public void Replace(ScannedFile file, TextSpan span, string text) => Add(file, new TextChange(span, text));

    public void Remove(ScannedFile file, TextSpan span) => Add(file, new TextChange(span, ""));

    /// <summary>
    /// Removes the lines of a node: from the start of its first line – with comments right above it – to the end of its last
    /// line. A blank line left on both sides goes with it, so no double blank line stays (<see cref="LineRemovals"/>).
    /// </summary>
    public void RemoveLines(ScannedFile file, SyntaxNode node)
    {
        var text = file.File.Text;
        var lineEnd = LineEnd(text, node.Span.End);
        var rest = text[node.Span.End..lineEnd].Trim();
        if (text[LineStart(text, node.SpanStart)..node.SpanStart].Trim().Length > 0 || (rest.Length > 0 && !rest.StartsWith("//", StringComparison.Ordinal)))
        {
            Of(_shared, file).Add(node.Span);
            return;
        }

        Of(_lines, file).Add(TextSpan.FromBounds(WithCommentsAbove(text, node.SpanStart), lineEnd));
    }

    /// <summary>The start of the line of <paramref name="position"/>, or of the first comment line right above it.</summary>
    private static int WithCommentsAbove(string text, int position)
    {
        var start = LineStart(text, position);
        while (start > 0)
        {
            var above = LineStart(text, start - 1);
            var line = text[above..start].Trim();
            if (!line.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }

            start = above;
        }

        return start;
    }

    private static List<T> Of<T>(Dictionary<ScannedFile, List<T>> byFile, ScannedFile file)
    {
        if (!byFile.TryGetValue(file, out var list))
        {
            byFile[file] = list = [];
        }

        return list;
    }

    /// <summary>
    /// The removed nodes that share their line: only the node goes, with the spaces after it – at the end of the line with those
    /// before it (review WP-41). Neighbours on one line go as one: both took the spaces between them, which overlapped, and nothing
    /// of the plan could be written; if nothing else is left there, the whole line goes (code review of R22, finding 6).
    /// </summary>
    private static (List<TextSpan> Lines, List<TextChange> Parts) SharedRemovals(string text, List<TextSpan> nodes, List<TextChange> others)
    {
        var blocks = new List<TextSpan>();
        foreach (var span in nodes.OrderBy(n => n.Start))
        {
            if (blocks is [.., var last] && (span.Start < last.End
                                             || text.AsSpan(last.End, span.Start - last.End).Trim(" \t").IsEmpty
                                             && !others.Any(o => o.Span.Length == 0 && o.Span.Start >= last.End && o.Span.Start <= span.Start)))
            {
                blocks[^1] = TextSpan.FromBounds(last.Start, Math.Max(last.End, span.End));
            }
            else
            {
                blocks.Add(span);
            }
        }

        var lines = new List<TextSpan>();
        var parts = new List<TextChange>();
        foreach (var block in blocks)
        {
            var (from, to) = (block.Start, block.End);
            var lineEnd = LineEnd(text, to);
            var rest = text[to..lineEnd].Trim();
            if (text[LineStart(text, from)..from].Trim().Length == 0 && (rest.Length == 0 || rest.StartsWith("//", StringComparison.Ordinal)))
            {
                lines.Add(TextSpan.FromBounds(WithCommentsAbove(text, from), lineEnd));
                continue;
            }

            if (rest.Length == 0)
            {
                while (from > 0 && text[from - 1] is ' ' or '\t')
                {
                    from--;
                }
            }
            else
            {
                while (to < text.Length && text[to] is ' ' or '\t')
                {
                    to++;
                }
            }

            parts.Add(new TextChange(TextSpan.FromBounds(from, to), ""));
        }

        return (lines, parts);
    }

    /// <summary>
    /// The removed lines of a file with the blank line each leaves too many. Neighbours with only blank lines between them go as
    /// one block: each took the same blank line with it, which overlapped, and nothing of the plan could be written. A new line
    /// that takes the place of a removed one keeps the blank lines around it (deep review 3.84.0 code-write, GW-1).
    /// </summary>
    private static IEnumerable<TextChange> LineRemovals(string text, List<TextSpan> lines, IReadOnlyList<TextChange> others)
    {
        bool InsertedIn(int from, int to) => others.Any(o => o.Span.Length == 0 && o.Span.Start >= from && o.Span.Start <= to);

        var blocks = new List<(int Start, int End, TextSpan Blank)>(); // Blank: the last blank lines inside it
        foreach (var span in lines.OrderBy(l => l.Start))
        {
            if (blocks is [.., var last] && (span.Start < last.End
                                             || text[last.End..span.Start].Trim().Length == 0 && !InsertedIn(last.End, span.Start)))
            {
                blocks[^1] = (last.Start, Math.Max(last.End, span.End), span.Start > last.End ? TextSpan.FromBounds(last.End, span.Start) : last.Blank);
            }
            else
            {
                blocks.Add((span.Start, span.End, default));
            }
        }

        foreach (var (first, last, blank) in blocks)
        {
            var (start, end) = (first, last);
            var above = start > 0 ? text[LineStart(text, start - 1)..start].Trim() : "{";
            var below = InsertedIn(end, end) ? "a new line" : end < text.Length ? text[end..LineEnd(text, end)].Trim() : "}";
            if (above.Length == 0 && below.Length == 0)
            {
                end = LineEnd(text, end); // a blank line below as well as above: take one of them
            }
            else if (above.Length == 0 && below.StartsWith('}'))
            {
                start = LineStart(text, start - 1); // no blank line before the closing brace
            }
            else if (blank.Length > 0 && above.Length > 0 && !above.EndsWith('{') && below.Length > 0 && !below.StartsWith('}'))
            {
                // The removed lines ended one group and began the next: what is left of the two stays apart.
                yield return new TextChange(TextSpan.FromBounds(start, blank.Start), "");
                start = blank.End;
            }

            yield return new TextChange(TextSpan.FromBounds(start, end), "");
        }
    }

    /// <summary>
    /// The changes where a new property that brings a blank line (<see cref="InsertProperty"/>) takes the place of a removed one: it keeps
    /// the lines around that one and needs none of its own – the next at the same place does.
    /// </summary>
    private static List<TextChange> InPlaceOf(List<TextSpan> removed, List<TextChange> made)
    {
        var taken = new HashSet<int>();
        return [.. made.Select(c => c.Span.Length == 0 && c.NewText is ['\n' or '\r', ..] && removed.Any(r => r.End == c.Span.Start) && taken.Add(c.Span.Start)
            ? new TextChange(c.Span, c.NewText![(c.NewText!.IndexOf('\n', StringComparison.Ordinal) + 1)..]) : c)];
    }

    /// <summary>
    /// A removed member that shares its line takes the spaces behind it with it – not where a new one goes right there: the
    /// insertion would lie inside the removal (GW-1).
    /// </summary>
    private static TextChange Shortened(string text, TextChange change, IReadOnlyList<TextChange> others) =>
        change is { Span.Length: > 0, NewText: "" }
        && others.FirstOrDefault(o => o.Span.Length == 0 && o.Span.Start > change.Span.Start && o.Span.Start < change.Span.End
                                      && text[o.Span.Start..change.Span.End].Trim().Length == 0) is { NewText: not null } inserted
            ? new TextChange(TextSpan.FromBounds(change.Span.Start, inserted.Span.Start), "")
            : change;

    /// <summary>The indentation of the line a position is on.</summary>
    public static string IndentAt(string text, int position)
    {
        var start = LineStart(text, position);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return text[start..end];
    }

    /// <summary>The position after the line break that ends the line of <paramref name="position"/>.</summary>
    public static int LineEnd(string text, int position)
    {
        var next = text.IndexOf('\n', position);
        return next < 0 ? text.Length : next + 1;
    }

    public static int LineStart(string text, int position)
    {
        var at = Math.Min(position, text.Length);
        while (at > 0 && text[at - 1] != '\n')
        {
            at--;
        }

        return at;
    }

    public void Create(FileChange file) => _created.Add(file);

    private void Add(ScannedFile file, TextChange change) => Of(_changes, file).Add(change);

    /// <summary>
    /// The files with their new text. Changes that overlap, or a text that would have more syntax errors than before, are
    /// a problem: nothing of such a plan is written (a guard against a wrong edit, not a check of the user's code).
    /// </summary>
    public (IReadOnlyList<FileChange> Files, IReadOnlyList<string> Problems) Build()
    {
        var files = new List<FileChange>();
        var problems = new List<string>();
        foreach (var file in _changes.Keys.Union(_lines.Keys).Union(_shared.Keys).OrderBy(f => f.Relative, StringComparer.Ordinal))
        {
            var made = _changes.GetValueOrDefault(file) ?? [];
            var (lines, parts) = SharedRemovals(file.File.Text, _shared.GetValueOrDefault(file) ?? [], made);
            made = InPlaceOf([.. _lines.GetValueOrDefault(file) ?? [], .. lines], made);
            var changes = made.Concat(parts).Select(c => Shortened(file.File.Text, c, made))
                .Concat(LineRemovals(file.File.Text, [.. _lines.GetValueOrDefault(file) ?? [], .. lines], made));

            // An insertion before what goes or changes at the same place; insertions there in the order they were made in.
            var ordered = changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length > 0).ToList();
            if (ordered.Zip(ordered.Skip(1)).Any(p => p.First.Span.End > p.Second.Span.Start))
            {
                problems.Add(TextFormat.Format(CodeEditText.Problem_Overlap, file.Relative));
                continue;
            }

            var text = SourceText.From(file.File.Text).WithChanges(ordered).ToString();
            if (text == file.File.Text)
            {
                continue;
            }

            var before = CodeScan.SyntaxErrors(file.Root);
            var errors = CodeScan.SyntaxErrors(CodeScan.Parse(text));
            if (errors.Count > before.Count)
            {
                problems.Add(TextFormat.Format(CodeEditText.Problem_InvalidResult, file.Relative, errors.FirstOrDefault(e => !before.Contains(e)) ?? errors[0]));
                continue;
            }

            files.Add(new FileChange(file.Path, file.Relative, file.File, text, file.File.Format));
        }

        foreach (var created in _created)
        {
            if (CodeScan.SyntaxErrors(CodeScan.Parse(created.NewText)) is [var first, ..])
            {
                problems.Add(TextFormat.Format(CodeEditText.Problem_InvalidResult, created.Relative, first));
                continue;
            }

            files.Add(created);
        }

        return (files, problems);
    }
}
