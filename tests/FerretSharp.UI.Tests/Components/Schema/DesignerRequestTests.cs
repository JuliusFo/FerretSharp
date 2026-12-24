using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Display;
using FerretSharp.Core.Schema;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Workspaces;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.Components.Shell;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// "Create constraint" while the designer's DDL runs (code review of R18): the foreign key counted as run, or was gone with
/// the draft. In the whole tab: a run that changed the structure builds the view anew.
/// </summary>
public sealed class DesignerRequestTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public DesignerRequestTests()
    {
        Services.AddSingleton(new ScriptUsage(_folder.Combine("script-usage.json"), App.Time));
        Services.AddSingleton(new ConditionHistoryStore(_folder.Combine("condition-history")));
        Services.AddSingleton(Substitute.For<IClipboardService>());
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)] // the comment fails, nothing ran
    public async Task A_foreign_key_asked_for_during_a_run_is_in_the_draft_after_it(bool structureChanges, bool fails, bool renderedWhileReading)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenTable(TestApp.Kunden, TabMode.Structure)!;
        var view = Render<TabHost>(p => p.Add(h => h.Scope, scope).Add(h => h.Shell, App.Shell).Add(h => h.Lifecycle, App.Lifecycle).Add(h => h.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.True(view.HasComponent<ColumnsView>()));
        await view.InvokeAsync(() => view.FindAll("button").First(b => b.TextContent.Trim() == FerretSharp.UI.Resources.SchemaViewText.Designer_Edit).ClickAsync());
        await view.WaitForElementAsync("textarea[aria-label='Kommentar']");
        await view.InvokeAsync(() => view.Find("textarea[aria-label='Kommentar']").InputAsync("neu"));
        var (ddl, schema) = (new TaskCompletionSource(), new TaskCompletionSource());
        App.OnDdl = () => ddl.Task;
        App.FailDdl = _ => fails ? new DatabaseException("ORA-00054: resource busy", "ORA-00054") : null;
        var run = view.InvokeAsync(async () =>
        {
            await view.FindAll(".designer-head button").Single(b => b.TextContent.Trim() == "Ausführen").ClickAsync();
            await view.Find(".modal .danger-solid").ClickAsync();
        });
        await view.WaitForElementAsync(".run-progress");

        await view.InvokeAsync(() =>
        {
            tab.RequestForeignKey(new ForeignKeyInfo("FK", TestApp.Kunden.Ref, ["ID"], new TableRef("APP_USER", "LAND"), ["ID"], FkSource.ClrModel));
            tab.OpenDesignerAt = DesignerSection.Constraints;
            App.Shell.NotifyChanged();
        });
        Assert.Empty(tab.Designer!.Draft.AddedConstraints);
        if (structureChanges)
        {
            App.KundenDetails = App.KundenDetails with { Columns = [App.KundenDetails.Columns[0] with { Comment = "neu" }, .. App.KundenDetails.Columns.Skip(1)] };
        }

        App.HoldTables = () => schema.Task;
        ddl.SetResult();
        if (renderedWhileReading)
        {
            await view.WaitForAssertionAsync(() => Assert.Contains("das Schema wird neu gelesen", view.Markup, StringComparison.Ordinal));
            await view.InvokeAsync(App.Shell.NotifyChanged);
        }

        schema.SetResult();
        await run;
        await view.InvokeAsync(App.Shell.NotifyChanged);

        await view.WaitForAssertionAsync(() => Assert.Single(tab.Designer!.Draft.AddedConstraints));
        await view.InvokeAsync(App.Shell.NotifyChanged);
        Assert.Null(tab.OpenDesignerAt);
        Assert.Empty(tab.TakeForeignKeys()); // nothing left for a later "Edit"
        Assert.Equal(fails, tab.Designer!.Draft.Columns.Any(c => c.IsChanged)); // a new draft, unless the old one is still to do
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }

    /// <summary>The tab as the shell shows it: rendered with every change of its state.</summary>
    private sealed class TabHost : ComponentBase, IDisposable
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
}
