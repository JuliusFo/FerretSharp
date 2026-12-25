using Bunit;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>What the "Indexes" view reads for the draft of a new index.</summary>
public sealed class IndexesViewTests : ComponentTest
{
    public IndexesViewTests() => Services.AddSingleton(Substitute.For<IFileSaveService>());

    /// <summary>Code review of WP-67: the reads went on in the explorer session after the view was closed.</summary>
    [Fact]
    public async Task Closing_the_view_ends_the_reads_of_an_open_draft()
    {
        var (reading, ended) = (false, false);
        App.OnNamesElsewhere = async token =>
        {
            Volatile.Write(ref reading, true);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                Volatile.Write(ref ended, true);
            }
        };
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var view = Render<IndexesView>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(scope.Models)
            .AddCascadingValue(scope.Usage)
            .AddCascadingValue(scope.Presentations)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.Details, App.KundenDetails)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id));
        await view.WaitForElementAsync(".structure-columns-head .btn");
        var opened = FireAsync(view, ".structure-columns-head .btn", e => e.ClickAsync());
        await Wait.UntilAsync(() => Volatile.Read(ref reading), "the names are read");

        await DisposeComponentsAsync();

        await Wait.UntilAsync(() => Volatile.Read(ref ended), "the read ended");
        await opened;
    }
}
