using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Data;
using FerretSharp.Core.Display;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Workspaces;

namespace FerretSharp.UI.State;

/// <summary>
/// What grid.js knows about the columns of a table: header, badges, alignment, pinning, editing and the member list
/// (review 3.76.0 structure, A15: built in <c>FerretGrid</c>, untested).
/// </summary>
/// <param name="Links">The table's outgoing foreign keys (declared and of the C# model) for the FK badges.</param>
/// <param name="Names">Which columns show names beside their values (WP-31).</param>
/// <param name="Display">The display columns of all tables (badges of this table's own, WP-65).</param>
/// <param name="Pinned">The tab's pinned columns.</param>
/// <param name="ShowInvisible">The tab shows all <c>INVISIBLE</c> columns (WP-119), not only those of <see cref="TableDetails.ShownByDefault"/>.</param>
public sealed record TableGridColumns(
    TableDetails Details, TablePresentation Presentation, ColumnHeaderLines Header, IReadOnlyList<ForeignKeyInfo> Links,
    DisplayNames Names, DisplayColumns Display, IReadOnlyList<string> Pinned, bool ShowInvisible = false)
{
    /// <summary>Every column in schema order, hidden ones too.</summary>
    public IReadOnlyList<GridColumn> All() => [.. Enumerable.Range(0, Details.Columns.Count).Select(Of)];

    /// <summary>Every column in the order the grid shows them: pinned ones first (<see cref="ColumnPinning"/>).</summary>
    public IReadOnlyList<GridColumn> InDisplayOrder() => [.. ColumnPinning.DisplayOrder(Details, Pinned).Select(Of)];

    /// <summary>The column with schema index <paramref name="i"/>.</summary>
    public GridColumn Of(int i)
    {
        var c = Details.Columns[i];
        var category = ColumnCategories.Of(c);
        var label = Presentation.LabelOf(i);
        var values = Presentation.ValuesOf(i);
        var (fk, fkModel, fkInferred) = ForeignKeyBadges.Of(Links, c.Name);
        var lob = OracleTypeMapper.IsLob(c);
        var named = Names.Shows(i);
        return new GridColumn(GridColumn.IdOf(i), c.Name, label.Name, Header.TextOf(c), category.ToString(), c.Nullable)
        {
            TypeLine = Header.TypeLine,
            TypeHint = Header.HintOf(c),
            Alternate = label.AlternateName,
            ClrType = label.ClrType,
            ClrLine = Presentation.ShowsClrNames,
            Pk = Details.PrimaryKey.Contains(c.Name),
            Fk = fk,
            FkModel = fkModel,
            FkInferred = fkInferred,
            DisplayBadge = GridColumn.DisplayBadgeOf(Details, Display, i),
            Numeric = category == ColumnCategory.Number && values is null && !named,
            Named = named,
            Sortable = ColumnCategories.IsSortable(category),
            Pinned = ColumnPinning.IsPinned(Details, Pinned, c.Name),
            Invisible = c.IsInvisible,
            Hidden = !ShowInvisible && !Details.ShownByDefault(c),
            Comment = c.Comment,
            // LOBs are not edited in the cell: they open the LOB editor (also to read them whole on a locked workspace).
            Editable = !lob && OracleTypeMapper.NotEditableReason(Details, c) is null,
            Lob = lob,
            Multiline = category == ColumnCategory.Text && (c.Length ?? 0) > 200,
            Options = values?.Options,
            Flags = values?.Flags is not null,
            UnknownText = values?.UnknownText,
        };
    }
}

/// <summary>
/// The values the cell editors of a table start from and check: the pending value over the loaded one, a new row's own,
/// an enum member's database value (review 3.76.0 structure, A15: was in <c>FerretGrid</c>; B17: the flags editor read
/// its boxes in two copies, for the stored and for a typed value).
/// </summary>
public sealed class TableCellEdits(TableDetails details, TablePresentation presentation, RowBlocks blocks, ChangeTracker? changes)
{
    /// <summary>Full value of a cell for the editor (pending value if any); null if the row is not loaded.</summary>
    public string? EditText(int rowIndex, string? newId, int column)
    {
        if (GridRows.NewRow(changes, newId) is { } added)
        {
            return EditText(column, added.ValueOf(column));
        }

        return blocks.At(rowIndex) is { } row
            ? EditText(column, changes?.Find(row.Key) is { } change ? change.ValueOf(column) : row.Values[column]) // a pending NULL is a value, too
            : null;
    }

    /// <summary>
    /// The flags editor of a cell (flags enum stored as its number), for its value or for <paramref name="typed"/> digits:
    /// which boxes there are, which are ticked, and the bits no member stands for as a box of their own – grid.js only shows
    /// them. Null if the cell cannot be edited.
    /// </summary>
    public FlagsEdit? FlagsEdit(int rowIndex, string? newId, int column, string? typed = null) =>
        EditText(rowIndex, newId, column) is { } text
            ? presentation.ValuesOf(column)?.FlagsEditOf(typed ?? text, nullAllowed: details.Columns[column].Nullable || newId is not null)
            : null;

    /// <summary>Enter in the editor: the message if the text cannot be taken (<paramref name="rowNotLoaded"/> for a row gone meanwhile).</summary>
    public string? Validate(int rowIndex, string? newId, int column, string text, string rowNotLoaded)
    {
        var info = details.Columns[column];
        if (GridRows.NewRow(changes, newId) is not null)
        {
            // Empty stays allowed while filling a new row (see ChangeTracker.SetValue).
            return string.IsNullOrEmpty(text) ? null : OracleTypeMapper.Parse(info, text).Error;
        }

        return blocks.At(rowIndex) is null ? rowNotLoaded : OracleTypeMapper.Parse(info, text).Error;
    }

    /// <summary>
    /// Whether two edit texts of a column mean the same value: "1,50" as typed and written comes back as "1,5" (third code review R24, P1).
    /// </summary>
    public static bool SameValue(ColumnInfo column, string one, string other) =>
        one == other || (Read(column, one) is { } a && Read(column, other) is { } b && OracleTypeMapper.ValuesEqual(a, b));

    private static object? Read(ColumnInfo column, string text) =>
        OracleTypeMapper.Parse(column, text) is { IsValid: true, Value: { } value } ? WrittenKey.AsStored(column, value) : null;

    /// <summary>The edit text; for enum and bool columns the member's database value as the member list has it.</summary>
    private string EditText(int column, object? value) =>
        presentation.ValuesOf(column)?.OptionOf(value) is { } option
            ? option.Value
            : OracleTypeMapper.EditText(details.Columns[column], value);
}
