using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FerretSharp.UI.Tests.Components;

/// <summary>The tab as the shell shows it: rendered with every change of its state.</summary>
internal sealed class TabHost : ComponentBase, IDisposable
{
    [Parameter]
    public ConnectionScope Scope { get; set; } = null!;

    [Parameter]
    public ShellState Shell { get; set; } = null!;

    [Parameter]
    public WorkspaceLifecycle Lifecycle { get; set; } = null!;

    [Parameter]
    public WorkspaceTab Tab { get; set; } = null!;

    protected override void OnInitialized() => Shell.Changed += Again;

    private void Again() => _ = InvokeAsync(StateHasChanged);

    public void Dispose() => Shell.Changed -= Again;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        RenderFragment content = b =>
        {
            b.OpenComponent<TabContent>(0);
            b.AddAttribute(1, nameof(TabContent.Tab), Tab);
            b.CloseComponent();
        };
        content = With(Scope.Active, With(Scope.Workspaces, With(Scope.Models, With(Scope.Presentations, With(Scope.Usage, With(Shell, With(Lifecycle, content)))))));
        content(builder);
    }

    private static RenderFragment With<T>(T value, RenderFragment content) => b =>
    {
        b.OpenComponent<CascadingValue<T>>(0);
        b.AddAttribute(1, nameof(CascadingValue<T>.Value), value);
        b.AddAttribute(2, nameof(CascadingValue<T>.ChildContent), content);
        b.CloseComponent();
    };
}
