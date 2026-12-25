using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Settings;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>The presentation follows the model of the connection, whichever thread reports it first.</summary>
public sealed class PresentationServiceModelTests
{
    private static readonly TableRef Audit = new("APP_USER", "AUDIT_KUNDEN");
    private static readonly TableRef Land = new("APP_USER", "LAND");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>KUNDEN (with its audit table) and LAND, one enum column each.</summary>
    private static ModelExport Shop(string kunde = "Kunde", string property = "Art", string member = "Privat", string landProperty = "Zone")
    {
        EntityExport Entity(string name, string table, string enumProperty, string enumMember) => new("Shop." + name, "Shop." + name, false, null, table, null, null, null,
            [new(enumProperty, "Art", false, false, "ID", null, null, null, false, [new ValueMapping(enumMember, "1", "1")])], [enumProperty], []);
        return new(1, "8.0.0", "Shop.Ctx", "options", null, [Entity(kunde, "KUNDEN", property, member), Entity("Land", "LAND", landProperty, "Inland")]);
    }

    private static async Task<ConnectionScope> OpenShopAsync(TestApp app)
    {
        app.Tables = [TestApp.Kunden, new(Audit.Owner, Audit.Name, TableKind.Table), new(Land.Owner, Land.Name, TableKind.Table)];
        foreach (var table in app.Tables.Skip(1))
        {
            app.OtherDetails[table.Name] = app.KundenDetails with { Table = table };
        }

        var scope = await app.OpenWithProjectAsync(Shop());
        await Wait.UntilAsync(() => scope.Presentations.Version > 0, "the presentation to take the model"); // told right after the model is there
        return scope;
    }

    /// <summary>A build of the project: its model is read again.</summary>
    private static async Task BuildAsync(TestApp app, ConnectionScope scope, ModelExport model)
    {
        app.Services.GetRequiredService<IModelHostRunner>()
            .ReadModelAsync(Arg.Any<ClrProjectLink>(), Arg.Any<BuildOutput>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<string>?>())
            .Returns(new ModelHostResult(model, null));
        await scope.Models.LoadAsync();
    }

    /// <summary>
    /// ADR 0016: after a build only the views of the tables that read differently render again. One missed shows the old model; the
    /// audit table is named by its base table's entity and follows it (WP-63).
    /// </summary>
    [Fact]
    public async Task After_a_build_exactly_the_tables_that_read_differently_follow()
    {
        await using var app = new TestApp();
        var scope = await OpenShopAsync(app);
        var presentations = scope.Presentations;
        (bool Kunden, bool Audit, bool Land, bool Names) Since(int version) => (presentations.ChangedSince(version, TestApp.Kunden.Ref),
            presentations.ChangedSince(version, Audit), presentations.ChangedSince(version, Land), presentations.NamesChangedSince(version));

        var version = presentations.Version;
        await BuildAsync(app, scope, Shop());
        Assert.Equal(version, presentations.Version); // a new build that changed nothing shown

        await BuildAsync(app, scope, Shop(property: "Kundenart"));
        Assert.Equal((true, true, false, false), Since(version));

        version = presentations.Version;
        await BuildAsync(app, scope, Shop("Customer", "Kundenart"));
        Assert.Equal((true, true, false, true), Since(version)); // the explorer shows the entity's name

        version = presentations.Version;
        await app.Settings.UpdateAsync(s => s with { ClrNames = ClrNameDisplay.Front }, Ct);
        Assert.Equal((true, true, true, true), Since(version));

        // A tab in the background for many builds is further behind than what is remembered.
        version = presentations.Version;
        await BuildAsync(app, scope, Shop(landProperty: "Gebiet"));
        for (var build = 0; build < 20; build++)
        {
            await BuildAsync(app, scope, Shop(property: "Art" + build, landProperty: "Gebiet"));
        }

        Assert.Equal((true, true, true, true), Since(version));
    }

    [Fact]
    public async Task Names_and_values_come_from_the_model_as_it_is_now_and_none_with_c_sharp_names_off()
    {
        await using var app = new TestApp();
        var scope = await OpenShopAsync(app);
        var presentations = scope.Presentations;
        var name = presentations.NameFormatter();
        Assert.Equal("Privat (1)", name(app.KundenDetails, 0, 1m));

        await BuildAsync(app, scope, Shop(member: "Gewerbe"));

        Assert.Equal("Gewerbe (1)", name(app.KundenDetails, 0, 1m)); // beside a foreign key value of a grid that stayed open
        Assert.Equal("Art", presentations.For(app.OtherDetails[Audit.Name]).PropertyOf(0)?.Name);
        Assert.Equal(("Kunde", "Art", "Art"), (presentations.ShownEntityNameOf(TestApp.Kunden.Ref), presentations.ShownPropertyNameOf(TestApp.Kunden.Ref, "ID"),
            presentations.ShownPropertyNameOf(Audit, "ID")));

        await app.Settings.UpdateAsync(s => s with { ClrNames = ClrNameDisplay.Off }, Ct);

        Assert.Equal((null, null), (presentations.ShownEntityNameOf(TestApp.Kunden.Ref), presentations.ShownPropertyNameOf(TestApp.Kunden.Ref, "ID")));
        Assert.Equal("Kunde", presentations.EntityNameOf(TestApp.Kunden.Ref));
    }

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
