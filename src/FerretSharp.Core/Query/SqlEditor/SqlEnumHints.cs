using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>A grey note after a literal in the SQL editor: the enum member a value stands for (<c>Offen</c>).</summary>
/// <param name="Offset">Where it stands in the editor's text: right after the literal.</param>
public sealed record SqlInlayHint(int Offset, string Label);

/// <summary>
/// Enum members behind literals in the SQL editor (WP-108): after <c>STATUS = 'O'</c> stands <c>Offen</c>, after each value
/// of <c>STATUS IN ('O', 'G')</c> its member – also with <c>&lt;&gt;</c>, <c>!=</c>, <c>NOT IN</c>, in <c>SET</c> and with the
/// literal on the left. The members come from the C# model (<see cref="ValueTable"/>); a literal no member stands for gets
/// no hint. Only queries and DML, only the statements Monaco asks for (the visible part).
/// </summary>
public static class SqlEnumHints
{
    /// <param name="text">The editor's text.</param>
    /// <param name="start">The start of the range Monaco asks for.</param>
    /// <param name="end">Its end.</param>
    public static async Task<IReadOnlyList<SqlInlayHint>> HintsAsync(string text, int start, int end, SqlSchemaContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hints = new List<SqlInlayHint>();
        var presentations = new Dictionary<TableRef, TablePresentation?>();
        foreach (var statement in SqlScript.Split(text).Where(s => s.End >= start && s.Start <= end))
        {
            var names = SqlNames.Of(statement.Text);
            if (!names.ChecksNames)
            {
                continue;
            }

            for (var k = 0; k < names.Tokens.Count; k++)
            {
                var literal = names.Tokens[k];
                var at = statement.Start + literal.End;
                if (literal.Kind is not (SqlTokenKind.Text or SqlTokenKind.Number) || at < start || at > end
                    || names.ColumnComparedWith(k) is not (>= 0 and var c) || SqlNames.LiteralValue(literal) is not { } value)
                {
                    continue;
                }

                if (await ColumnAsync(names, c, context, presentations, cancellationToken) is { } column
                    && column.Presentation.ValuesOf(column.Index)?.FindOption(value) is { } option)
                {
                    hints.Add(new SqlInlayHint(at, option.Name));
                }
            }
        }

        return hints;
    }

    /// <summary>
    /// The table and position of the column at <paramref name="i"/>: by its qualifier, else the one table of the statement
    /// that has it. Null if neither tells, or the structure cannot be read in time.
    /// </summary>
    private static async Task<(TablePresentation Presentation, int Index)?> ColumnAsync(
        SqlNames names, int i, SqlSchemaContext context, Dictionary<TableRef, TablePresentation?> presentations, CancellationToken cancellationToken)
    {
        var name = names.NameAt(i)!;
        var tables = names.QualifierOf(i) is { } qualifier
            ? names.TableOf(qualifier, context.Schema) is { } qualified ? [qualified] : []
            : names.LocalTables(context.Schema);
        (TablePresentation, int)? found = null;
        foreach (var table in tables)
        {
            if (await PresentationAsync(table, context, presentations, cancellationToken) is { } presentation
                && presentation.Details.IndexOf(name) is var index and >= 0)
            {
                if (found is not null)
                {
                    return null; // two tables have it: Oracle would refuse the statement (ORA-00918)
                }

                found = (presentation, index);
            }
        }

        return found;
    }

    private static async Task<TablePresentation?> PresentationAsync(
        TableSummary table, SqlSchemaContext context, Dictionary<TableRef, TablePresentation?> presentations, CancellationToken cancellationToken)
    {
        if (presentations.TryGetValue(table.Ref, out var known))
        {
            return known;
        }

        TablePresentation? presentation = null;
        try
        {
            var details = context.Schema.TryGetLoadedDetails(table.Ref)
                          ?? await context.Schema.GetDetailsAsync(table, cancellationToken).WaitAsync(SqlSchemaHover.ReadLimit, cancellationToken);
            presentation = context.Present(details);
        }
        catch (Exception ex) when (ex is TimeoutException or DatabaseException)
        {
            // Not in time or not readable: no hints for this table now; a later request finds it in the cache.
        }

        presentations[table.Ref] = presentation;
        return presentation;
    }
}
