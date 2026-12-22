using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// Review WP-103, finding 1: the production flag of an environment changed while its connections are open. More protection
/// applies at once (masking, confirmations, the red frame read <c>Active.Profile</c>); less waits for a new connection – and
/// "Reconnect" in the banner takes the profile as saved, not the lost session's.
/// </summary>
public sealed class EnvironmentFlagTests : IAsyncDisposable
{
    private static readonly ConnectionEnvironment Staging = new(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3);
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task SaveFlagAsync(bool production) =>
        _app.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, Staging with { IsProduction = production }], Ct);

    [Fact]
    public async Task The_flag_set_applies_to_the_open_session_at_once_taken_away_only_after_reconnecting()
    {
        await SaveFlagAsync(false);
        await _app.Connections.SaveAsync(TestApp.Profile("ERP Staging", Staging.Kind) with { ReadOnly = false }, null, Ct);
        var scope = await _app.OpenAsync(_app.Connections.Profiles.Single());
        Assert.False(_app.Lifecycle.IsProd);

        await SaveFlagAsync(true);
        _app.Hub.UseSaved(_app.Connections.Profiles);

        Assert.True(scope.Active.Profile!.IsProduction);
        Assert.True(_app.Lifecycle.IsProd);
        Assert.False(scope.Active.Profile.ReadOnly); // read-only stays at the connection

        await SaveFlagAsync(false);
        _app.Hub.UseSaved(_app.Connections.Profiles);

        Assert.True(scope.Active.Profile!.IsProduction); // until the next connection

        scope.Active.ReportLost(TestApp.LostError());
        await _app.Lifecycle.ReconnectAsync(scope.Active.Profile!); // what the banner passes

        await Wait.UntilAsync(() => scope.Active.Status == ConnectionStatus.Connected && scope.Active.Profile?.IsProduction == false,
            "the reconnected session in the saved environment");
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
