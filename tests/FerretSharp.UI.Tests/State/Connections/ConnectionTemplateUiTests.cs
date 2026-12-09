using FerretSharp.Core.Agent;
using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// WP-116: connection templates in the UI – the dialog's form in template mode, the lists with the templates and the
/// connections made from them, and connecting with a template (<see cref="TemplateConnectChoice"/>).
/// </summary>
public sealed class ConnectionTemplateUiTests : IAsyncDisposable
{
    private readonly TestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionProfile Template(string name = "Lager", string? group = "Werk") =>
        TestApp.Profile(name) with { User = "", Group = group };

    [Fact]
    public void A_template_made_from_a_connection_keeps_the_database_but_not_the_user()
    {
        var connection = TestApp.Profile("Lager APP_A") with
        {
            DefaultSchema = "APP_B", AppEnvironment = "Staging", AgentAccess = AgentAccess.Schema, AgentUi = true, ScriptFolder = @"C:\sql",
        };

        var form = ConnectionForm.TemplateFrom(connection);
        var (template, errors) = form.ToProfile();

        Assert.True(form.IsTemplate);
        Assert.True(form.IsNew);
        Assert.Empty(errors);
        Assert.NotEqual(connection.Id, template.Id);
        Assert.Equal(connection.Address, template.Address);
        Assert.Equal(@"C:\sql", template.ScriptFolder);
        Assert.Equal(("", null, null, AgentAccess.Off, false), (template.User, template.DefaultSchema, template.AppEnvironment, template.AgentAccess, template.AgentUi));
    }

    [Fact]
    public void A_template_needs_no_user_but_a_name_and_address()
    {
        var form = ConnectionForm.NewTemplate("Werk", ConnectionEnvironments.Default);
        form.Name = "Lager";
        form.Host = "db01.example.com";
        form.ServiceName = "ORCL";

        var (template, errors) = form.ToProfile();

        Assert.Empty(errors);
        Assert.Equal(("", "Werk"), (template.User, template.Group));
        form.Name = " ";
        Assert.True(form.ToProfile().Errors.ContainsKey(ConnectionField.Name));
    }

    [Fact]
    public void Editing_keeps_the_template_link_and_a_duplicate_drops_it()
    {
        var template = Template();
        var derived = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());

        Assert.Equal(template.Id, ConnectionForm.FromProfile(derived).ToProfile().Profile.TemplateId);
        Assert.Null(ConnectionForm.Duplicate(derived).ToProfile().Profile.TemplateId);
        var edited = ConnectionForm.FromTemplate(template);
        Assert.Equal((template.Id, false, true), (edited.ToProfile().Profile.Id, edited.IsNew, edited.IsTemplate));
    }

    [Fact]
    public async Task The_lists_show_a_template_with_its_connections_under_it_collapsed_until_opened()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var derived = await _app.Connections.DeriveAsync(template.Id, "app_a", Ct);
        var plain = TestApp.Profile("Kasse") with { Group = "Werk" };
        await _app.Connections.SaveAsync(plain, "pw", Ct);

        var group = Assert.Single(_app.Groups.WithTemplates());
        var entry = Assert.Single(group.Templates);
        Assert.Equal(derived!.Id, Assert.Single(entry.Derived).Id);
        Assert.Equal(plain.Id, Assert.Single(group.Plain).Id);
        Assert.Equal(["Werk"], _app.Groups.Names);

        Assert.False(_app.Groups.IsTemplateExpanded(template.Id));
        Assert.True(await _app.Groups.ToggleTemplateAsync(template.Id));
        Assert.True(_app.Groups.IsTemplateExpanded(template.Id));
    }

    [Fact]
    public async Task A_group_with_only_a_template_is_a_group_and_renaming_it_moves_the_template()
    {
        var template = Template(group: "Lagerhallen");
        await _app.Connections.SaveTemplateAsync(template, Ct);
        Assert.Equal(["Lagerhallen"], _app.Groups.Names);

        await _app.Groups.RenameAsync(_app.Groups.PlanRename("Lagerhallen", "Halle")!);

        Assert.Equal("Halle", Assert.Single(_app.Connections.Templates).Group);
        Assert.Equal(["Halle"], _app.Groups.Names);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Connecting_with_a_new_user_makes_its_connection_and_keeps_the_password_as_the_prompt_does(bool remember)
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var choice = new TemplateConnectChoice(_app.Connections, template) { User = "app_a", Remember = remember };

        Assert.True(choice.NeedsPassword);
        Assert.False(choice.CanConnect);
        choice.Password = "secret";
        var profile = await choice.ResolveAsync(Ct);

        Assert.NotNull(profile);
        Assert.Equal(("Lager · APP_A", template.Id), (profile.Name, profile.TemplateId));
        Assert.Equal("", choice.Password);
        Assert.Equal(["APP_A"], new TemplateConnectChoice(_app.Connections, template).Users);
        // Kept for this run; saved only once a connection worked with it, and only if wanted (WP-35).
        Assert.Equal("secret", _app.Connections.GetPassword(profile.Id));
        Assert.Null(_app.Secrets.GetPassword(profile.Id));
        _app.Connections.PasswordWorked(profile.Id);
        Assert.Equal(remember ? "secret" : null, _app.Secrets.GetPassword(profile.Id));
    }

    [Fact]
    public async Task A_known_user_with_a_saved_password_is_not_asked_again()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var first = await new TemplateConnectChoice(_app.Connections, template) { User = "APP_A", Password = "pw" }.ResolveAsync(Ct);

        var again = new TemplateConnectChoice(_app.Connections, template) { User = "app_a" };

        Assert.False(again.NeedsPassword);
        Assert.True(again.CanConnect);
        Assert.Null(again.OtherConnection);
        Assert.Equal(first!.Id, (await again.ResolveAsync(Ct))!.Id);
        Assert.Single(_app.Connections.Profiles);
    }

    [Fact]
    public async Task An_ordinary_connection_of_the_same_database_and_user_is_used_and_named()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var plain = TestApp.Profile("Altes Lager") with { User = "APP_A" };
        await _app.Connections.SaveAsync(plain, "pw", Ct);

        var choice = new TemplateConnectChoice(_app.Connections, template) { User = "app_a" };

        Assert.Equal(plain.Id, choice.OtherConnection?.Id);
        Assert.False(choice.NeedsPassword);
        Assert.Equal(plain.Id, (await choice.ResolveAsync(Ct))!.Id);
    }

    [Fact]
    public async Task A_quoted_user_is_offered_with_its_quotes_and_picking_it_takes_its_connection()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var first = await new TemplateConnectChoice(_app.Connections, template) { User = "\"App_b\"", Password = "pw" }.ResolveAsync(Ct);

        var again = new TemplateConnectChoice(_app.Connections, template);
        again.User = Assert.Single(again.Users);

        Assert.Equal("\"App_b\"", again.User);
        Assert.Equal(first!.Id, again.Existing?.Id); // review WP-116: without the quotes it made a second connection as APP_B
    }

    [Fact]
    public async Task A_password_typed_into_the_user_field_does_not_connect()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var choice = new TemplateConnectChoice(_app.Connections, template) { User = "app_a/secret", Password = "pw" };

        Assert.True(choice.UserLooksLikeLogin);
        Assert.False(choice.CanConnect);
        Assert.Null(await choice.ResolveAsync(Ct));
        Assert.Empty(_app.Connections.Profiles);
    }

    [Fact]
    public async Task Without_a_user_nothing_is_connected()
    {
        var template = Template();
        await _app.Connections.SaveTemplateAsync(template, Ct);
        var choice = new TemplateConnectChoice(_app.Connections, template) { User = "  ", Password = "pw" };

        Assert.False(choice.CanConnect);
        Assert.Null(await choice.ResolveAsync(Ct));
        Assert.Empty(_app.Connections.Profiles);
    }

    [Fact]
    public void The_shell_asks_for_the_user_and_closes_the_switcher()
    {
        var template = Template();
        _app.Shell.OpenSwitcher();

        _app.Shell.ConnectTemplate(template);

        Assert.Same(template, _app.Shell.PendingTemplate);
        Assert.False(_app.Shell.SwitcherOpen);
        _app.Shell.CloseTemplate();
        Assert.Null(_app.Shell.PendingTemplate);
        _app.Shell.NewTemplate(template);
        Assert.True(_app.Shell.ConnectionDialog!.IsTemplate);
    }

    /// <summary>Review WP-116: a template made safer offers every open connection made from it, one after the other.</summary>
    [Fact]
    public void Several_reconnect_offers_come_one_after_the_other()
    {
        var a = TestApp.Profile("A");
        var b = TestApp.Profile("B");

        _app.Shell.OfferReconnect(a);
        _app.Shell.OfferReconnect(b);
        _app.Shell.OfferReconnect(b with { Name = "B neu" });

        Assert.Same(a, _app.Shell.ReconnectOffer);
        _app.Shell.CancelReconnectOffer();
        Assert.Equal("B neu", _app.Shell.ReconnectOffer?.Name);
        _app.Shell.CancelReconnectOffer();
        Assert.Null(_app.Shell.ReconnectOffer);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
