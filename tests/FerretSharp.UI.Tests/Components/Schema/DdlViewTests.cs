using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Components.Sql;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// Ctrl+F in the DDL view (small-ddl-search): the search of its editor – or, where GET_DDL failed and only the grants show,
/// a notice instead of nothing (review of the branch: the key stayed silent there, what the change was meant to end).
/// </summary>
public sealed class DdlViewTests : ComponentTest
{
    public DdlViewTests() => ComponentFactories.AddStub<GrantScript>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Find_opens_the_search_of_the_ddl_or_says_there_is_none(bool failed)
    {
        if (failed)
        {
            App.FailDdlRead = new DatabaseException("ORA-31603: object \"KUNDEN\" of type TABLE not found in schema", "ORA-31603");
        }

        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var monaco = JSInterop.SetupModule("./_content/FerretSharp.UI/js/monaco.js");
        var view = Render<DdlView>(p => p
            .Add(v => v.Details, App.KundenDetails)
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(App.Shell));
        view.WaitForAssertion(() => Assert.True(failed ? view.FindAll(".detail-error").Count == 1 : view.HasComponent<SqlViewer>()),
            TimeSpan.FromSeconds(5));

        await view.InvokeAsync(() => view.Instance.FindAsync());

        Assert.Equal(failed ? 0 : 1, monaco.Invocations.Count(i => i.Identifier == "find"));
        Assert.Equal(failed ? "Keine DDL zum Durchsuchen – sie ließ sich nicht lesen." : null, App.Shell.Notice?.Text);
    }
}
