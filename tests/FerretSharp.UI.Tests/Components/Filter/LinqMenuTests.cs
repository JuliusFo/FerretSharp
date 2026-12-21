using Bunit;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Data;
using FerretSharp.Core.Query;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Filter;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Filter;

/// <summary>"C#" at the filter bar (WP-15): what the notice says about filters it could not take over.</summary>
public sealed class LinqMenuTests : ComponentTest
{
    /// <summary>KUNDEN with only the property Id: a filter on another column is not taken over.</summary>
    private static readonly ModelExport Model = new(1, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
    ]);

    /// <summary>Review WP-110, M2: the warning names the filter with its value; the notice history keeps it out on Prod.</summary>
    [Fact]
    public async Task A_filter_not_taken_over_on_prod_leaves_its_value_out_of_the_notice_history()
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        App.KundenDetails = App.KundenDetails with
        {
            Columns = [.. App.KundenDetails.Columns, new ColumnInfo("NAME", "VARCHAR2", 50, true, null, null, true, false, null, 2)],
        };
        var scope = await App.OpenWithProjectAsync(Model, ConnectionKind.Prod);
        IReadOnlyList<FilterCondition> filters = [new("NAME", FilterOperator.Equals, ["Müller"])];
        var menu = Render<LinqMenu>(p => p
            .Add(m => m.Details, App.KundenDetails)
            .Add(m => m.Filters, () => filters)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell));

        for (var entry = 0; entry < 2; entry++) // copy, open in the console
        {
            await FireAsync(menu, "button", b => b.ClickAsync(new MouseEventArgs()));
            await menu.InvokeAsync(() => menu.FindAll(".ctx-menu button")[entry].ClickAsync(new MouseEventArgs()));

            Assert.Contains("Müller", Assert.Single(App.Shell.Notice!.Warnings));
            Assert.Equal(entry + 1, App.Shell.Work.Notices.Entries.Sum(e => e.Count));
            Assert.All(App.Shell.Work.Notices.Entries, e => Assert.Empty(e.Warnings));
        }
    }
}
