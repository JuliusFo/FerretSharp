using System.Globalization;
using System.Text;
using FerretSharp.Core.Data;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Query;

/// <summary>The table an INSERT script writes into, with the columns of the rows in their order.</summary>
/// <param name="Table">Its columns are those of the rows: of a query result, they know what the table's column of that name is.</param>
public sealed record InsertTarget(TableDetails Table)
{
    /// <summary>
    /// Columns of a query result (by index) the script does not write, each with the reason: the table has no column of that name (an
    /// expression, <c>ROWID</c>), or an earlier one has it already.
    /// </summary>
    public IReadOnlyDictionary<int, string> LeftOut { get; init; } = new Dictionary<int, string>();

    /// <summary>What else the header says: a column whose values come from another one (<c>PREIS_NETTO AS PREIS</c>).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Rows as an INSERT script – text only, FerretSharp never executes it (v1 has no write path). Values become Oracle
/// literals that reproduce them as read: exactly, except a TIMESTAMP(8/9) to 100 ns (warned) and a time zone region as its
/// offset. LOBs that were only loaded as preview become NULL with a comment and a warning. Columns Oracle fills itself and
/// refuses a value for – identity GENERATED ALWAYS (ORA-32795), virtual (ORA-54013) – are left out, so the script runs and
/// Oracle assigns new keys; the header names each one. The script runs in SQL*Plus as it stands (deep review 3.83.0
/// copy-export-restore, A1, A5): no line break of a value is one of the script (<see cref="OracleLiteral.Script"/>), no line is longer
/// than it reads.
/// </summary>
public static class InsertExport
{
    /// <summary>Characters after which a statement goes on in a new line; a value may still follow (<see cref="OracleLiteral.Script"/>).</summary>
    private const int LineLength = 2000;

    public static ExportText Build(TableDetails table, IReadOnlyList<RowData> rows, bool file = false) => Build(new InsertTarget(table), rows, file);

    /// <param name="file">The script is saved, as UTF-8: SQL*Plus reads it in the character set of its environment (A8).</param>
    public static ExportText Build(InsertTarget into, IReadOnlyList<RowData> rows, bool file = false)
    {
        ArgumentNullException.ThrowIfNull(into);
        var table = into.Table;
        var warnings = new ExportWarnings();
        var target = OracleIdentifier.Qualify(table.Table.Owner, table.Table.Name);
        var written = Enumerable.Range(0, table.Columns.Count).Where(i => !TakesNoValue(table.Columns[i]) && !into.LeftOut.ContainsKey(i)).ToList();
        // Nothing left (a table of only an identity column): Oracle takes DEFAULT for it, an empty column list it does not.
        var onlyDefault = written.Count == 0 ? table.Columns.FirstOrDefault(c => c.IdentityAlways) : null;
        List<string> columns = onlyDefault is not null
            ? [OracleIdentifier.Quote(onlyDefault.Name)]
            : [.. written.Select(i => OracleIdentifier.Quote(table.Columns[i].Name))];
        // Only virtual columns (a query result of them, SQL editor): no statement would be valid, the header says so.
        var nothingToWrite = written.Count == 0 && onlyDefault is null;
        var statements = new StringBuilder();
        var hasAmpersand = target.Contains('&', StringComparison.Ordinal) || columns.Any(c => c.Contains('&', StringComparison.Ordinal));
        foreach (var row in nothingToWrite ? [] : rows)
        {
            List<string> values = onlyDefault is not null
                ? ["DEFAULT"]
                : [.. written.Select(i => Literal(table.Columns[i], row.Values[i], warnings))];
            hasAmpersand |= values.Any(v => v.Contains('&', StringComparison.Ordinal));
            var line = 0;
            Append(statements, $"INSERT INTO {target} (", ref line);
            AppendList(statements, columns, ref line);
            Append(statements, ") VALUES (", ref line);
            AppendList(statements, values, ref line);
            statements.Append(");\r\n");
        }

        var count = nothingToWrite ? 0 : rows.Count;
        var header = new StringBuilder()
            .Append(Comment(TextFormat.Plural(count, QueryText.InsertExportHeaderOne, QueryText.InsertExportHeaderOther, target)))
            .Append("\r\n");
        if (hasAmpersand)
        {
            header.Append("-- ").Append(QueryText.InsertExportAmpersand).Append("\r\n");
        }

        if (file && !Ascii.IsValid(statements.ToString()))
        {
            header.Append("-- ").Append(QueryText.InsertExportUtf8).Append("\r\n");
        }

        foreach (var note in into.LeftOut.OrderBy(l => l.Key).Select(l => l.Value).Concat(into.Notes))
        {
            header.Append(Comment(note)).Append("\r\n");
        }

        foreach (var column in written.Select(i => table.Columns[i]).Where(OracleTypeMapper.IsLocalTimeZone))
        {
            header.Append(Comment(TextFormat.Format(QueryText.InsertExportLocalTime, column.Name))).Append("\r\n");
        }

        foreach (var column in table.Columns.Where((c, i) => (c.IsIdentity || c.IsVirtual) && !into.LeftOut.ContainsKey(i)))
        {
            var text = column == onlyDefault ? QueryText.InsertExportIdentityDefault
                : column.IdentityAlways ? QueryText.InsertExportIdentityAlways
                : column.IsVirtual ? QueryText.InsertExportVirtual
                : QueryText.InsertExportIdentityByDefault;
            header.Append(Comment(TextFormat.Format(text, column.Name))).Append("\r\n");
            // A new key leaves behind what refers to the old one: a self reference, the rows of a child table copied apart.
            if (column.IdentityAlways && table.PrimaryKey.Contains(column.Name, StringComparer.Ordinal))
            {
                header.Append(Comment(TextFormat.Format(QueryText.InsertExportNewKeys, column.Name))).Append("\r\n");
            }
        }

        if (nothingToWrite)
        {
            header.Append(Comment(QueryText.InsertExportNothingToWrite)).Append("\r\n");
        }

        return new ExportText(header.Append(statements).ToString(), count, [.. warnings.ToList(), .. into.LeftOut.OrderBy(l => l.Key).Select(l => l.Value)]);
    }

    /// <summary>Appends <paramref name="text"/>, in a new line if this one would get too long with its first.</summary>
    private static void Append(StringBuilder script, string text, ref int line)
    {
        var first = text.IndexOf('\r', StringComparison.Ordinal) is >= 0 and var end ? end : text.Length;
        if (line > 0 && line + first > LineLength)
        {
            script.Append("\r\n  ");
            line = 0;
        }

        script.Append(text);
        line = first == text.Length ? line + first : text.Length - text.LastIndexOf('\n');
    }

    private static void AppendList(StringBuilder script, List<string> items, ref int line)
    {
        for (var i = 0; i < items.Count; i++)
        {
            Append(script, i < items.Count - 1 ? items[i] + ", " : items[i], ref line);
        }
    }

    /// <summary>
    /// A query result as INSERT target (SQL editor): its columns, named as the driver reports them, know nothing of identity
    /// or virtual columns. Each takes them from the column of <paramref name="table"/> with its name – the one the INSERT writes
    /// into –, together with the table's primary key. A column the table lacks (an expression, <c>ROWID</c>) and a name that comes
    /// twice are left out and named: the script did not run (deep review 3.83.0 copy-export-restore, A7).
    /// </summary>
    /// <param name="origins">Where each result column was read from (<see cref="SqlColumn.Origin"/>), null for an expression; null if unknown.</param>
    public static InsertTarget ForTable(TableDetails result, TableDetails table, IReadOnlyList<SqlColumnOrigin?>? origins = null)
    {
        // A result stands in for its table if the schema is not there: its names may come twice or be no identifier (COUNT("ID")).
        var byName = table.Columns.Where(c => OracleIdentifier.Problem(c.Name) is null).DistinctBy(c => c.Name).ToDictionary(c => c.Name, StringComparer.Ordinal);
        var (leftOut, notes, seen) = (new Dictionary<int, string>(), new List<string>(), new HashSet<string>(StringComparer.Ordinal));
        for (var i = 0; i < result.Columns.Count; i++)
        {
            var name = result.Columns[i].Name;
            if (!byName.ContainsKey(name))
            {
                leftOut[i] = TextFormat.Format(QueryText.InsertExportNoColumn, name, table.Table.Name);
            }
            else if (!seen.Add(name))
            {
                leftOut[i] = TextFormat.Format(QueryText.InsertExportTwice, name);
            }
            else if (origins?[i] is { } origin && origin.Column != name)
            {
                // An alias that is a column of the table too: its values go there, which may not be what the user meant.
                notes.Add(TextFormat.Format(QueryText.InsertExportOtherColumn, name, origin.Column));
            }
        }

        return new InsertTarget(result with
        {
            Table = table.Table,
            Columns = [.. result.Columns.Select(c => byName.TryGetValue(c.Name, out var t)
                ? c with { IsIdentity = t.IsIdentity, IdentityAlways = t.IdentityAlways, IsVirtual = t.IsVirtual }
                : c)],
            PrimaryKey = table.PrimaryKey,
        }) { LeftOut = leftOut, Notes = notes };
    }

    private static string Comment(string text) => SqlComment.Of(text, "\r\n");

    /// <summary>A column Oracle fills itself and refuses any value for: identity GENERATED ALWAYS, virtual.</summary>
    private static bool TakesNoValue(ColumnInfo column) => column.IdentityAlways || column.IsVirtual;

    /// <summary>An Oracle literal for <paramref name="value"/> read from <paramref name="column"/>.</summary>
    internal static string Literal(ColumnInfo column, object? value, ExportWarnings warnings) => value switch
    {
        null or DBNull => "NULL",
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        BigNumber big => big.Invariant,
        int or long or short => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        double d => Binary("DOUBLE", double.IsNaN(d), double.IsInfinity(d) ? Math.Sign(d) : 0, d.ToString("R", CultureInfo.InvariantCulture) + "d"),
        float f => Binary("FLOAT", float.IsNaN(f), float.IsInfinity(f) ? Math.Sign(f) : 0, f.ToString("R", CultureInfo.InvariantCulture) + "f"),
        DateTimeOffset dto => warnings.Read(column, $"TO_TIMESTAMP_TZ('{dto.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS.FF7 TZH:TZM')"),
        DateTime dt when ColumnCategories.Of(column) == ColumnCategory.Date =>
            $"TO_DATE('{dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS')",
        DateTime dt => warnings.Read(column, $"TO_TIMESTAMP('{dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture)}', 'YYYY-MM-DD HH24:MI:SS.FF7')"),
        bool b => b ? "TRUE" : "FALSE",
        byte[] { Length: > OracleLiteral.MaxBytes / 2 } bytes => Skipped(column, warnings, LobContent.ByteCount(bytes.Length), DataText.ExportReasonTooLong),
        byte[] bytes => $"HEXTORAW({OracleLiteral.Script(Convert.ToHexString(bytes))})",
        string s when ColumnCategories.Of(column) == ColumnCategory.Interval =>
            OracleTypes.IsYearToMonth(column.DataType) ? $"TO_YMINTERVAL('{s}')" : $"TO_DSINTERVAL('{s}')",
        // A LONG takes no CLOB (ORA-22835), and text beyond a literal is only written as one.
        string s when ColumnCategories.Of(column) == ColumnCategory.Long && OracleLiteral.IsLong(s) =>
            Skipped(column, warnings, LobContent.CharacterCount(s.Length), DataText.ExportReasonTooLong),
        string s when column.DataType == "XMLTYPE" && OracleLiteral.IsLong(s) => $"XMLTYPE({Text(column, s)})", // no implicit conversion (ORA-00932)
        string s => Text(column, s),
        LobValue { Length: 0, Preview: null } => "EMPTY_BLOB()",
        LobValue { Length: 0 } => "EMPTY_CLOB()",
        LobValue { Preview: { } preview } clob when preview.Length == clob.Length => Text(column, preview),
        LobValue { Preview: null } blob => Skipped(column, warnings, LobContent.ByteCount(blob.Length), DataText.ExportReasonOnlyLength),
        LobValue clob => Skipped(column, warnings, LobContent.CharacterCount(clob.Length), DataText.ExportReasonOnlyPreview),
        OutOfRangeTime => Skipped(column, warnings, column.DisplayType, DataText.ExportReasonTimeOutOfRange),
        NotNullMarker marker => Skipped(column, warnings, marker.DataType, DataText.ExportReasonTypeNotExported),
        _ => Skipped(column, warnings, value.GetType().Name, DataText.ExportReasonTypeNotExported),
    };

    /// <summary>
    /// N'…' for national character columns. Whether characters outside the database charset survive depends on the client
    /// that runs the script: Oracle converts the statement text to the database charset first, unless the client replaces
    /// N literals (ORA_NCHAR_LITERAL_REPLACE) – review 3.44.0, A18. The script is text for the user; FerretSharp binds values.
    /// </summary>
    private static string Text(ColumnInfo column, string value) => OracleLiteral.Script(value, OracleTypes.IsNational(column.DataType));

    /// <param name="infinity">+1/-1 for ±infinity, otherwise 0.</param>
    private static string Binary(string type, bool nan, int infinity, string literal) => (nan, infinity) switch
    {
        (true, _) => $"BINARY_{type}_NAN",
        (_, > 0) => $"BINARY_{type}_INFINITY",
        (_, < 0) => $"-BINARY_{type}_INFINITY",
        _ => literal,
    };

    private static string Skipped(ColumnInfo column, ExportWarnings warnings, string what, string reason)
    {
        warnings.Skip(column, reason);
        return "NULL " + SqlComment.Block(TextFormat.Format(QueryText.InsertExportSkipped, column.DataType, what));
    }
}
