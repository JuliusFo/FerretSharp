using System.Text;
using FerretSharp.Core.IO;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Audit;

/// <summary>How the audit table takes over the base table's columns (<c>-- @base-columns as-base|nullable</c>).</summary>
public enum AuditBaseColumns
{
    /// <summary>NOT NULL as in the base table.</summary>
    AsBase,

    /// <summary>Always nullable.</summary>
    Nullable,
}

/// <summary>The names an audit template gives a base table's audit table and trigger, both in the base table's schema.</summary>
/// <param name="Trigger">Name of the trigger (exact dictionary name); its owner is the owner of <see cref="AuditTable"/>.</param>
public sealed record AuditNames(TableRef AuditTable, string Trigger)
{
    /// <summary>Why a name cannot be used (empty, too long, double quotes, the base table itself); empty if both are fine.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>The audit table as the template wants it.</summary>
/// <param name="Columns">The template's columns before the base columns, the base columns, the template's after them;
/// positions 1..n, comments set (the template's, the base table's).</param>
/// <param name="Comment">Table comment from <c>@table-comment</c>; null without it.</param>
/// <param name="Warnings">Base columns left out (LONG).</param>
public sealed record AuditTableShape(TableRef Table, IReadOnlyList<ColumnInfo> Columns, string? Comment, IReadOnlyList<string> Warnings)
{
    /// <summary>Why the table cannot be created like this (names, a column in both the template and the base table).</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <param name="Name">Exact dictionary name of the trigger, in the schema <paramref name="Owner"/>.</param>
/// <param name="Sql"><c>CREATE OR REPLACE TRIGGER …</c> as the template writes it, ending with its <c>END;</c> (no <c>/</c> line).</param>
/// <param name="Columns">The base columns the trigger's loops name, in table order – what <c>ALL_TRIGGER_COLS</c> lists for an up-to-date trigger.</param>
/// <param name="Warnings">Base columns left out (LONG, not comparable), loops without columns.</param>
public sealed record AuditTrigger(string Owner, string Name, string Sql, IReadOnlyList<string> Columns, IReadOnlyList<string> Warnings)
{
    /// <summary>Why the trigger cannot be created like this (names).</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

/// <summary>
/// The template's column telling what wrote an audit row (<c>-- @action</c>, WP-63) and the values standing for insert,
/// update and delete; a value the template does not give is null.
/// </summary>
public sealed record AuditAction(string Column, string? Insert, string? Update, string? Delete)
{
    /// <summary>What a value of <see cref="Column"/> stands for: compared as text without trailing blanks (CHAR); null for another value.</summary>
    public AuditActionKind? KindOf(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.TrimEnd();
        return text == Insert ? AuditActionKind.Insert
            : text == Update ? AuditActionKind.Update
            : text == Delete ? AuditActionKind.Delete
            : null;
    }
}

public enum AuditActionKind
{
    Insert,
    Update,
    Delete,
}

/// <summary>The template has errors; <see cref="Errors"/> lists them with their lines, the message too.</summary>
public sealed class AuditTemplateException(IReadOnlyList<LineError> errors)
    : Exception(AuditText.TemplateHasErrors + "\n" + string.Join("\n", errors))
{
    public IReadOnlyList<LineError> Errors { get; } = errors;
}

/// <summary>
/// A parsed audit template (WP-26, <c>docs/audit-templates.md</c>): turns a base table and its columns into the audit table
/// as it should be and the trigger that fills it. Pure text work – what exists in the database and what has to change is
/// the caller's business.
/// </summary>
public sealed record AuditTemplate
{
    internal AuditTemplate(
        string text,
        IReadOnlyList<PatternPart> auditTable,
        IReadOnlyList<PatternPart> trigger,
        IReadOnlyList<PatternPart>? tableComment,
        IReadOnlyList<ColumnInfo> columnsBefore,
        AuditBaseColumns baseColumns,
        IReadOnlyList<ColumnInfo> columnsAfter,
        IReadOnlyList<PatternPart> triggerSource)
    {
        Text = text;
        AuditTablePattern = auditTable;
        TriggerPattern = trigger;
        TableCommentPattern = tableComment;
        ColumnsBefore = columnsBefore;
        BaseColumns = baseColumns;
        ColumnsAfter = columnsAfter;
        TriggerSource = triggerSource;
    }

    /// <summary>The template as read.</summary>
    public string Text { get; }

    /// <summary>The template's own columns before the base columns (positions 0, no owner of their own).</summary>
    public IReadOnlyList<ColumnInfo> ColumnsBefore { get; }

    /// <summary>How base columns are taken over.</summary>
    public AuditBaseColumns BaseColumns { get; }

    /// <summary>The template's own columns after the base columns.</summary>
    public IReadOnlyList<ColumnInfo> ColumnsAfter { get; }

    /// <summary>
    /// The template's own column ordering the versions of a row, oldest first (<c>-- @version-order</c>, WP-63); null without
    /// the directive – changed values are then not highlighted.
    /// </summary>
    public string? VersionOrder { get; init; }

    /// <summary>The column telling insert, update and delete apart (<c>-- @action</c>, WP-63); null without the directive.</summary>
    public AuditAction? Action { get; init; }

    /// <summary>Whether <paramref name="column"/> is one of the template's own columns, not a copy of a base column.</summary>
    public bool IsOwnColumn(string column) =>
        ColumnsBefore.Any(c => c.Name == column) || ColumnsAfter.Any(c => c.Name == column);

    /// <summary>
    /// Earlier comments of the template's own columns that an existing audit column may keep (only the built-in template
    /// has any): bringing it up to date leaves such a comment as it is instead of counting it as a change.
    /// </summary>
    internal IReadOnlyCollection<(string Column, string Comment)> FormerComments { get; init; } = [];

    /// <summary>Whether <paramref name="comment"/> on the audit column <paramref name="column"/> is one the template accepts besides its own.</summary>
    internal bool KeepsComment(string column, string? comment) =>
        comment is not null && IsOwnColumn(column) && FormerComments.Contains((column, comment));

    internal IReadOnlyList<PatternPart> AuditTablePattern { get; }

    internal IReadOnlyList<PatternPart> TriggerPattern { get; }

    internal IReadOnlyList<PatternPart>? TableCommentPattern { get; }

    internal IReadOnlyList<PatternPart> TriggerSource { get; }

    /// <summary>Audit table and trigger name for <paramref name="table"/>, in its schema.</summary>
    public AuditNames NamesFor(TableRef table)
    {
        var auditTable = AuditPattern.Render(AuditTablePattern, (p, _) => Plain(p, table, null, null), _ => []);
        var trigger = AuditPattern.Render(TriggerPattern, (p, _) => Plain(p, table, auditTable, null), _ => []);
        var problems = new List<string>();
        CheckName(auditTable, "audit-table", problems);
        CheckName(trigger, "trigger", problems);
        if (auditTable == table.Name)
        {
            problems.Add(TextFormat.Format(AuditText.AuditTableIsBaseTable, table.Name));
        }

        return new AuditNames(new TableRef(table.Owner, auditTable), trigger) { Problems = problems };
    }

    /// <summary>
    /// The audit table for <paramref name="table"/> with <paramref name="baseColumns"/> (dictionary order): the template's
    /// columns around copies of the base columns. A copy keeps name, type and comment; NOT NULL only with
    /// <see cref="AuditBaseColumns.AsBase"/>; never a default or identity (an audit row is a copy, not a new row); a virtual
    /// column becomes an ordinary column of its type (the trigger stores the value it had). LONG columns are left out.
    /// </summary>
    public AuditTableShape TableFor(TableRef table, IReadOnlyList<ColumnInfo> baseColumns)
    {
        var names = NamesFor(table);
        var warnings = LongWarnings(baseColumns);
        var copies = Usable(baseColumns).Select(c => new ColumnInfo(
            c.Name, c.DataType, c.Length, c.CharSemantics, c.Precision, c.Scale,
            Nullable: BaseColumns == AuditBaseColumns.Nullable || c.Nullable,
            IsIdentity: false, Default: null, Position: 0, Comment: c.Comment)).ToList();

        var problems = names.Problems.ToList();
        var own = ColumnsBefore.Concat(ColumnsAfter).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(copies.Where(c => own.Contains(c.Name)).Select(c => TextFormat.Format(AuditText.ColumnClash, c.Name, table.Name)));
        // While a name is typed in the designer it may be another column's for a moment (review 3.83.0 schema-compare-audit, A1).
        problems.AddRange(copies.GroupBy(c => c.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => TextFormat.Format(AuditText.ColumnTwice, g.Key, table.Name)));

        var columns = ColumnsBefore.Concat(copies).Concat(ColumnsAfter).Select((c, i) => c with { Position = i + 1 }).ToList();
        var comment = TableCommentPattern is null
            ? null
            : AuditPattern.Render(TableCommentPattern, (p, _) => Plain(p, table, names.AuditTable.Name, names.Trigger), _ => []);
        return new AuditTableShape(names.AuditTable, columns, comment, warnings) { Problems = problems };
    }

    /// <summary>
    /// The trigger for <paramref name="table"/> with <paramref name="baseColumns"/>. Names in the source are written as
    /// identifiers: plain where Oracle reads them as written, quoted exactly otherwise; <c>{table}</c>,
    /// <c>{audit_table}</c> and <c>{trigger}</c> with their owner, so the trigger lands in the base table's schema whatever
    /// the session's current schema.
    /// </summary>
    public AuditTrigger TriggerFor(TableRef table, IReadOnlyList<ColumnInfo> baseColumns)
    {
        var names = NamesFor(table);
        var usable = Usable(baseColumns);
        var warnings = LongWarnings(baseColumns);
        var loops = AuditPattern.Loops(TriggerSource).ToList();

        // Two times of the same instant in other zones are equal to <> (measured, A29). Where the template looks at what cannot be
        // compared, they go there; a template without such a loop keeps them, or their changes would show nowhere.
        var zonesApart = loops.Any(l => l.Filter == AuditLoopFilter.Incomparable);
        bool Comparable(ColumnInfo c) => OracleTypes.IsComparable(c.DataType) && !(zonesApart && OracleTypes.HasTimeZone(c.DataType));
        IReadOnlyList<ColumnInfo> ColumnsOf(LoopPart loop) => loop.Filter switch
        {
            AuditLoopFilter.Comparable => usable.Where(Comparable).ToList(),
            AuditLoopFilter.Incomparable => usable.Where(c => !Comparable(c)).ToList(),
            AuditLoopFilter.Text => usable.Where(c => OracleTypes.IsCharacter(c.DataType) && c.Length <= MaxSortedText).ToList(),
            _ => usable,
        };

        foreach (var loop in loops)
        {
            var columns = ColumnsOf(loop);

            // Most tables have no LOB, some no text: an empty loop over those is the normal case.
            if (columns.Count == 0 && loop.Filter is not (AuditLoopFilter.Incomparable or AuditLoopFilter.Text))
            {
                warnings.Add(TextFormat.Format(AuditText.LoopEmpty, loop.Line));
            }

            // Skipped columns matter only if no other loop looks at them (UPDATING('{name}')).
            if (loop.Filter == AuditLoopFilter.Comparable && !zonesApart
                && usable.Where(c => !Comparable(c)).Select(c => c.Name).ToList() is { Count: > 0 } skipped)
            {
                warnings.Add(TextFormat.Format(AuditText.NotComparable, loop.Line, string.Join(", ", skipped)));
            }
        }

        string Value(AuditPlaceholder placeholder, ColumnInfo? column) => placeholder switch
        {
            AuditPlaceholder.Table => Qualified(table.Owner, table.Name),
            AuditPlaceholder.AuditTable => Qualified(table.Owner, names.AuditTable.Name),
            AuditPlaceholder.Trigger => Qualified(table.Owner, names.Trigger),
            AuditPlaceholder.Owner => Identifier(table.Owner),
            AuditPlaceholder.Column => Identifier(column!.Name),
            AuditPlaceholder.Type => OracleTypes.DdlType(column!),
            AuditPlaceholder.TableName => OracleLiteral.Escape(table.Name),
            AuditPlaceholder.Name => OracleLiteral.Escape(column!.Name), // the template writes the quotes
            _ => throw new ArgumentOutOfRangeException(nameof(placeholder)),
        };

        var sql = AuditPattern.Render(TriggerSource, Value, ColumnsOf);

        // What ALL_TRIGGER_COLS will list, read from the trigger itself: guessed from ":new." in the template, one with REFERENCING
        // looked outdated for ever, whatever was written (review 3.83.0 schema-compare-audit, A28).
        var used = TriggerDdl.ColumnsOf(sql);
        return new AuditTrigger(
            table.Owner, names.Trigger, sql, usable.Where(c => used.Contains(c.Name)).Select(c => c.Name).ToList(), warnings.Distinct().ToList())
        {
            Problems =
            [
                .. names.Problems,
                // In a "--" comment of the template the rest of such a name would be PL/SQL of the trigger (review 3.83.0 table-design, A41).
                .. usable.Where(c => c.Name.Any(char.IsControl)).Select(c => TextFormat.Format(AuditText.ColumnNameControl, c.Name.ReplaceLineEndings(" "))),
                .. new[] { table.Owner, table.Name, names.AuditTable.Name, names.Trigger }.Concat(usable.Select(c => c.DataType)).Where(n => n.Any(char.IsControl)).Distinct()
                    .Select(n => TextFormat.Format(AuditText.NameControl, n.ReplaceLineEndings(" "))),
                .. QuotesInLiterals(table, names).Select(n => TextFormat.Format(AuditText.NameInLiteral, n, AuditPattern.Written("table_name"))),
                .. SourceProblems(sql, table.Owner, names.Trigger),
            ],
        };
    }

    /// <summary>The longest text a <c>text</c> loop compares: NLSSORT returns at most 32767 bytes.</summary>
    private const int MaxSortedText = 4000;

    /// <summary>
    /// Names with a <c>'</c> whose placeholder the template puts into a string literal: <c>'{table}'</c> ends inside of
    /// <c>"O'NEIL"</c>, and the rest is code (review 3.83.0 schema-compare-audit, A32). <c>{table_name}</c> and <c>{name}</c> double it.
    /// </summary>
    private IEnumerable<string> QuotesInLiterals(TableRef table, AuditNames names)
    {
        var named = new Dictionary<AuditPlaceholder, string>
        {
            [AuditPlaceholder.Table] = table.Name, [AuditPlaceholder.Owner] = table.Owner, [AuditPlaceholder.AuditTable] = names.AuditTable.Name, [AuditPlaceholder.Trigger] = names.Trigger,
        };
        if (!named.Values.Any(n => n.Contains('\'', StringComparison.Ordinal)))
        {
            return [];
        }

        // Each placeholder as a word of its own: where it lands in a literal, the literal holds that word.
        var marked = AuditPattern.Render(TriggerSource, (p, _) => $"FS_{p}_FS", _ => []);
        var literals = SqlTokenizer.Tokenize(marked).Where(t => t.Kind == SqlTokenKind.Text).Select(t => marked.Substring(t.Start, t.Length)).ToList();
        return named.Where(n => n.Value.Contains('\'', StringComparison.Ordinal) && literals.Any(l => l.Contains($"FS_{n.Key}_FS", StringComparison.Ordinal))).Select(n => n.Value).Distinct();
    }

    /// <summary>
    /// The trigger source must pass the schema path as one trigger statement and create the trigger @trigger names –
    /// otherwise it fails only when it runs, or FerretSharp never finds the trigger again (R5 review).
    /// </summary>
    private static IEnumerable<string> SourceProblems(string sql, string owner, string trigger)
    {
        if (SqlScript.DdlRejection(sql) is { } refused)
        {
            yield return TextFormat.Format(AuditText.TriggerSourceRefused, refused);
        }
        else if (TriggerDdl.NameOf(sql) is { } created && ((created.Owner ?? owner) != owner || created.Name != trigger))
        {
            yield return TextFormat.Format(AuditText.TriggerNameDiffers, created.Owner is null ? created.Name : $"{created.Owner}.{created.Name}", $"{owner}.{trigger}");
        }
    }

    /// <summary>The base columns a trigger can see, in table order: all but LONG and LONG RAW.</summary>
    private static List<ColumnInfo> Usable(IReadOnlyList<ColumnInfo> baseColumns) =>
        baseColumns.OrderBy(c => c.Position).Where(c => !OracleTypes.IsLong(c.DataType)).ToList();

    private static List<string> LongWarnings(IReadOnlyList<ColumnInfo> baseColumns) =>
        baseColumns.Where(c => OracleTypes.IsLong(c.DataType)).Select(c => TextFormat.Format(AuditText.LongLeftOut, c.Name, c.DataType)).ToList();

    /// <summary>Placeholders of the directives: the plain dictionary names.</summary>
    private static string Plain(AuditPlaceholder placeholder, TableRef table, string? auditTable, string? trigger) => placeholder switch
    {
        AuditPlaceholder.Table => table.Name,
        AuditPlaceholder.Owner => table.Owner,
        AuditPlaceholder.AuditTable => auditTable ?? throw new InvalidOperationException("{audit_table} is not available here."),
        AuditPlaceholder.Trigger => trigger ?? throw new InvalidOperationException("{trigger} is not available here."),
        _ => throw new InvalidOperationException($"{placeholder} is not available in a directive."),
    };

    private static string Identifier(string name) =>
        name.Length == 0 || name.Contains('"', StringComparison.Ordinal) ? name : OracleIdentifier.QuoteIfNeeded(name);

    private static string Qualified(string owner, string name) => $"{Identifier(owner)}.{Identifier(name)}";

    private static void CheckName(string name, string directive, List<string> problems)
    {
        if (name.Trim().Length == 0)
        {
            problems.Add(TextFormat.Format(AuditText.NameEmpty, directive));
        }
        else if (OracleIdentifier.Problem(name) is { } problem)
        {
            problems.Add(problem);
        }
    }
}
