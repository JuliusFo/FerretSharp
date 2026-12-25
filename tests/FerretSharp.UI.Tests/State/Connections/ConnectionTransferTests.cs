using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-35: the export selection and asking for the password of a connection without one (imported).</summary>
public sealed class ConnectionTransferTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static readonly ConnectionProfile ErpDev = TestApp.Profile("ERP Dev", ConnectionKind.Dev) with { Group = "ERP" };
    private static readonly ConnectionProfile ErpTest = TestApp.Profile("ERP Test") with { Group = "erp " };
    private static readonly ConnectionProfile Kasse = TestApp.Profile("Kasse") with { Group = "Kasse" };
    private static readonly ConnectionProfile Loose = TestApp.Profile("Lose");

    [Fact]
    public void Export_starts_with_all_connections_or_only_the_requested_group()
    {
        var all = new ConnectionExportSelection([ErpDev, ErpTest, Kasse, Loose], new ConnectionExportRequest());
        var erp = new ConnectionExportSelection([ErpDev, ErpTest, Kasse, Loose], new ConnectionExportRequest(OnlyGroup: true, "ERP"));
        var ungrouped = new ConnectionExportSelection([ErpDev, ErpTest, Kasse, Loose], new ConnectionExportRequest(OnlyGroup: true, null));

        Assert.Equal(4, all.SelectedCount);
        Assert.Equal(["ERP Dev", "ERP Test"], erp.Selected.Select(p => p.Name));
        Assert.Equal(["Lose"], ungrouped.Selected.Select(p => p.Name));
    }

    [Fact]
    public void Group_check_box_selects_all_of_the_group_unless_all_are_selected()
    {
        var selection = new ConnectionExportSelection([ErpDev, ErpTest, Kasse], new ConnectionExportRequest(OnlyGroup: true, "Kasse"));
        var erp = selection.Groups.Single(g => g.Name == "ERP");

        Assert.Equal(0, selection.SelectedIn(erp));
        selection.Set(ErpDev, true);
        Assert.Equal(1, selection.SelectedIn(erp));

        selection.ToggleGroup(erp);
        Assert.Equal(2, selection.SelectedIn(erp));

        selection.ToggleGroup(erp);
        Assert.Equal(0, selection.SelectedIn(erp));
        Assert.Equal(["Kasse"], selection.Selected.Select(p => p.Name));
    }

    [Fact]
    public void All_and_none_act_on_the_shown_connections_and_hidden_ones_keep_their_selection()
    {
        var selection = new ConnectionExportSelection([ErpDev, ErpTest, Kasse], new ConnectionExportRequest()) { Query = "kasse" };

        selection.SetShown(false);

        Assert.Equal(["ERP Dev", "ERP Test"], selection.Selected.Select(p => p.Name));
        Assert.Equal(2, selection.CountOf(new ConnectionGroup("ERP", [])));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImportFile FileOf(ConnectionProfile colleague, params ConnectionEnvironment[] environments) => ConnectionImportReader.Read(
        System.Text.Encoding.UTF8.GetBytes(FerretSharpConnections.Export([colleague with { Id = Guid.NewGuid() }], includeLocalPaths: false, ConnectionEnvironments.Default.With(environments))), Ct);

    /// <summary>
    /// Deep review 3.84.0 outside-input, OI1: the import wrote the overwritten connection back as it was when the preview opened –
    /// a release for agents taken back in another window meanwhile, or read-only set there, was undone without a word.
    /// </summary>
    [Fact]
    public async Task An_import_never_brings_back_what_another_window_changed_meanwhile()
    {
        var own = TestApp.Profile("ERP") with { AgentAccess = AgentAccess.Data, AgentUi = true };
        await _app.Connections.SaveAsync(own, null, Ct);
        var transfer = new ConnectionTransfer(_app.Connections, "");
        var plan = transfer.Plan(FileOf(own));
        Assert.Single(plan.Rows).Selected = true;

        await _app.Connections.SaveAsync(own with { AgentAccess = AgentAccess.Off, AgentUi = false, ReadOnly = true }, null, Ct);
        var first = await transfer.ImportAsync(plan, Ct);

        var saved = Assert.Single(_app.Connections.Profiles);
        Assert.Equal((AgentAccess.Off, false, true), (saved.AgentAccess, saved.AgentUi, saved.ReadOnly));
        Assert.Equal(0, first.Saved);
        Assert.True(Assert.Single(first.Renewed!.Rows) is { Selected: true, ReadOnly: true }); // the new preview says it …
        Assert.Equal(1, (await transfer.ImportAsync(first.Renewed, Ct)).Saved);
        saved = Assert.Single(_app.Connections.Profiles);
        Assert.Equal((AgentAccess.Off, false, true), (saved.AgentAccess, saved.AgentUi, saved.ReadOnly)); // … and nothing is loosened
    }

    /// <summary>
    /// OI1: deleted meanwhile, it came back with its old id and release; one made meanwhile (the same file imported in two windows)
    /// is not overwritten unseen, nor added twice.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_import_asks_again_when_a_connection_was_deleted_or_made_meanwhile(bool deleted)
    {
        var own = TestApp.Profile("ERP") with { AgentAccess = AgentAccess.Data };
        var transfer = new ConnectionTransfer(_app.Connections, "");
        if (deleted)
        {
            await _app.Connections.SaveAsync(own, null, Ct);
        }

        var plan = transfer.Plan(FileOf(own));
        var row = Assert.Single(plan.Rows);
        row.SetKind(ConnectionKind.Dev);
        row.Selected = true;
        await (deleted ? _app.Connections.DeleteAsync(own.Id, Ct) : _app.Connections.SaveAsync(own, null, Ct));

        var renewed = (await transfer.ImportAsync(plan, Ct)).Renewed!;

        Assert.Equal(deleted ? 0 : 1, _app.Connections.Profiles.Count);
        var now = Assert.Single(renewed.Rows);
        Assert.Equal((deleted, ConnectionKind.Dev), (now.Selected, now.Kind));
        if (deleted)
        {
            await transfer.ImportAsync(renewed, Ct);
            var saved = Assert.Single(_app.Connections.Profiles);
            Assert.NotEqual(own.Id, saved.Id);
            Assert.Equal(AgentAccess.Off, saved.AgentAccess);
        }
    }

    /// <summary>OI1: what the code index saved in the background was dropped the same way – taken over, nothing to ask about.</summary>
    [Fact]
    public async Task An_import_keeps_the_solution_found_in_the_background()
    {
        var own = TestApp.Profile("ERP") with { ClrProject = new ClrProjectLink(@"C:\Dev\Erp.csproj") };
        await _app.Connections.SaveAsync(own, null, Ct);
        var transfer = new ConnectionTransfer(_app.Connections, "");
        var plan = transfer.Plan(FileOf(own with { Name = "ERP neu" }));
        Assert.Single(plan.Rows).Selected = true;

        await _app.Connections.SetCodeSolutionAsync(own.Id, @"C:\Dev\Erp.sln", Ct);
        await transfer.ImportAsync(plan, Ct);

        var saved = Assert.Single(_app.Connections.Profiles);
        Assert.Equal(("ERP neu", @"C:\Dev\Erp.sln"), (saved.Name, saved.CodeSolution));
    }

    /// <summary>
    /// Deep review 3.84.0 outside-input, OI3: a file's environment called like the built-in production one, but without its flag, stood
    /// in the list with the same text; so did a name that ends like the mark of a production one.
    /// </summary>
    [Theory]
    [InlineData("Produktion", false, "Produktion (2)")]
    [InlineData("Produktion\u3164", false, "Produktion (2)")] // fillers nobody sees (code review R23, 3)
    [InlineData("Produktion\u2800", false, "Produktion (2)")]
    [InlineData("Produktion\uFE0F", false, "Produktion (2)")]
    [InlineData("Produktion", true, "Produktion")]
    [InlineData("Abnahme · Prod", false, "Abnahme")]
    [InlineData("Abnahme · Prod · PROD ", false, "Abnahme")]
    [InlineData("Nicht-Prod", false, "Nicht-Prod")]
    [InlineData("Abnahme", true, "Abnahme · Prod")]
    public void A_files_environment_never_looks_like_production_without_being_it(string name, bool production, string shown)
    {
        var environment = new ConnectionEnvironment(ConnectionKind.FromId("env-x"), name, production ? null : "PROD", IsProduction: production);

        var plan = new ConnectionTransfer(_app.Connections, "").Plan(FileOf(TestApp.Profile("ERP") with { Kind = environment.Kind, ReadOnly = false }, environment));
        var row = Assert.Single(plan.Rows);

        Assert.Equal(shown, ConnectionKindInfo.Choice(plan.Environments.Of(row.Kind)));
        Assert.Equal(production, row.ReadOnly);
        Assert.Equal(production ? row.Kind.IsBuiltIn ? "PROD" : "" : "", plan.Environments.Of(row.Kind).ShortLabel);
        Assert.Equal(plan.Environments.All.Count, plan.Environments.All.Select(ConnectionKindInfo.Choice).Distinct().Count());
    }

    [Fact]
    public async Task Connecting_without_a_password_asks_for_it_and_stays_on_the_page()
    {
        var profile = TestApp.Profile("Importiert");

        _app.Shell.Connect(profile);
        await _app.Lifecycle.ConnectAsync(profile);

        Assert.Equal(new PasswordRequest(profile, ShowWhenConnected: true), _app.Shell.PendingPassword);
        Assert.Equal(ShellPage.Connections, _app.Shell.Page);
        Assert.Null(_app.Hub.Find(profile.Id));
    }

    /// <summary>
    /// Review of WP-35: a page that connects on its own (app statements, schema comparison) stays – before, the shell jumped
    /// to the page of an earlier <c>Connect</c>, and the page that asked was gone.
    /// </summary>
    [Fact]
    public async Task A_page_that_connects_on_its_own_stays_when_the_password_is_asked_for()
    {
        var earlier = TestApp.Profile("Früher");
        _app.Connections.SetPassword(earlier.Id, "pw", remember: false);
        _app.Shell.Connect(earlier); // from the connections page, long ago
        await _app.Lifecycle.ConnectAsync(earlier);
        _app.Shell.ShowAppStatements();
        var imported = TestApp.Profile("Importiert");

        await _app.Lifecycle.ConnectAsync(imported); // "look it up in the database"

        Assert.Equal(new PasswordRequest(imported, ShowWhenConnected: false), _app.Shell.PendingPassword);
        Assert.Equal(ShellPage.AppStatements, _app.Shell.Page);
    }

    [Fact]
    public void The_page_a_connect_came_from_is_taken_once_and_only_for_that_connection()
    {
        var profile = TestApp.Profile("A");
        _app.Shell.ShowSettings();
        _app.Shell.Connect(profile);

        Assert.Null(_app.Shell.TakeConnectOrigin(Guid.NewGuid())); // another connection: nothing, and gone
        _app.Shell.ShowSettings();
        _app.Shell.Connect(profile);
        Assert.Equal<ShellPage?>(ShellPage.Settings, _app.Shell.TakeConnectOrigin(profile.Id));
        Assert.Null(_app.Shell.TakeConnectOrigin(profile.Id));
    }

    [Fact]
    public async Task With_a_password_for_this_run_the_connection_opens_and_nothing_is_saved()
    {
        var profile = TestApp.Profile("Importiert");
        _app.Connections.SetPassword(profile.Id, "pw", remember: false);
        _app.Shell.Connect(profile);
        await _app.Lifecycle.ConnectAsync(profile);

        Assert.Null(_app.Shell.PendingPassword);
        Assert.Equal(ShellPage.Explorer, _app.Shell.Page);
        Assert.NotNull(_app.Hub.Find(profile.Id));
        Assert.Empty(_app.Secrets.Passwords);
    }

    /// <summary>Review 3.31.0, A8: an open connection edited to Prod kept writing without the Prod protection until disconnected.</summary>
    [Fact]
    public async Task Reconnecting_after_an_edit_applies_the_saved_profile()
    {
        var profile = TestApp.Profile("ERP", ConnectionKind.Dev);
        await _app.OpenAsync(profile);
        var prod = profile with { Kind = ConnectionKind.Prod, ReadOnly = true };
        Assert.False(profile.AppliesAtOnce(prod));
        Assert.True(profile.AppliesAtOnce(profile with { Name = "ERP neu", Group = "Kunde" }));

        _app.Shell.OfferReconnect(prod);
        await _app.Lifecycle.ReconnectChangedAsync(prod);

        Assert.Null(_app.Shell.ReconnectOffer);
        var scope = _app.Hub.Find(profile.Id)!;
        await ConnectedAsync(scope);
        Assert.Equal(ConnectionKind.Prod, scope.Profile!.Kind);
        Assert.False(scope.Workspaces.IsWritable(scope.Workspaces.Active!.Id));
    }

    [Fact]
    public async Task Reconnecting_after_an_edit_asks_about_uncommitted_work_first()
    {
        var profile = TestApp.Profile("ERP", ConnectionKind.Dev);
        var scope = await _app.OpenAsync(profile);
        _app.AddPendingWork(scope);

        await _app.Lifecycle.ReconnectChangedAsync(profile with { ReadOnly = true });

        Assert.NotNull(_app.Lifecycle.PendingLeave);
        Assert.Same(scope, _app.Hub.Find(profile.Id));
        Assert.False(scope.Profile!.ReadOnly);
    }

    private static async Task ConnectedAsync(ConnectionScope scope)
    {
        var connected = new TaskCompletionSource();
        void Check()
        {
            if (scope.Active.IsConnected)
            {
                connected.TrySetResult();
            }
        }

        scope.Active.Changed += Check;
        Check();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        scope.Active.Changed -= Check;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>WP-66: "Export connection…" from a connection's menu starts with that one; the groups follow the user's order.</summary>
    [Fact]
    public void Export_of_one_connection_selects_only_it_in_the_users_group_order()
    {
        var one = new ConnectionExportSelection([ErpDev, ErpTest, Kasse, Loose], new ConnectionExportRequest(OnlyGroup: true, "ERP", Kasse.Id), ["Kasse"]);

        Assert.Equal(["Kasse"], one.Selected.Select(p => p.Name));
        Assert.Equal(["Kasse", "ERP", null], one.Groups.Select(g => g.Name));
    }
}
