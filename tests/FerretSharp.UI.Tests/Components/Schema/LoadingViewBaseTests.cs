using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>What every detail view gets from its base (review 3.84.0 schema-objects, OT1): only the latest answer counts, F5 while one hangs.</summary>
public sealed class LoadingViewBaseTests : ComponentTest
{
    private sealed class Probe : LoadingViewBase<string>
    {
        [Parameter]
        public Func<Task<string>> Read { get; set; } = null!;

        protected override Task<string> LoadAsync(SchemaCache schema, CancellationToken cancellationToken) => Read();

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, $"{Data}|{Error?.ErrorCode}|{Loading}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_older_answer_never_replaces_a_newer_one(bool olderFails)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        List<TaskCompletionSource<string>> reads = [new(), new()];
        var next = 0;
        var view = Render<Probe>(p => p.AddCascadingValue(scope.Active).AddCascadingValue(App.Shell).Add(v => v.Read, () => reads[next++].Task).Add(v => v.Version, 1));
        await Wait.UntilAsync(() => Volatile.Read(ref next) == 1, "the first read");
        view.Render(p => p.Add(v => v.Version, 2));
        await Wait.UntilAsync(() => Volatile.Read(ref next) == 2, "the second read");

        reads[1].SetResult("neu");
        await view.WaitForAssertionAsync(() => Assert.Equal("neu||False", view.Markup));
        if (olderFails)
        {
            reads[0].SetException(new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942"));
        }
        else
        {
            reads[0].SetResult("alt");
        }

        await view.InvokeAsync(() => Task.Delay(1, Ct)); // what follows the older read runs on the dispatcher before this
        view.Render();
        Assert.Equal("neu||False", view.Markup);
    }

    [Fact]
    public async Task A_failed_read_says_so()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var view = Render<Probe>(p => p.AddCascadingValue(scope.Active).AddCascadingValue(App.Shell)
            .Add(v => v.Read, () => throw new DatabaseException("ORA-00942: table or view does not exist", "ORA-00942")).Add(v => v.Version, 1));

        await view.WaitForAssertionAsync(() => Assert.Equal("|ORA-00942|False", view.Markup));
    }
}
