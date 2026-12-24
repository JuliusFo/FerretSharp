using FerretSharp.Core.IO;
using FerretSharp.Core.Oracle;
using System.Text;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Audit;

/// <summary>
/// Reads audit templates (WP-26): an SQL file steered by directive lines (<c>-- @audit-table</c>, <c>-- @trigger</c>,
/// <c>-- @table-comment</c>, <c>-- @columns</c>, <c>-- @base-columns</c>, <c>-- @version-order</c> and <c>-- @action</c>
/// (WP-63), <c>-- @trigger-source</c>). Syntax and rules:
/// <c>docs/audit-templates.md</c>.
/// </summary>
public static class AuditTemplates
{
    private const string DefaultResource = "FerretSharp.Core.Audit.DefaultAuditTemplate.sql";

    private static readonly Lazy<string> DefaultTextValue = new(() =>
    {
        using var stream = typeof(AuditTemplates).Assembly.GetManifestResourceStream(DefaultResource)
            ?? throw new InvalidOperationException($"Resource {DefaultResource} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    // Comments the built-in template's own columns had in earlier versions: an audit table that still has one counts as up to
    // date, so a new wording does not mark every audit table of the built-in template outdated (decision of the user
    // 2026-12-15). Up to 3.80.0 AUDIT_ID said "Running number of the audit row".
    private static readonly Lazy<AuditTemplate> DefaultValue = new(() => Parse(DefaultText) with
    {
        FormerComments = [("AUDIT_ID", "Running number of the audit row")],
    });

    /// <summary>The built-in template (<c>Audit/DefaultAuditTemplate.sql</c>).</summary>
    public static string DefaultText => DefaultTextValue.Value;

    /// <summary>The built-in template, parsed.</summary>
    public static AuditTemplate Default => DefaultValue.Value;

    private static readonly IReadOnlySet<AuditPlaceholder> NameOfAuditTable = new HashSet<AuditPlaceholder> { AuditPlaceholder.Table, AuditPlaceholder.Owner };

    private static readonly IReadOnlySet<AuditPlaceholder> NameOfTrigger =
        new HashSet<AuditPlaceholder> { AuditPlaceholder.Table, AuditPlaceholder.Owner, AuditPlaceholder.AuditTable };

    private static readonly IReadOnlySet<AuditPlaceholder> AllNames =
        new HashSet<AuditPlaceholder> { AuditPlaceholder.Table, AuditPlaceholder.Owner, AuditPlaceholder.AuditTable, AuditPlaceholder.Trigger };

    /// <summary>In the trigger source also the table's name for a literal.</summary>
    private static readonly IReadOnlySet<AuditPlaceholder> InTriggerSource = new HashSet<AuditPlaceholder>(AllNames) { AuditPlaceholder.TableName };

    /// <summary>Parses a template; throws <see cref="AuditTemplateException"/> with all errors found.</summary>
    public static AuditTemplate Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (spans, lines) = DirectiveLines.Split(text);
        var errors = new List<LineError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<PatternPart>? auditTable = null, trigger = null, tableComment = null, source = null;
        AuditBaseColumns? baseColumns = null;
        (string Column, int Line)? versionOrder = null;
        (AuditAction Action, int Line)? action = null;
        var before = new List<ColumnInfo>();
        var after = new List<ColumnInfo>();
        var inColumns = false;

        for (var n = 0; n < lines.Length && source is null && errors.Count < AuditPattern.MaxErrors; n++)
        {
            var line = lines[n];
            var number = n + 1;
            if (DirectiveLines.Directive().Match(line) is { Success: true } directive)
            {
                var name = directive.Groups["name"].Value;
                var value = directive.Groups["value"].Value.Trim();
                if (name is "audit-table" or "trigger" or "table-comment" or "columns" or "base-columns" or "version-order" or "action" or "trigger-source"
                    && !seen.Add(name))
                {
                    errors.Add(new(number, TextFormat.Format(AuditText.DirectiveRepeated, name)));
                }

                inColumns = false;
                switch (name)
                {
                    case "audit-table":
                        auditTable = NameValue(NameOfAuditTable);
                        break;
                    case "trigger":
                        trigger = NameValue(NameOfTrigger);
                        break;
                    case "table-comment":
                        tableComment = NameValue(AllNames);
                        break;
                    case "columns":
                        NoValue();
                        inColumns = true;
                        break;
                    case "base-columns":
                        baseColumns = value switch
                        {
                            "as-base" => AuditBaseColumns.AsBase,
                            "nullable" => AuditBaseColumns.Nullable,
                            _ => null,
                        };
                        if (baseColumns is null)
                        {
                            errors.Add(new(number, AuditText.BaseColumnsMode));
                            baseColumns = AuditBaseColumns.Nullable; // reported; go on to find further errors
                        }

                        inColumns = true;
                        break;
                    case "version-order":
                        if (ColumnName(value) is { Tail.Length: 0, Name: { } orderName })
                        {
                            versionOrder = (orderName, number);
                        }
                        else
                        {
                            errors.Add(new(number, value.Length == 0
                                ? TextFormat.Format(AuditText.DirectiveNeedsValue, name)
                                : TextFormat.Format(AuditText.VersionOrderValue, value)));
                        }

                        break;
                    case "action":
                        if (ParseAction(value, number, errors) is { } parsed)
                        {
                            action = (parsed, number);
                        }

                        break;
                    case "trigger-source":
                        NoValue();
                        source = TriggerSource(text, spans, lines, n + 1, errors);
                        break;
                    default:
                        errors.Add(new(number, TextFormat.Format(AuditText.UnknownDirective, name)));
                        break;
                }

                IReadOnlyList<PatternPart> NameValue(IReadOnlySet<AuditPlaceholder> allowed)
                {
                    if (value.Length == 0)
                    {
                        errors.Add(new(number, TextFormat.Format(AuditText.DirectiveNeedsValue, name)));
                    }

                    return AuditPattern.Parse(value, number, name, allowed, errors);
                }

                void NoValue()
                {
                    if (value.Length > 0)
                    {
                        errors.Add(new(number, TextFormat.Format(AuditText.DirectiveTakesNoValue, name)));
                    }
                }

                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            if (!inColumns)
            {
                errors.Add(new(number, AuditText.TextOutsideSection));
                continue;
            }

            if (ParseColumn(line, number, errors) is { } column)
            {
                if (before.Concat(after).Any(c => c.Name == column.Name))
                {
                    errors.Add(new(number, TextFormat.Format(AuditText.ColumnRepeated, column.Name)));
                }
                else
                {
                    (baseColumns is null ? before : after).Add(column);
                }
            }
        }

        foreach (var (missing, present) in new[] { ("audit-table", auditTable is not null), ("trigger", trigger is not null), ("base-columns", baseColumns is not null), ("trigger-source", source is not null) })
        {
            if (!present)
            {
                errors.Add(new(0, TextFormat.Format(AuditText.DirectiveMissing, missing)));
            }
        }

        var own = before.Concat(after).ToList();
        if (versionOrder is { } order && OwnColumn(order.Column, order.Line, "version-order") is { } orderColumn)
        {
            if (!OracleTypes.IsComparable(orderColumn.DataType))
            {
                errors.Add(new(order.Line, TextFormat.Format(AuditText.VersionOrderNotSortable, orderColumn.Name, OracleTypes.DdlType(orderColumn))));
            }
            else if (orderColumn.Nullable)
            {
                // A row without a value would sort as the newest version and be compared with the wrong one (review of WP-63).
                errors.Add(new(order.Line, TextFormat.Format(AuditText.VersionOrderNullable, orderColumn.Name)));
            }
        }

        if (action is { } act)
        {
            OwnColumn(act.Action.Column, act.Line, "action");
        }

        if (errors.Count > 0)
        {
            throw new AuditTemplateException(errors.Count > AuditPattern.MaxErrors ? errors[..AuditPattern.MaxErrors] : errors);
        }

        var template = new AuditTemplate(text, auditTable!, trigger!, tableComment, before, baseColumns!.Value, after, source!)
        {
            VersionOrder = versionOrder?.Column,
            Action = action?.Action,
        };

        // Of the whole template, whatever the table: a trigger that says ENABLE or DISABLE itself is not checked before it fires
        // (or never fires), one on a fixed table lands there for every table (decision of the user, 2026-12-24).
        var probe = new TableRef("FS_OWNER", "FS_TABLE");
        var sql = template.TriggerFor(probe, [new ColumnInfo("FS_COLUMN", "NUMBER", null, false, null, null, true, false, null, 1)]).Sql;
        if (TriggerDdl.StatedEnabled(sql) is { } stated)
        {
            errors.Add(new(0, TextFormat.Format(AuditText.TriggerStatesItself, stated ? "ENABLE" : "DISABLE")));
        }

        if (TriggerDdl.TableOf(sql) is { } on && ((on.Owner ?? probe.Owner) != probe.Owner || on.Name != probe.Name))
        {
            errors.Add(new(0, TextFormat.Format(AuditText.TriggerOnFixedTable, on.Owner is null ? on.Name : $"{on.Owner}.{on.Name}", AuditPattern.Written("table"))));
        }

        return errors.Count == 0 ? template : throw new AuditTemplateException(errors);

        // A directive naming a column: it must be one of the template's own columns (the base columns differ per table).
        ColumnInfo? OwnColumn(string column, int line, string directive)
        {
            var found = own.FirstOrDefault(c => c.Name == column);
            if (found is null)
            {
                errors.Add(new(line, TextFormat.Format(AuditText.DirectiveColumnUnknown, directive, column)));
            }

            return found;
        }
    }

    /// <summary>
    /// The rest of the file from <paramref name="start"/> on, without blank lines around it and a final <c>/</c> line. Only
    /// CR and LF end its lines (R12 review, 4): NEL, LS, FF or PS in a literal of the trigger stay as written – the lines are
    /// counted as the editor counts them all the same (<see cref="AuditPattern"/>).
    /// </summary>
    private static List<PatternPart> TriggerSource(
        string template, (int Start, int Length)[] spans, string[] lines, int start, List<LineError> errors)
    {
        var directiveLine = start; // 1-based line of the directive = index of the line after it
        var end = lines.Length;
        while (end > start && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }

        if (end > start && lines[end - 1].Trim() == "/")
        {
            end--;
            while (end > start && lines[end - 1].Trim().Length == 0)
            {
                end--;
            }
        }

        while (start < end && lines[start].Trim().Length == 0)
        {
            start++;
        }

        if (start == end)
        {
            errors.Add(new(directiveLine, AuditText.TriggerSourceEmpty));
            return [];
        }

        var written = template[spans[start].Start..(spans[end - 1].Start + spans[end - 1].Length)];
        var text = string.Join("\n", written.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(TrimSpaceEnd));
        return [.. AuditPattern.Parse(text, start + 1, null, InTriggerSource, errors)];
    }

    /// <summary>
    /// <paramref name="line"/> without the white space at its end that is no line break: <see cref="string.TrimEnd()"/> took an
    /// LS or FF that ends a line of a literal too (R12 review, 12).
    /// </summary>
    private static string TrimSpaceEnd(string line)
    {
        var end = line.Length;
        while (end > 0 && char.IsWhiteSpace(line[end - 1]) && !DirectiveLines.IsLineBreak(line[end - 1]))
        {
            end--;
        }

        return line[..end];
    }

    /// <summary>A column name as SQL reads it at the start of <paramref name="text"/>: unquoted upper-cased, in <c>"…"</c> exactly; and what follows.</summary>
    private static (string? Name, string Tail) ColumnName(string text)
    {
        var tokens = SqlTokenizer.Tokenize(text).Where(t => t.Kind != SqlTokenKind.Space).ToList();
        if (tokens is not [{ Kind: SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier } first, ..])
        {
            return (null, text.Trim());
        }

        var name = first.Kind == SqlTokenKind.Word ? first.Value.ToUpperInvariant() : first.Value;
        return (name.Length == 0 ? null : name, text[first.End..].Trim());
    }

    /// <summary><c>COLUMN insert=I update=U delete=D</c>, each value optional but one at least (WP-63).</summary>
    private static AuditAction? ParseAction(string value, int number, List<LineError> errors)
    {
        var (column, rest) = ColumnName(value);
        if (column is null)
        {
            errors.Add(new(number, TextFormat.Format(AuditText.DirectiveNeedsValue, "action")));
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var ok = true;
        foreach (var part in rest.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            var key = equals < 0 ? part : part[..equals].ToLowerInvariant();
            if (equals <= 0 || equals == part.Length - 1 || key is not ("insert" or "update" or "delete"))
            {
                errors.Add(new(number, TextFormat.Format(AuditText.ActionPartInvalid, part)));
                ok = false;
            }
            else if (!values.TryAdd(key, part[(equals + 1)..]))
            {
                errors.Add(new(number, TextFormat.Format(AuditText.ActionPartRepeated, key)));
                ok = false;
            }
        }

        if (ok && values.Count == 0)
        {
            errors.Add(new(number, AuditText.ActionNeedsValues));
            ok = false;
        }

        return ok ? new AuditAction(column, values.GetValueOrDefault("insert"), values.GetValueOrDefault("update"), values.GetValueOrDefault("delete")) : null;
    }

    /// <summary>
    /// <c>NAME TYPE [GENERATED [ALWAYS | BY DEFAULT [ON NULL]] AS IDENTITY | DEFAULT [ON NULL] expr] [NOT NULL | NULL] [-- comment]</c>.
    /// </summary>
    private static ColumnInfo? ParseColumn(string line, int number, List<LineError> errors)
    {
        var tokens = SqlTokenizer.Tokenize(line).Where(t => t.Kind != SqlTokenKind.Space).ToList();
        string? comment = null;
        if (tokens is [.., { Kind: SqlTokenKind.Comment } last] && last.Value.StartsWith("--", StringComparison.Ordinal))
        {
            comment = last.Value[2..].Trim() is { Length: > 0 } c ? c : null;
            tokens.RemoveAt(tokens.Count - 1);
        }

        tokens.RemoveAll(t => t.Kind == SqlTokenKind.Comment);
        if (tokens is not [{ Kind: SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier } first, ..])
        {
            errors.Add(new(number, AuditText.ColumnNameMissing));
            return null;
        }

        var name = first.Kind == SqlTokenKind.Word ? first.Value.ToUpperInvariant() : first.Value;
        if (name.Length == 0)
        {
            errors.Add(new(number, AuditText.ColumnNameMissing));
            return null;
        }

        if (OracleIdentifier.Problem(name) is { } problem)
        {
            errors.Add(new(number, problem));
            return null;
        }

        // The type: up to the first keyword of the rest at bracket depth 0.
        var i = 1;
        var depth = 0;
        while (i < tokens.Count && !(depth == 0 && (tokens[i].IsWord("GENERATED") || tokens[i].IsWord("DEFAULT") || tokens[i].IsWord("NOT") || tokens[i].IsWord("NULL"))))
        {
            depth += tokens[i].IsSymbol("(") ? 1 : tokens[i].IsSymbol(")") ? -1 : 0;
            i++;
        }

        if (i == 1)
        {
            errors.Add(new(number, TextFormat.Format(AuditText.ColumnTypeMissing, name)));
            return null;
        }

        var typeText = line[tokens[1].Start..tokens[i - 1].End];
        if (!OracleTypes.TryParse(typeText, out var type))
        {
            errors.Add(new(number, TextFormat.Format(AuditText.ColumnTypeUnknown, name, typeText)));
            return null;
        }

        var identity = false;
        var onNull = false;
        string? defaultValue = null;
        bool? nullable = null;
        var rest = tokens.Skip(i).ToList();
        var k = 0;
        bool Word(string word)
        {
            if (k < rest.Count && rest[k].IsWord(word))
            {
                k++;
                return true;
            }

            return false;
        }

        if (Word("GENERATED"))
        {
            if (!Word("ALWAYS") && Word("BY"))
            {
                identity = Word("DEFAULT");
                onNull = identity && Word("ON") && Word("NULL");
            }
            else
            {
                identity = true;
            }

            identity = identity && Word("AS") && Word("IDENTITY");
            if (!identity)
            {
                return NotUnderstood();
            }
        }
        else if (Word("DEFAULT"))
        {
            if (k + 1 < rest.Count && rest[k].IsWord("ON") && rest[k + 1].IsWord("NULL"))
            {
                onNull = true;
                k += 2;
            }
            var expression = rest.Skip(k).ToList();
            var tail = expression is [.., var a, var b] && a.IsWord("NOT") && b.IsWord("NULL") ? 2
                : expression is [_, .., var c] && c.IsWord("NULL") ? 1
                : 0;
            expression = expression[..^tail];
            defaultValue = expression.Count == 0 ? null : line[expression[0].Start..expression[^1].End];
            if (defaultValue is null || !OracleDdl.FitsInStatement(defaultValue))
            {
                errors.Add(new(number, TextFormat.Format(AuditText.ColumnDefaultInvalid, name)));
                return null;
            }

            k += expression.Count;
        }

        if (Word("NOT"))
        {
            if (!Word("NULL"))
            {
                return NotUnderstood();
            }

            nullable = false;
        }
        else if (Word("NULL"))
        {
            nullable = true;
        }

        if (k < rest.Count)
        {
            return NotUnderstood();
        }

        return type with
        {
            Name = name,
            Nullable = !identity && !onNull && nullable != false,
            IsIdentity = identity,
            Default = defaultValue,
            DefaultOnNull = onNull,
            Comment = comment,
        };

        ColumnInfo? NotUnderstood()
        {
            var at = Math.Min(k, rest.Count - 1);
            errors.Add(new(number, TextFormat.Format(AuditText.ColumnNotUnderstood, name, at < 0 ? "" : line[rest[at].Start..rest[^1].End])));
            return null;
        }
    }
}
