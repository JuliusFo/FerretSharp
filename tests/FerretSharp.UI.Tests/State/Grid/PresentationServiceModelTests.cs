using FerretSharp.Core.ClrModel;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The presentation follows the model of the connection, whichever thread reports it first.</summary>
public sealed class PresentationServiceModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Deep review 3.84.0 clr-model, MS14: the link is taken out while a model that has just loaded is compared with what the tables
    /// show. The comparison ended last, and the names of the unlinked model stayed.
    /// </summary>
    [Fact]
    public async Task A_model_taken_away_while_it_is_compared_does_not_come_back()
    {
        await using var app = new TestApp();
        using var folder = new TestFolder();
        var file = folder.Combine("shop.ferretmodel.json");
        await ModelFile.WriteAsync(file, new ModelExport(1, "8.0.0", "Shop.Ctx", "options", null,
        [
            new EntityExport("Shop.Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
                [new("Id", "int", false, false, "ID", null, null, null, false, null)], ["Id"], [], "Kunden"),
        ]), new ModelFileOrigin("Shop", "Debug", null, DateTimeOffset.UnixEpoch, null, null, "1.0.0"), Ct);
        var profile = TestApp.Profile("Test");
        await app.Connections.SaveAsync(profile, "pw", Ct);
        var scope = await app.OpenAsync(profile);
        var presentations = scope.Presentations;
        using var arrived = new ManualResetEventSlim();
        using var hold = new ManualResetEventSlim();
        var held = 0;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        presentations.Compared = () =>
        {
            presentations.Compared = null;
            held = Environment.CurrentManagedThreadId;
            arrived.Set();
            hold.Wait(Wait.Limit * 2, CancellationToken.None);
        };
        scope.Models.Changed += () =>
        {
            if (Environment.CurrentManagedThreadId == held)
            {
                ended.TrySetResult(); // called after the presentation, which listens longer: it is through
            }
        };
        await app.Connections.SaveAsync(profile with { ClrModelFile = file }, null, Ct);
        try
        {
            Assert.True(arrived.Wait(Wait.Limit, Ct));
            var unlinked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            scope.Models.Changed += () =>
            {
                if (scope.Models.State.Phase == ClrModelPhase.None)
                {
                    unlinked.TrySetResult(); // after the presentation, which listens longer
                }
            };
            await app.Connections.SaveAsync(profile, null, Ct);
            await unlinked.Task.WaitAsync(Wait.Limit, Ct);
        }
        finally
        {
            hold.Set();
        }

        await ended.Task.WaitAsync(Wait.Limit, Ct);
        Assert.Null(scope.Models.Mapping);
        Assert.Null(presentations.Mapping);
    }
}
