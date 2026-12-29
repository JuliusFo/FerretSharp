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

    private async Task<IRenderedComponent<GrantListView>> GrantsAsync()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenGrantList()!;
        var view = Render<GrantListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));
        await view.WaitForAssertionAsync(() => Assert.Equal(["U1", "U2"], view.FindComponents<GrantRow>().Select(r => r.Instance.Grant.Grantee)));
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

        var run = await RunFirstRowAsync(view, "tbody .link-btn");

        await view.WaitForAssertionAsync(() => Assert.All(view.FindAll("tbody .link-btn"), b => Assert.True(b.HasAttribute("disabled"))));
        _held.SetResult();
        await run;

        await view.WaitForAssertionAsync(() => Assert.All(view.FindAll("tbody .link-btn"), b => Assert.False(b.HasAttribute("disabled"))));
        Assert.Contains("insufficient privileges", view.Find(".tab-error").TextContent, StringComparison.Ordinal);
        Assert.Contains("\"A\"", view.Find("pre.ddl-script").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_cancelled_by_closing_the_tab_is_said()
    {
        App.FailDdl = _ => Refused;
        var view = await SynonymsAsync();
        var run = await RunFirstRowAsync(view, "tbody .link-btn");

        await DisposeComponentsAsync();
        await run.WaitAsync(Wait.Limit, Ct); // ended by the cancel alone: released, the statement could be through before it (deep review 3.86.0 schema-objects, C11)

        // The fake ends with the token: "cancelled"; the text of an Oracle error goes the same way (DdlDraftPanel.Failure).
        await Wait.UntilAsync(() => App.Shell.Work.Notices.Entries.Any(n => n.Text.StartsWith("APP_USER.A: Der Tab wurde geschlossen", StringComparison.Ordinal)
            && n.Text.Contains("bgebrochen", StringComparison.Ordinal)), "the notice");
    }

    [Fact]
    public async Task No_other_revoke_opens_until_the_one_running_is_over()
    {
        var view = await GrantsAsync();

        var run = await RunFirstRowAsync(view, "tbody .link-btn[title*='U1']");

        await view.WaitForAssertionAsync(() => Assert.All(view.FindComponents<GrantRow>(), r => Assert.True(r.Instance.Locked)));
        _held.SetResult();
        await run;
        await view.WaitForAssertionAsync(() => Assert.All(view.FindComponents<GrantRow>(), r => Assert.False(r.Instance.Locked)));
    }

    /// <summary>
    /// OT2: Oracle revokes only the login user's own grant – the REVOKE for a row somebody else gave would take that one. The panel has to
    /// know it, not only <c>GrantDraft.RevokeProblems</c>.
    /// </summary>
    [Fact]
    public async Task A_revoke_that_would_hit_the_own_grant_cannot_run()
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var others = new ObjectGrant("U1", "SELECT", [], "SOMEONE", false, false);
        var own = others with { Grantor = FerretSharp.Core.Oracle.OracleIdentifier.Normalize(scope.Active.Profile!.User) };
        IRenderedComponent<GrantRevokeSection> Section(params ObjectGrant[] all) => Render<GrantRevokeSection>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.Target, TestApp.Kunden.Ref).Add(c => c.Grant, others).Add(c => c.Grants, all).Add(c => c.Run, new DdlRunState())
            .Add(c => c.WorkspaceId, App.Shell.ActiveWorkspace!.WorkspaceId));

        Assert.True(Section(others, own).Find(".ddl-buttons .btn.primary").HasAttribute("disabled"));
        Assert.False(Section(others).Find(".ddl-buttons .btn.primary").HasAttribute("disabled"));
    }

    private async Task<(IRenderedComponent<SynonymsView> View, TableTab Tab)> SynonymsOfAsync(ConnectionProfile profile)
    {
        var scope = await App.OpenAsync(profile);
        var tab = App.Shell.OpenTable(TestApp.Kunden)!;
        return (Render<SynonymsView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle)
            .Add(c => c.Target, TestApp.Kunden.Ref).Add(c => c.WorkspaceId, tab.WorkspaceId).Add(c => c.Tab, tab)), tab);
    }

    /// <summary>OT3: the form names the schema shown, and the statement creates the synonym there – not in the login user's.</summary>
    [Fact]
    public async Task A_private_synonym_is_created_in_the_schema_shown()
    {
        var (view, _) = await SynonymsOfAsync(TestApp.Profile("Test") with { DefaultSchema = "ERP" });

        await view.WaitForElementAsync("button.btn");
        await FireAsync(view, "button.btn", b => b.ClickAsync());

        await view.WaitForAssertionAsync(() => Assert.Contains("\"ERP\".\"KUNDEN\"", view.Find("pre.ddl-script").TextContent, StringComparison.Ordinal));
        Assert.Contains("ERP", view.Find(".synonym-kind").TextContent, StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.86.0 schema-objects, A23: made a public one in the form while the private one was refused: the privilege named is the one the statement lacked.</summary>
    [Fact]
    public async Task The_privilege_missed_is_that_of_the_statement_that_ran()
    {
        App.FailDdl = _ => Refused;
        App.Dictionary += reader => reader.GetNameTakenAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        var (view, _) = await SynonymsOfAsync(TestApp.Profile("Test"));
        await view.WaitForElementAsync("button.btn");
        await FireAsync(view, "button.btn", b => b.ClickAsync());
        await view.WaitForAssertionAsync(() => Assert.False(view.Find(".ddl-buttons .btn.primary").HasAttribute("disabled")), Wait.Limit); // the name is asked for once typing rests
        var atDatabase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        App.OnDdl = () =>
        {
            atDatabase.TrySetResult();
            return _held.Task;
        };
        await FireAsync(view, ".ddl-buttons .btn.primary", b => b.ClickAsync());
        var run = FireAsync(view, ".modal .danger-solid, .modal .btn.danger", b => b.ClickAsync());
        await atDatabase.Task.WaitAsync(Wait.Limit, Ct);

        await FireAsync(view, ".synonym-kind label:last-child input", r => r.ChangeAsync("on"));
        _held.SetResult();
        await run;

        await view.WaitForAssertionAsync(() => Assert.Contains("CREATE SYNONYM", view.Find(".index-draft > .hint").TextContent, StringComparison.Ordinal));
    }

    /// <summary>OT3: "Drop synonym" from the object menu asks once; taken from the tab, the next render does not ask again.</summary>
    [Fact]
    public async Task A_drop_asked_for_from_the_menu_is_confirmed_once()
    {
        var (view, tab) = await SynonymsOfAsync(TestApp.Profile("Test"));
        tab.DropRequested = new SynonymInfo("APP_USER", "KD");
        view.Render();
        await view.WaitForElementAsync(".modal");
        Assert.Null(tab.DropRequested);

        await FireAsync(view, ".modal .btn:not(.danger):not(.danger-solid)", b => b.ClickAsync());
        view.Render();

        Assert.Empty(view.FindAll(".modal"));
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

    /// <summary>
    /// Deep review 3.86.0 schema-objects, A5: the lists of a schema follow it like the objects' tabs – once for a change of their own, not twice (all grants of a schema are the
    /// dearest read over the VPN).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_lists_of_a_schema_follow_it_and_read_once_after_their_own_change(bool grants)
    {
        var reads = 0;
        App.Dictionary += reader =>
        {
            var (synonyms, objects) = (reader.GetSchemaSynonymsAsync("", Ct).Result, reader.GetSchemaGrantsAsync("", Ct).Result);
            reader.GetSchemaSynonymsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Counted(synonyms));
            reader.GetSchemaGrantsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => Counted(objects));
        };
        T Counted<T>(T answer)
        {
            Interlocked.Increment(ref reads);
            return answer;
        }

        async Task FollowAsync<T>(IRenderedComponent<T> view, string rowButton) where T : Microsoft.AspNetCore.Components.IComponent
        {
            async Task ReadAsync(int times)
            {
                await Wait.UntilAsync(() => Volatile.Read(ref reads) >= times, "the list is read");
                await Task.Delay(100, Ct); // one more would be on its way
                Assert.Equal(times, Volatile.Read(ref reads));
            }

            App.Shell.Changed += () => _ = view.InvokeAsync(() => view.Render()); // as the shell does with every change, also while the statement runs
            await ReadAsync(1);
            view.Render();
            await ReadAsync(1);
            await App.Lifecycle.RefreshSchemaAsync(App.Window.Shown);
            await ReadAsync(2);

            var run = await RunFirstRowAsync(view, rowButton);
            _held.SetResult();
            await run;
            view.Render();
            await ReadAsync(3);
        }

        if (grants)
        {
            await FollowAsync(await GrantsAsync(), "tbody .link-btn[title*='U1']");
        }
        else
        {
            await FollowAsync(await SynonymsAsync(), "tbody .link-btn");
        }
    }

    /// <summary>Deep review 3.86.0 schema-objects, A21: a login with a synonym on each of 5,000 tables had all of them drawn with every edit in any tab.</summary>
    [Fact]
    public async Task Only_the_synonyms_in_view_are_drawn()
    {
        App.Dictionary = reader => reader.GetSchemaSynonymsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            [.. Enumerable.Range(0, 5000).Select(i => new SchemaSynonym("APP_USER", $"S{i:0000}", "ERP", "T", null, null, i % 2 == 0 ? SynonymTargetState.Missing : SynonymTargetState.Ok))]);
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        var tab = App.Shell.OpenSynonymList()!;
        var view = Render<SynonymListView>(p => p
            .AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).AddCascadingValue(App.Lifecycle).Add(c => c.Tab, tab));

        await view.WaitForAssertionAsync(() => Assert.Contains("5000", view.Find("h2 .count").TextContent, StringComparison.Ordinal));
        Assert.InRange(view.FindAll("tbody .link-btn").Count, 0, 500);
        await FireAsync(view, ".tab-toolbar input", i => i.ChangeAsync(true));
        Assert.Equal("2500", view.Find("h2 .count").TextContent);
    }
}
