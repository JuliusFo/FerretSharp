using FerretSharp.Core.Data;
using FerretSharp.Core.Forms;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review 3.76.0 structure, A15 (B16): the form's actions of the table and the query result in one place – each grid had its
/// copy, and they drifted. Whether opening selects the row stays each grid's own (decision of the user, question 7).
/// </summary>
public sealed class GridFormActionsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();
    private readonly Host _host = new();

    private sealed class Host : IFormHost, IFocusGrid
    {
        public bool HasForm { get; init; } = true;
        public bool FormShown { get; set; }
        public IFocusGrid? Grid => this;
        public GridCell? Focused { get; set; }
        /// <summary>Each focusing with whether it kept the focus where it was: closing must not (code review, it went back to the dialog).</summary>
        public List<(GridCell Cell, bool KeepFocus, bool Select)> Focusings { get; } = [];

        public Task SetFormOpenAsync(bool open)
        {
            FormShown = open;
            return Task.CompletedTask;
        }

        public FormRow? RowAt(int rowIndex) => new(new RowData(RowKey.None.Instance, [rowIndex]), null);

        public Task FocusRowAsync(GridCell cell, bool keepFocus, bool select = false)
        {
            Focusings.Add((cell, keepFocus, select));
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)] // the table: the row gets the focus only
    [InlineData(true)] // the query result: it is selected too
    public async Task Opening_the_form_on_a_row_focuses_it_and_selects_it_as_the_grid_says(bool selectsRow)
    {
        var actions = new GridFormActions(_app.Shell, _host, selectsRow);

        await actions.OpenAsync(7, 2);

        Assert.True(_host.FormShown);
        Assert.Equal([(new GridCell(7, null, 2), false, selectsRow)], _host.Focusings);
    }

    [Fact]
    public async Task Alt_enter_opens_and_closes_the_form_and_closing_goes_back_to_the_row_it_showed()
    {
        var actions = new GridFormActions(_app.Shell, _host, selectsRow: false);
        _host.Focused = new GridCell(3, null, 1);

        await actions.KeyAsync([3]);
        Assert.True(_host.FormShown);
        Assert.Empty(_host.Focusings);

        await actions.KeyAsync([3]);
        Assert.False(_host.FormShown);
        Assert.Equal([(new GridCell(3, null, 1), false, false)], _host.Focusings);
    }

    [Fact]
    public async Task Alt_enter_on_several_selected_rows_compares_them_and_leaves_the_form()
    {
        var actions = new GridFormActions(_app.Shell, _host, selectsRow: false);

        await actions.KeyAsync([4, 5]);

        Assert.NotNull(actions.Compared);
        Assert.False(_host.FormShown);
    }

    /// <summary>
    /// E2E R12: Escape or ✕ closed the comparison, and the focus fell to the page instead of the grid. It goes back to the
    /// focused cell, without one to the first compared row; the selection stays.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_the_comparison_puts_the_keyboard_back_in_the_grid_where_it_was(bool focused)
    {
        var actions = new GridFormActions(_app.Shell, _host, selectsRow: true);
        _host.Focused = focused ? new GridCell(5, null, 2) : null;
        await actions.KeyAsync([4, 5]);

        await actions.CloseComparisonAsync();
        await actions.CloseComparisonAsync(); // a second Escape focuses nothing

        Assert.Null(actions.Compared);
        Assert.Equal([(focused ? new GridCell(5, null, 2) : new GridCell(4, null, null), false, false)], _host.Focusings);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
