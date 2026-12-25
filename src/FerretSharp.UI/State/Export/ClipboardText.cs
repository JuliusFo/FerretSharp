using FerretSharp.Core.Data;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// Text on its way to the clipboard: Windows ends it at the first NUL character, a value with <c>CHR(0)</c> cut off everything
/// behind it without a word. The character is left out here, and said – not in <c>ExportNotation</c>, which also writes CSV and
/// Excel files: they keep it.
/// </summary>
public static class ClipboardText
{
    /// <summary>The text without NUL characters; how many went is added to <paramref name="warnings"/>.</summary>
    public static string Of(string text, ICollection<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(warnings);
        if (text.AsSpan().Count((char)0) is not (> 0 and var count))
        {
            return text;
        }

        warnings.Add(TextFormat.Plural(count, GridText.Copy_NulLeftOutOne, GridText.Copy_NulLeftOutOther));
        return text.Replace("\0", "", StringComparison.Ordinal);
    }

    /// <inheritdoc cref="Of(string, ICollection{string})"/>
    public static ExportText Of(ExportText export)
    {
        ArgumentNullException.ThrowIfNull(export);
        List<string> warnings = [.. export.Warnings];
        return export with { Text = Of(export.Text, warnings), Warnings = warnings };
    }

    /// <summary>
    /// One cell (Ctrl+C, "Copy value"): <see cref="DelimitedExport.CellText"/>. With a warning it is not the whole value, and must not be
    /// remembered as that (<see cref="ShellState.CellCopied"/>): Ctrl+V would write it back shortened, as if it were.
    /// </summary>
    public static ExportText Cell(ColumnInfo column, object? value) => Of(DelimitedExport.CellText(column, value));

    /// <summary>The notice above the warnings of a cell: nothing was copied (a LOB preview), or not all of the value.</summary>
    public static string NoticeOf(ExportText cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return cell.Text.Length == 0 ? GridText.Grid_ValueNotCopied : GridText.Grid_ValueCopiedInPart;
    }
}
