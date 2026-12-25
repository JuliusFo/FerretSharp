using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Testing;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>What the agent tools of WP-99 see of the open connections: the release and what the scope loaded.</summary>
public sealed class AgentConnectionsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();
    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AgentConnections Agents() =>
        new(_app.Hub, _app.Connections, new ReportExceptionSource(_app.Settings, _folder.Combine("report-exceptions.json")));

    /// <summary>A call that reads hears of it at once, whether the release was saved or the connection closed.</summary>
    [Fact]
    public async Task A_saved_or_closed_connection_is_told()
    {
        var profile = TestApp.Profile("erp-test") with { AgentAccess = AgentAccess.Schema };
        await _app.Connections.SaveAsync(profile, null, Ct);
        var scope = await _app.OpenAsync(profile);
        var agents = Agents();
        var told = new List<AgentAccess?>();
        void OnChanged() => told.Add(agents.Open.FirstOrDefault()?.Profile.AgentAccess);
        agents.Changed += OnChanged;

        await _app.Connections.SaveAsync(profile with { AgentAccess = AgentAccess.Off }, null, Ct);
        Assert.Contains(AgentAccess.Off, told);
        await _app.Lifecycle.DisconnectAsync(scope);
        Assert.Contains(null, told);

        agents.Changed -= OnChanged;
        var count = told.Count;
        await _app.Connections.SaveAsync(profile, null, Ct);
        Assert.Equal(count, told.Count);
    }

    public enum Saved { Unchanged, Withdrawn, WithdrawnAndProd, Deleted, WindowWithdrawn }

    /// <summary>
    /// Review WP-99: an open connection keeps its profile while a change of the session (here Prod) waits for reconnecting –
    /// the release came from that profile, so withdrawing it together with such a change kept the connection released.
    /// </summary>
    [Theory]
    [InlineData(Saved.Unchanged, AgentAccess.Schema)]
    [InlineData(Saved.Withdrawn, AgentAccess.Off)]
    [InlineData(Saved.WithdrawnAndProd, AgentAccess.Off)]
    [InlineData(Saved.Deleted, AgentAccess.Off)]
    [InlineData(Saved.WindowWithdrawn, AgentAccess.Schema)]
    public async Task A_release_withdrawn_in_the_dialog_applies_to_the_open_connection_at_once(Saved change, AgentAccess expected)
    {
        var profile = TestApp.Profile("erp-test") with { AgentAccess = AgentAccess.Schema, AgentUi = true };
        await _app.Connections.SaveAsync(profile, null, Ct);
        await _app.OpenAsync(profile);

        switch (change)
        {
            case Saved.Withdrawn:
                await _app.Connections.SaveAsync(profile with { AgentAccess = AgentAccess.Off }, null, Ct);
                break;
            case Saved.WithdrawnAndProd:
                await _app.Connections.SaveAsync(profile with { AgentAccess = AgentAccess.Off, Kind = ConnectionKind.Prod, ReadOnly = true }, null, Ct);
                break;
            case Saved.Deleted:
                await _app.Connections.DeleteAsync(profile.Id, Ct);
                break;
            case Saved.WindowWithdrawn: // M3: acting in the window, withdrawn together with a change that waits for reconnecting
                await _app.Connections.SaveAsync(profile with { AgentUi = false, Kind = ConnectionKind.Prod, ReadOnly = true }, null, Ct);
                break;
        }

        _app.Hub.UseSaved(_app.Connections.Profiles); // what the shell does on Connections.Changed

        var open = Assert.Single(Agents().Open);
        Assert.Equal(expected, open.Profile.AgentAccess);
        Assert.Equal(change == Saved.Unchanged, open.Profile.AgentUi);
        Assert.NotNull(open.Schema);
    }

    [Fact]
    public async Task A_connection_that_failed_to_connect_has_no_schema_and_one_without_a_project_no_code_use()
    {
        var profile = TestApp.Profile("erp-test") with { AgentAccess = AgentAccess.Schema };
        await _app.Connections.SaveAsync(profile, null, Ct);
        _app.Secrets.SetPassword(profile.Id, "pw");
        _app.FailOpen = () => new DatabaseException("ORA-01017: invalid username/password; logon denied", "ORA-01017");
        await _app.Window.Show(profile).Active.ConnectAsync(profile, Ct);

        var open = Assert.Single(Agents().Open);

        Assert.Null(open.Schema);
        Assert.Null(open.CodeUsage);
        Assert.Null(open.Rows);
    }

    /// <summary>
    /// WP-99 M2: a column hidden in the dialog is hidden at once, also while the open connection keeps its profile – the
    /// patterns of both count; a connection saved as Prod counts as Prod (E2E: run_select still ran until reconnecting);
    /// rows come from the agents' own session. Also moved into an own production environment (review WP-103).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Columns_hidden_and_Prod_set_in_the_dialog_apply_to_the_open_connection_at_once(bool ownEnvironment)
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", IsProduction: true);
        var production = ownEnvironment ? staging.Kind : ConnectionKind.Prod;
        await _app.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct);
        var profile = TestApp.Profile("erp-test") with { AgentAccess = AgentAccess.Data, AgentHiddenColumns = "*.EMAIL" };
        await _app.Connections.SaveAsync(profile, null, Ct);
        var scope = await _app.OpenAsync(profile);
        await _app.Connections.SaveAsync(profile with { AgentHiddenColumns = "*.IBAN", Kind = production, ReadOnly = true }, null, Ct);
        _app.Hub.UseSaved(_app.Connections.Profiles);

        var open = Assert.Single(Agents().Open);

        Assert.Equal(2, AgentHiddenColumns.Parse(open.Profile.AgentHiddenColumns).Count);
        Assert.Equal((production, true), (open.Profile.Kind, open.Profile.IsProduction));
        Assert.Equal(ConnectionKind.Test, scope.Active.Profile!.Kind); // the window's session keeps its profile
        Assert.Same(scope.Active.AgentRows, open.Rows);
        Assert.Same(scope.Active.AgentDiagnostics, open.Diagnostics);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _folder.Dispose();
    }
}
