using FerretSharp.Core.Connections;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>Opening and closing connections through the hub over a path that does not answer (deep review 3.83.0).</summary>
public sealed class HubSessionsTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Review 3.83.0, C11.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connections_close_side_by_side_also_at_the_end_of_the_app(bool atTheEnd)
    {
        var silent = new TaskCompletionSource();
        var closing = 0;
        _app.Services.GetRequiredService<IDatabaseConnector>().Opens(_ =>
        {
            var connection = FakeDatabase.Connection(FakeDatabase.Reader(TestApp.Kunden));
            connection.DisposeAsync().Returns(_ =>
            {
                Interlocked.Increment(ref closing);
                return new ValueTask(silent.Task);
            });
            return connection;
        });
        var test = await _app.OpenAsync(TestApp.Profile("Test"));
        var dev = await _app.OpenAsync(TestApp.Profile("Dev"));

        var ending = atTheEnd ? _app.Hub.DisposeAsync().AsTask() : _app.Hub.CloseAsync([test, dev]);

        await Wait.UntilAsync(() => Volatile.Read(ref closing) == 2, "both explorer sessions closing");
        silent.SetResult();
        await ending.WaitAsync(Wait.Limit, Ct);
    }

    /// <summary>Deep review 3.86.0 connection-sessions, A5: the exit waits five seconds in all, and a share that did not answer took them.</summary>
    [Fact]
    public async Task At_the_end_of_the_app_sessions_close_beside_a_save_that_does_not_answer()
    {
        var scope = await _app.OpenAsync(TestApp.Profile("Test"));
        var closed = new TaskCompletionSource();
        _app.OnClose = () =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        _app.WorkspaceStore.OnSave = _ => new TaskCompletionSource().Task;
        scope.Workspaces.UpdateTabs(scope.Workspaces.Active!.Id, [new TabState(TestApp.Kunden.Ref, TabMode.Data, [], [], [])], 0);

        var ending = _app.Hub.DisposeAsync().AsTask();

        await closed.Task.WaitAsync(Wait.Limit, Ct);
        await Wait.UntilAsync(() =>
        {
            _app.Time.Advance(WorkspaceManager.SaveWait);
            return ending.IsCompleted;
        }, "the end");
        await ending;
    }

    /// <summary>Review 3.83.0, C10.</summary>
    [Fact]
    public async Task Connecting_reads_the_schema_off_the_ui_thread()
    {
        using var ui = new UiThread();
        var onUi = false;
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Services.GetRequiredService<IDatabaseConnector>().Opens(_ =>
        {
            var reader = FakeDatabase.Reader(TestApp.Kunden);
            reader.GetTablesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                onUi |= ui.IsCurrent;
                read.TrySetResult();
                return (IReadOnlyList<FerretSharp.Core.Schema.TableSummary>)[TestApp.Kunden];
            });
            return FakeDatabase.Connection(reader);
        });
        var profile = TestApp.Profile("Test");
        _app.Secrets.SetPassword(profile.Id, "pw");

        await ui.RunAsync(() => _app.Lifecycle.ConnectAsync(profile));
        await read.Task.WaitAsync(Wait.Limit, Ct);
        await Wait.UntilAsync(() => _app.Hub.Find(profile.Id)!.Active.IsConnected, "connected");

        Assert.False(onUi);
    }
}
