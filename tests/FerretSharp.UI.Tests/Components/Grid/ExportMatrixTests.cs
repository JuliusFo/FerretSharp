using Bunit;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Grid;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Grid;

/// <summary>Which rows and columns each field of the export matrix writes (deep review 3.83.0 copy-export-restore, C4): "all" could have written the selected ones.</summary>
public sealed class ExportMatrixTests : ComponentTest
{
    private readonly TestFolder _folder = new();
    private readonly IFileSaveService _files = Substitute.For<IFileSaveService>();
    private readonly IClipboardService _clipboard = Substitute.For<IClipboardService>();

    private static ColumnInfo Col(string name, bool isVirtual = false) => new(name, "VARCHAR2", 50, false, null, null, true, false, null, 1, IsVirtual: isVirtual);

    private static readonly TableDetails Table = new(TestApp.Kunden, [Col("A"), Col("B"), Col("C")], [], [], false);

    private static RowData Row(string value) => new(RowKey.None.Instance, [value + "a", value + "b", value + "c"]);

    private IRenderedComponent<ExportMatrix> Render(Func<TableDetails, Task<InsertTarget?>>? complete = null)
    {
        _files.AskPathAsync(default!, default!).ReturnsForAnyArgs(call => _folder.Combine(call.ArgAt<string>(0)));
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var export = new ExportActions(App.Shell, new DomModule(JSInterop.JSRuntime), _clipboard, _files, 0, () => Task.CompletedTask, new ListLogger(), null);
        var all = new AllRowsExport("Alle", RowExport.FromRows([Row("1"), Row("2"), Row("3")]), 3, () => new AllRowsExcel(ExportColumn.Raw(Table), null), Guid.NewGuid()) { Pending = () => 2 };
        return Render<ExportMatrix>(p => p
            .Add(m => m.Export, export).Add(m => m.Table, Table).Add(m => m.Shown, [0, 2]).Add(m => m.Rows, [Row("1")]).Add(m => m.FileName, "KUNDEN")
            .Add(m => m.XlsxColumns, ExportColumn.Raw(Table, [0, 2])).Add(m => m.InsertTable, Table).Add(m => m.InsertFile, true).Add(m => m.CompleteInsertTable, complete)
            .Add(m => m.AllRows, all));
    }

    private static Task ClickAsync(IRenderedComponent<ExportMatrix> matrix, string label, int index = 0) =>
        matrix.InvokeAsync(() => matrix.FindAll("button.matrix-cell").Where(b => b.GetAttribute("aria-label") == label).ElementAt(index).ClickAsync());

    private Task<string> FileAsync(string name) => File.ReadAllTextAsync(_folder.Combine(name), Ct);

    [Fact]
    public async Task Selected_and_all_rows_are_the_ones_their_column_says()
    {
        var matrix = Render();

        await ClickAsync(matrix, GridText.GridMenu_SaveCsv);
        Assert.Equal("A;C\r\n1a;1c\r\n", await FileAsync("KUNDEN.csv"));

        await ClickAsync(matrix, GridText.GridMenu_SaveCsv, 1);
        Assert.Equal("A;C\r\n1a;1c\r\n2a;2c\r\n3a;3c\r\n", await FileAsync("KUNDEN.csv"));
        Assert.Equal(ColumnValueCopies.PendingLeftOut(2), App.Shell.Notice!.Warnings); // what the read does not have (A12)

        await ClickAsync(matrix, GridText.GridMenu_CopyMarkdown);
        Assert.Equal("| A | C |\n| --- | --- |\n| 1a | 1c |\n", Dom.Invocations["copyText"][^1].Arguments[0]);
    }

    /// <summary>A13: the INSERT script goes the way of the other files – in the background, whole or not at all – and takes every column of the table.</summary>
    [Fact]
    public async Task The_insert_script_writes_what_the_completed_table_says()
    {
        var matrix = Render(table => Task.FromResult<InsertTarget?>(new InsertTarget(table with { Columns = [table.Columns[0], table.Columns[1] with { IsVirtual = true }, table.Columns[2]] })));

        await ClickAsync(matrix, GridText.GridMenu_SaveInsert);
        Assert.Contains("(\"A\", \"C\") VALUES ('1a', '1c');", await FileAsync("KUNDEN.sql"), StringComparison.Ordinal);

        await ClickAsync(matrix, GridText.GridMenu_CopyInsert);
        Assert.Contains("(\"A\", \"C\") VALUES ('1a', '1c');", (string)Dom.Invocations["copyText"][^1].Arguments[0]!, StringComparison.Ordinal);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _folder.Dispose();
    }
}
