using System.Text;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>A hover of the SQL editor: the name it is about (offsets in the editor's text) and Markdown paragraphs.</summary>
public sealed record SqlHover(int Start, int Length, IReadOnlyList<string> Paragraphs);

/// <summary>
/// The hover over a name in the SQL editor (WP-108): a table, view or synonym (what it is, its entity), an alias (the table
/// behind it) or a column (type, NULL, comment, C# property, foreign key target, enum members). Names resolve as the
/// completion resolves them (<see cref="SqlCompletion.Resolve"/>, WP-48). The structure of a table may be read for it – one
/// dictionary query per table, kept in the cache – but the hover waits only <see cref="ReadLimit"/> for all of them.
/// </summary>
public static class SqlSchemaHover
{
    /// <summary>
    /// How long a hover or a request for enum hints waits for the table structures it reads, all together (a silent VPN); the
    /// reads go on and are kept for the next one.
    /// </summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(3);

    /// <summary>The most enum members listed; the rest are counted.</summary>
    internal const int ShownValues = 20;

    /// <summary>The most tables an unqualified column is shown for (a name several tables of the statement have).</summary>
    internal const int ShownTables = 3;

    /// <param name="text">The editor's text.</param>
    /// <param name="offset">The character under the mouse.</param>
    public static async Task<SqlHover?> HoverAsync(string text, int offset, SqlSchemaContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (SqlScript.StatementAt(text, offset, offset) is not { } statement || offset < statement.Start || offset >= statement.End)
        {
            return null;
        }

        var names = SqlNames.Of(statement.Text);
        var i = names.IndexAt(offset - statement.Start);
        if (i < 0 || names.Tokens[i].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier) || names.NameAt(i) is null)
        {
            return null;
        }

        var token = names.Tokens[i];
        using var reads = new SqlDetailReads(context, automatic: false, cancellationToken);
        var paragraphs = await ParagraphsAsync(names, i, context, reads);
        return paragraphs is null ? null : new SqlHover(statement.Start + token.Start, token.Length, paragraphs);
    }

    private static async Task<IReadOnlyList<string>?> ParagraphsAsync(SqlNames names, int i, SqlSchemaContext context, SqlDetailReads reads)
    {
        var schema = context.Schema;
        if (names.UseAt(i) is { } use)
        {
            // The owner of APP.KUNDEN says nothing of its own; a common table expression or a linked table is no table here.
            return use.Owner?.Start == names.Tokens[i].Start || !names.IsLocalTable(use) || SqlCompletion.Resolve(schema, use.Reference) is not { } table
                ? null
                : TableParagraphs(table, context);
        }

        if (names.QualifierOf(i) is { } qualifier && names.TableOf(qualifier, schema) is { } owning)
        {
            if (names.IsPseudoColumn(i) || names.IsSymbol(i + 1, "("))
            {
                return null;
            }

            return await reads.GetAsync(owning) is { } details && details.IndexOf(names.NameAt(i)!) is var column and >= 0
                ? ColumnParagraphs(details, column, context)
                : null;
        }

        if (names.IsSymbol(i + 1, "."))
        {
            // A qualifier: the alias or table before a column.
            var owner = names.IsSymbol(i - 1, ".") ? names.NameAt(i - 2) : null;
            return names.TableOf((owner, names.NameAt(i)!), schema) is { } table ? TableParagraphs(table, context) : null;
        }

        // A word SQL reserves written plainly (AND, FROM, THEN) is no column: nothing to look up (review WP-108, 3) – but
        // TYPE or END, which only PL/SQL reserves, are column names (review WP-108, 10).
        if (names.IsSymbol(i - 1, ".") || names.IsSymbol(i + 1, "(") || names.IsPseudoColumn(i)
            || (names.Tokens[i].Kind == SqlTokenKind.Word && OracleIdentifier.IsSqlReserved(names.NameAt(i)!)))
        {
            return null;
        }

        // An unqualified column: every table of the statement that has it.
        var name = names.NameAt(i)!;
        var found = new List<string>();
        var tables = 0;
        foreach (var table in names.LocalTables(schema))
        {
            if (await reads.GetAsync(table) is { } details && details.IndexOf(name) is var column and >= 0)
            {
                found.AddRange(ColumnParagraphs(details, column, context));
                if (++tables >= ShownTables)
                {
                    break;
                }
            }
        }

        return found.Count > 0 ? found : null;
    }

    private static List<string> TableParagraphs(TableSummary table, SqlSchemaContext context)
    {
        var paragraphs = new List<string> { $"{Code(table.DisplayName)} · {SqlCompletion.KindText(table, Code)}" };
        if (table.IsInvalid)
        {
            paragraphs.Add(QueryText.Hover_InvalidView);
        }

        if (context.EntityOf(table.Ref) is { } entity)
        {
            paragraphs.Add(TextFormat.Format(QueryText.Hover_Entity, Code(entity)));
        }

        return paragraphs;
    }

    private static List<string> ColumnParagraphs(TableDetails details, int index, SqlSchemaContext context)
    {
        var column = details.Columns[index];
        var paragraphs = new List<string>
        {
            $"{Code(details.Table.DisplayName + "." + column.Name)} · {Code(column.DisplayType)} · {(column.Nullable ? "NULL" : "NOT NULL")}{(column.IsInvisible ? " · INVISIBLE" : "")}",
        };
        if (!string.IsNullOrWhiteSpace(column.Comment))
        {
            paragraphs.Add(Plain(column.Comment));
        }

        var presentation = context.Present(details);
        if (presentation.PropertyOf(index) is { } property)
        {
            var owner = presentation.EntityName is { } entity ? entity + "." : "";
            paragraphs.Add(TextFormat.Format(QueryText.Hover_Property, Code(owner + property.Name), Code(TablePresentation.ClrTypeText(property))));
        }

        foreach (var fk in context.Schema.OutgoingOf(details.Table.Ref).Where(f => f.FromColumns.Contains(column.Name)).Take(ShownTables))
        {
            var target = Code(context.Schema.LabelOf(fk.To) + "." + fk.ToColumns[fk.FromColumns.ToList().IndexOf(column.Name)]);
            paragraphs.Add(TextFormat.Format(
                fk.IsInferred ? QueryText.Hover_ReferencesInferred : fk.Source == FkSource.ClrModel ? QueryText.Hover_ReferencesModel : QueryText.Hover_References,
                target));
        }

        if (presentation.ValuesOf(index) is { Options.Count: > 0 } values)
        {
            paragraphs.Add(ValuesText(values));
        }

        return paragraphs;
    }

    /// <summary>The members by their database value, one per line: <c>`O` Offen</c>.</summary>
    private static string ValuesText(ValueTable values)
    {
        var text = new StringBuilder(TextFormat.Format(QueryText.Hover_Values, Code(values.Property.ClrType)));
        foreach (var option in values.Options.Take(ShownValues))
        {
            text.Append("  \n").Append(Code(option.Value)).Append(' ').Append(Plain(option.Name));
            if (option.Member is { } member)
            {
                text.Append(" (").Append(Code(member)).Append(')');
            }
        }

        if (values.Options.Count > ShownValues)
        {
            text.Append("  \n").Append(TextFormat.Plural(values.Options.Count - ShownValues, QueryText.Hover_MoreValuesOne, QueryText.Hover_MoreValuesOther));
        }

        return text.ToString();
    }

    /// <summary>A name or value as a code span: the dictionary's text never becomes Markdown (review WP-89, 2).</summary>
    internal static string Code(string text)
    {
        // A fence longer than the longest run of backticks inside (review WP-108, 7).
        var flat = text.ReplaceLineEndings(" ");
        var (longest, run) = (0, 0);
        foreach (var c in flat)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', longest + 1);
        return longest == 0 ? fence + flat + fence : fence + " " + flat + " " + fence;
    }

    /// <summary>
    /// Text from the database (a comment, a display name) as plain text: every ASCII punctuation character escaped, as
    /// CommonMark allows – also <c>:</c> and <c>@</c>, so a URL or mail address in a comment becomes no link (review WP-108, 7).
    /// </summary>
    internal static string Plain(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is > ' ' and <= '~')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
