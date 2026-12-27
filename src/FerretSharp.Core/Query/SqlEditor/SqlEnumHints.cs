using FerretSharp.Core.ClrModel;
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
        if (text.Length > SqlNameMarkers.MaxLength)
        {
            return hints; // Monaco asks after every pause and scroll; the markers stop there too (review WP-108, 2)
        }

        using var reads = new SqlDetailReads(context, automatic: true, cancellationToken);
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

                if (await ColumnAsync(names, c, context, reads, presentations) is { } column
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
        SqlNames names, int i, SqlSchemaContext context, SqlDetailReads reads, Dictionary<TableRef, TablePresentation?> presentations)
    {
        var name = names.NameAt(i)!;
        var tables = names.QualifierOf(i) is { } qualifier
            ? names.TableOf(qualifier, context.Schema) is { } qualified ? [qualified] : []
            : names.LocalTables(context.Schema);
        if (names.QualifierOf(i) is null && names.HasOtherSources)
        {
            return null; // the column may be one of the inline view, whatever its name says (A22)
        }

        (TablePresentation, int)? found = null;
        foreach (var table in tables)
        {
            if (await PresentationAsync(table, context, reads, presentations) is not { } presentation)
            {
                return null; // not read (yet): it may have the column as well
            }

            if (presentation.Details.IndexOf(name) is var index and >= 0)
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
        TableSummary table, SqlSchemaContext context, SqlDetailReads reads, Dictionary<TableRef, TablePresentation?> presentations)
    {
        if (!presentations.TryGetValue(table.Ref, out var presentation))
        {
            // Not in time or not readable: no hints for this table now; a later request finds it in the cache.
            presentations[table.Ref] = presentation = await reads.GetAsync(table) is { } details ? context.Present(details) : null;
        }

        return presentation;
    }
}
