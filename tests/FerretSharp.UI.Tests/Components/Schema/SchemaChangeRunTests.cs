using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>
/// Deep review 3.84.0 schema-objects, A1: while a DROP SYNONYM or a REVOKE ran, another row could be opened. The end of the first took the
/// second away with its confirmation, and the error of the first reached nobody – nor did it after the tab was closed.
/// </summary>
public sealed class SchemaChangeRunTests : ComponentTest
{
    private static readonly DatabaseException Refused = new("ORA-01031: insufficient privileges", "ORA-01031");

    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SchemaChangeRunTests()
    {
        Services.AddSingleton(Substitute.For<IFileSaveService>());
        App.Dictionary = reader =>
        {
            reader.GetSchemaSynonymsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            [
                new SchemaSynonym("APP_USER", "A", "ERP", "WEG", null, null, SynonymTargetState.Missing),
                new SchemaSynonym("APP_USER", "B", "ERP", "WEG", null, null, SynonymTargetState.Missing),
            ]);
            reader.GetSchemaGrantsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            [
                new SchemaObjectGrants(TestApp.Kunden.Ref, GrantObjectKind.Table,
                    [new ObjectGrant("U1", "SELECT", [], "APP_USER", false, false), new ObjectGrant("U2", "SELECT", [], "APP_USER", false, false)]),
                new SchemaObjectGrants(new TableRef("APP_USER", "FREI"), GrantObjectKind.Table, []),
            ]);
            reader.GetSynonymsAsync(Arg.Any<TableRef>(), Arg.Any<CancellationToken>()).Returns([]);
            reader.GetUserNamesAsync(Arg.Any<CancellationToken>()).Returns(["U1", "U2", "U3"]);
        };
    }

    private async Task<IRenderedComponent<SynonymListView>> SynonymsAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenSynonymList()!;
        var view = Render<SynonymListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.Equal(2, view.FindAll("tbody .link-btn").Count));
        return view;
    }

    /// <summary>Opens the row's change, confirms it and returns once its statement is at the database, where it is held.</summary>
    private async Task<Task> RunFirstRowAsync<T>(IRenderedComponent<T> view, string rowButton) where T : Microsoft.AspNetCore.Components.IComponent
    {
        var atDatabase = false;
        App.OnDdl = () =>
        {
            Volatile.Write(ref atDatabase, true);
            return _held.Task;
        };
        await FireAsync(view, rowButton, b => b.ClickAsync());
        await FireAsync(view, ".ddl-buttons .btn.primary", b => b.ClickAsync());
        var run = FireAsync(view, ".modal .danger-solid, .modal .btn.danger", b => b.ClickAsync());
        await Wait.UntilAsync(() => Volatile.Read(ref atDatabase), "the statement is at the database");
        return run;
    }

    [Fact]
    public async Task No_other_synonym_opens_until_the_drop_is_over_and_its_error_stays_with_it()
    {
        App.FailDdl = _ => Refused;
        var view = await SynonymsAsync();

        var run = await RunFirstRowAsync(view, "tbody tr:nth-child(1) .link-btn");

        await view.WaitForAssertionAsync(() => Assert.All(view.FindAll("tbody .link-btn"), b => Assert.True(b.HasAttribute("disabled"))));
        _held.SetResult();
        await run;

        await view.WaitForAssertionAsync(() => Assert.All(view.FindAll("tbody .link-btn"), b => Assert.False(b.HasAttribute("disabled"))));
        Assert.Contains("insufficient privileges", view.Find(".tab-error").TextContent, StringComparison.Ordinal);
        Assert.Contains("\"A\"", view.Find("pre.ddl-script").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_after_the_tab_was_closed_is_said()
    {
        App.FailDdl = _ => Refused;
        var view = await SynonymsAsync();
        var run = await RunFirstRowAsync(view, "tbody tr:nth-child(1) .link-btn");

        await DisposeComponentsAsync();
        _held.SetResult();
        await run;

        await Wait.UntilAsync(() => App.Shell.Work.Notices.Entries.Any(n => n.Text.StartsWith("APP_USER.A: Der Tab wurde geschlossen", StringComparison.Ordinal)), "the notice");
    }

    [Fact]
    public async Task No_other_revoke_opens_until_the_one_running_is_over()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenGrantList()!;
        var view = Render<GrantListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.Equal(["U1", "U2"], view.FindComponents<GrantRow>().Select(r => r.Instance.Grant.Grantee)));

        var run = await RunFirstRowAsync(view, "tbody .link-btn[title*='U1']");

        await view.WaitForAssertionAsync(() => Assert.All(view.FindComponents<GrantRow>(), r => Assert.True(r.Instance.Locked)));
        _held.SetResult();
        await run;
        await view.WaitForAssertionAsync(() => Assert.All(view.FindComponents<GrantRow>(), r => Assert.False(r.Instance.Locked)));
    }

    /// <summary>The list is worked out once per read and filter (A8); it still follows both.</summary>
    [Fact]
    public async Task The_list_of_privileges_follows_the_filter()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenGrantList()!;
        var view = Render<GrantListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.Equal(2, view.FindComponents<GrantRow>().Count));
        await view.WaitForAssertionAsync(() => Assert.Equal(["PUBLIC", "U1", "U2", "U3"], view.FindAll("datalist option").Select(o => o.GetAttribute("value"))));

        await FireAsync(view, ".grant-filter", e => e.InputAsync("u2"));
        Assert.Equal("U2", Assert.Single(view.FindComponents<GrantRow>()).Instance.Grant.Grantee);

        await FireAsync(view, ".tab-toolbar input[type=checkbox]", e => e.ChangeAsync(true));
        Assert.Empty(view.FindComponents<GrantRow>());
        Assert.Contains("FREI", view.Find("tbody").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("KUNDEN", view.Find("tbody").TextContent, StringComparison.Ordinal);
    }
}
