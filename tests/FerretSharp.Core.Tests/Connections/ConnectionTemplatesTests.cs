using System.Text;
using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Connections.Transfer;
using FerretSharp.Core.Oracle;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using NSubstitute;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>WP-116: one database, many users – a template without a user, a connection per user made from it.</summary>
public sealed class ConnectionTemplatesTests : IDisposable
{
    private readonly TestFolder _folder = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private static ConnectionProfile Template(string name = "Shop", string? group = "Shop") => new(
        Guid.NewGuid(), name, ConnectionKind.Test, new HostPortAddress("db01.example.com", 1521, "ORCLPDB", null), "", null, ReadOnly: true,
        Group: group, ClrProject: new ClrProjectLink(@"C:\src\Shop\Shop.csproj", "Debug", null), ScriptFolder: @"C:\src\Shop\sql",
        AppEnvironment: "shop-test", AuditTemplatePath: @"C:\src\Shop\audit.sql", CodeSolution: @"C:\src\Shop\Shop.slnx",
        AgentAccess: AgentAccess.Data, AgentHiddenColumns: "*.SECRET", AgentUi: true);

    [Fact]
    public void A_derived_connection_takes_the_database_and_settings_but_nothing_of_another_user()
    {
        var template = Template() with { DefaultSchema = "OTHER" };
        var id = Guid.NewGuid();

        var derived = ConnectionTemplates.Derive(template, "  app_a ", id);

        Assert.Equal(id, derived.Id);
        Assert.Equal(template.Id, derived.TemplateId);
        Assert.Equal("app_a", derived.User);
        Assert.Equal("Shop · APP_A", derived.Name);
        Assert.Equal(template.Address, derived.Address);
        Assert.Equal(template.Kind, derived.Kind);
        Assert.True(derived.ReadOnly);
        Assert.Equal("Shop", derived.Group);
        Assert.Equal(template.ClrProject, derived.ClrProject);
        Assert.Equal(template.ScriptFolder, derived.ScriptFolder);
        Assert.Equal(template.AuditTemplatePath, derived.AuditTemplatePath);
        Assert.Equal(template.CodeSolution, derived.CodeSolution);
        // The user is the schema; the app environment points to one database user; agents are released per connection.
        Assert.Null(derived.DefaultSchema);
        Assert.Equal("APP_A", derived.EffectiveSchema);
        Assert.Null(derived.AppEnvironment);
        Assert.Equal(AgentAccess.Off, derived.AgentAccess);
        Assert.Null(derived.AgentHiddenColumns);
        Assert.False(derived.AgentUi);
        Assert.Empty(ConnectionProfileValidator.Validate(derived));
    }

    [Fact]
    public void Under_its_template_a_connection_shows_its_user_while_the_name_is_the_one_it_got()
    {
        var template = Template();
        var derived = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());

        Assert.Equal("APP_A", ConnectionTemplates.ShortName(derived, template));
        Assert.Equal("Kasse A", ConnectionTemplates.ShortName(derived with { Name = "Kasse A" }, template));
        Assert.Equal("Shop · APP_A", ConnectionTemplates.ShortName(derived, template with { Name = "Laden" }));
        // Review WP-116: after the template moved, the old connection is named in full – not a second "APP_A" under it.
        Assert.Equal("Shop · APP_A", ConnectionTemplates.ShortName(derived, template with { Address = new HostPortAddress("db02", 1521, "ORCLPDB", null) }));

        // Review WP-116: a quoted user keeps its quotes – picked from the list again, it is the same user.
        var quoted = ConnectionTemplates.Derive(template, "\"App_a\"", Guid.NewGuid());
        Assert.Equal(("Shop · \"App_a\"", "\"App_a\""), (quoted.Name, ConnectionTemplates.ShortName(quoted, template)));
        Assert.Same(quoted, ConnectionTemplates.ExistingFor([derived, quoted], template, ConnectionTemplates.UserLabel(quoted.User)));
    }

    [Theory]
    [InlineData("app_a", false)]
    [InlineData("app_a/secret", true)]
    [InlineData(" app_a@db01 ", true)]
    [InlineData("\"a/b\"", false)]
    [InlineData("/", false)] // the login of the operating system: saved, exported, and refused by the import (R26)
    [InlineData("\"app_a\"/\"secret\"", true)]
    public void A_user_with_a_password_or_an_address_in_it_is_told_apart(string user, bool login) =>
        Assert.Equal(login, ConnectionTemplates.LooksLikeLogin(user));

    [Theory]
    [InlineData("app_a", "APP_A", true)]
    [InlineData(" app_a ", "\"APP_A\"", true)]
    [InlineData("\"App_a\"", "app_a", false)]
    [InlineData("app_a", "app_b", false)]
    public void Users_compare_as_the_dictionary_spells_them(string a, string b, bool same) =>
        Assert.Equal(same, ConnectionTemplates.SameUser(a, b));

    [Fact]
    public void The_connection_for_a_user_is_the_derived_one_else_an_ordinary_one_of_the_same_database()
    {
        var template = Template();
        var derived = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());
        var plain = TestProfiles.HostPort("Alt B") with { Address = template.Address, User = "APP_B" };
        var elsewhere = TestProfiles.HostPort("Woanders C") with { Address = new HostPortAddress("db02", 1521, "ORCLPDB", null), User = "app_c" };
        ConnectionProfile[] all = [derived, plain, elsewhere];

        Assert.Same(derived, ConnectionTemplates.ExistingFor(all, template, "APP_A"));
        Assert.Same(plain, ConnectionTemplates.ExistingFor(all, template, "app_b"));
        Assert.Null(ConnectionTemplates.ExistingFor(all, template, "app_c"));
        Assert.Null(ConnectionTemplates.ExistingFor(all, template, " "));
        // Review WP-116: a template moved to another server never connects its users to the old one.
        Assert.Null(ConnectionTemplates.ExistingFor(all, template with { Address = elsewhere.Address }, "APP_A"));
    }

    [Fact]
    public void A_template_needs_no_user_a_connection_does()
    {
        var template = Template();

        Assert.Empty(ConnectionProfileValidator.Validate(template, template: true));
        Assert.Contains(ConnectionField.User, ConnectionProfileValidator.Validate(template).Keys);
    }

    /// <summary>The safety net: whatever path hands a template to the driver, no login without a user goes out.</summary>
    [Fact]
    public void No_connection_string_is_built_without_a_user() =>
        Assert.Throws<ConnectionConfigurationException>(() => OracleConnectionStringFactory.Create(Template(), "pw", getEnvironmentVariable: _ => null));

    [Fact]
    public async Task Templates_round_trip_in_a_file_of_version_3_and_without_them_the_file_stays_older()
    {
        var path = _folder.Combine("connections.json");
        var template = Template();
        var derived = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());

        await new ConnectionStore(path).SaveAsync(new ConnectionsFile([derived], null, [template]), Ct);
        var json = await File.ReadAllTextAsync(path, Ct);
        var loaded = await new ConnectionStore(path).LoadAsync(Ct);

        Assert.Contains("\"version\": 3", json);
        Assert.Contains("\"templates\"", json);
        Assert.Equal(template, Assert.Single(loaded.Templates!));
        Assert.Equal(derived, Assert.Single(loaded.Profiles));

        await new ConnectionStore(path).SaveAsync(new ConnectionsFile([derived], null, []), Ct);
        json = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains("\"version\": 1", json);
        Assert.DoesNotContain("\"templates\"", json);
    }

    [Fact]
    public async Task A_template_is_kept_apart_from_the_connections_and_every_write_keeps_it()
    {
        var (manager, store) = await ManagerAsync();
        var template = Template() with { User = "left over" };

        await manager.SaveTemplateAsync(template, Ct);
        await manager.SaveAsync(TestProfiles.HostPort("Andere"), "pw", Ct);

        Assert.DoesNotContain(manager.Profiles, p => p.Id == template.Id);
        var saved = Assert.Single(manager.Templates);
        Assert.Equal("", saved.User);
        Assert.Equal(template.Id, Assert.Single(store.Last!.Templates!).Id);
        Assert.Single(store.Last.Profiles);
    }

    [Fact]
    public async Task Deriving_makes_a_connection_once_per_user()
    {
        var (manager, store) = await ManagerAsync();
        var template = Template();
        await manager.SaveTemplateAsync(template, Ct);
        var changed = 0;
        manager.Changed += () => changed++;

        var first = await manager.DeriveAsync(template.Id, "app_a", Ct);
        var again = await manager.DeriveAsync(template.Id, "APP_A", Ct);
        var other = await manager.DeriveAsync(template.Id, "app_b", Ct);

        Assert.NotNull(first);
        Assert.Equal(first.Id, again!.Id);
        Assert.NotEqual(first.Id, other!.Id);
        Assert.Equal([first.Id, other.Id], ConnectionTemplates.DerivedOf(manager.Profiles, template.Id).Select(p => p.Id));
        Assert.Equal(2, changed);
        Assert.Equal(2, store.Last!.Profiles.Count);
        Assert.Single(store.Last.Templates!);
        Assert.False(manager.HasPassword(first.Id));
    }

    [Fact]
    public async Task Deriving_takes_an_ordinary_connection_of_the_same_database_and_user()
    {
        var (manager, _) = await ManagerAsync();
        var template = Template();
        var plain = TestProfiles.HostPort("Alt") with { Address = template.Address, User = "APP_A" };
        await manager.SaveTemplateAsync(template, Ct);
        await manager.SaveAsync(plain, null, Ct);

        var found = await manager.DeriveAsync(template.Id, "app_a", Ct);

        Assert.Equal(plain.Id, found!.Id);
        Assert.Single(manager.Profiles);
    }

    [Fact]
    public async Task Deriving_from_a_template_that_is_gone_makes_nothing_and_an_empty_user_is_refused()
    {
        var (manager, _) = await ManagerAsync();

        Assert.Null(await manager.DeriveAsync(Guid.NewGuid(), "app_a", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => manager.DeriveAsync(Guid.NewGuid(), " ", Ct));
        Assert.Empty(manager.Profiles);
    }

    [Fact]
    public async Task Deleting_a_template_leaves_its_connections_as_ordinary_ones()
    {
        var (manager, store) = await ManagerAsync();
        var template = Template();
        await manager.SaveTemplateAsync(template, Ct);
        var derived = await manager.DeriveAsync(template.Id, "app_a", Ct);

        await manager.DeleteTemplateAsync(template.Id, Ct);

        Assert.Empty(manager.Templates);
        var left = Assert.Single(manager.Profiles);
        Assert.Equal(derived!.Id, left.Id);
        Assert.Null(left.TemplateId);
        Assert.Empty(store.Last!.Templates!);
    }

    [Fact]
    public async Task A_template_made_safer_takes_its_connections_along_but_never_loosens_them()
    {
        var (manager, _) = await ManagerAsync();
        var template = Template() with { ReadOnly = false };
        await manager.SaveTemplateAsync(template, Ct);
        var derived = await manager.DeriveAsync(template.Id, "app_a", Ct);
        await manager.SaveAsync(TestProfiles.HostPort("Andere") with { ReadOnly = false }, "pw", Ct);

        await manager.SaveTemplateAsync(template with { Kind = ConnectionKind.Prod, ReadOnly = true }, Ct);
        var safer = manager.Profiles.Single(p => p.Id == derived!.Id);
        Assert.Equal((ConnectionKind.Prod, true, true), (safer.Kind, safer.IsProduction, safer.ReadOnly));
        Assert.False(manager.Profiles.Single(p => p.Name == "Andere").ReadOnly); // not made from it

        await manager.SaveTemplateAsync(template, Ct);
        Assert.Equal((ConnectionKind.Prod, true), manager.Profiles.Single(p => p.Id == derived!.Id) is var kept ? (kept.Kind, kept.ReadOnly) : default);

        // Review WP-116: protection the template had already is not forced again – a connection loosened on purpose stays so.
        await manager.SaveTemplateAsync(template with { ReadOnly = true }, Ct);
        await manager.SaveAsync(manager.Profiles.Single(p => p.Id == derived!.Id) with { ReadOnly = false }, null, Ct);
        await manager.SaveTemplateAsync(template with { ReadOnly = true, Name = "Laden" }, Ct);
        Assert.False(manager.Profiles.Single(p => p.Id == derived!.Id).ReadOnly);
    }

    [Fact]
    public void Open_connections_whose_protection_changed_are_offered_to_reconnect()
    {
        var open = ConnectionTemplates.Derive(Template() with { ReadOnly = false }, "app_a", Guid.NewGuid());
        var renamed = ConnectionTemplates.Derive(Template() with { ReadOnly = false }, "app_b", Guid.NewGuid());
        var safer = open with { ReadOnly = true };

        var offered = ConnectionTemplates.ToReconnect([open, renamed], [safer, renamed with { Name = "B" }]);

        Assert.Equal(safer, Assert.Single(offered));
    }

    [Fact]
    public async Task A_file_with_one_id_as_connection_and_template_is_not_loaded()
    {
        var path = _folder.Combine("connections.json");
        var template = Template();
        await new ConnectionStore(path).SaveAsync(new ConnectionsFile([template with { User = "app_a" }], null, [template]), Ct);

        var error = await Assert.ThrowsAsync<ConnectionStoreException>(() => new ConnectionStore(path).LoadAsync(Ct));

        Assert.Contains("Vorlage mit derselben Id", error.Message);
    }

    [Fact]
    public async Task A_connection_and_a_template_never_share_an_id()
    {
        var (manager, _) = await ManagerAsync();
        var template = Template();
        await manager.SaveTemplateAsync(template, Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => manager.SaveAsync(template with { User = "app_a" }, null, Ct));
        Assert.Empty(manager.Profiles);
    }

    /// <summary>Protection a template gains goes to the connections made from it: not from an edit that was refused.</summary>
    [Fact]
    public async Task A_template_two_windows_protect_differently_changes_nothing()
    {
        var (manager, _) = await ManagerAsync();
        var template = Template() with { ReadOnly = false };
        await manager.SaveTemplateAsync(template, Ct);
        var derived = (await manager.DeriveAsync(template.Id, "app_a", Ct))!;
        await manager.SaveTemplateAsync(template with { DefaultSchema = null, Address = new TnsAliasAddress("OTHER", null) }, Ct);

        await Assert.ThrowsAsync<ConnectionChangedException>(() => manager.SaveTemplateAsync(template with { ReadOnly = true }, Ct, new ConnectionEdit(template, template)));

        Assert.Equal((false, new TnsAliasAddress("OTHER", null)), (manager.Templates.Single().ReadOnly, manager.Templates.Single().Address));
        Assert.Equal(derived.ReadOnly, manager.Profiles.Single().ReadOnly);
    }

    [Fact]
    public async Task An_environment_a_template_uses_cannot_be_removed()
    {
        var (manager, _) = await ManagerAsync();
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging01"), "Staging", "STG", 3, IsProduction: false);
        await manager.SaveEnvironmentsAsync(ConnectionEnvironments.Default.With([staging]).All, Ct);
        await manager.SaveTemplateAsync(Template() with { Kind = staging.Kind }, Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => manager.SaveEnvironmentsAsync(ConnectionEnvironments.Default.All, Ct));
    }

    [Fact]
    public void Connections_are_listed_under_their_template_in_its_group()
    {
        var template = Template();
        var a = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());
        var b = ConnectionTemplates.Derive(template, "app_b", Guid.NewGuid());
        var moved = ConnectionTemplates.Derive(template, "app_c", Guid.NewGuid()) with { Group = "Anderswo" };
        var plain = TestProfiles.HostPort("Shop Alt") with { Group = "Shop" };
        var onlyTemplate = Template("Lager", "Lager");

        var groups = ConnectionSearch.Group([a, b, moved, plain], templates: [template, onlyTemplate]);

        var shop = groups.Single(g => g.Name == "Shop");
        var entry = Assert.Single(shop.Templates);
        Assert.Same(template, entry.Template);
        Assert.Equal([a.Id, b.Id], entry.Derived.Select(p => p.Id));
        Assert.Equal([plain.Id], shop.Plain.Select(p => p.Id));
        Assert.Equal(3, shop.Profiles.Count);
        Assert.Equal([moved.Id], groups.Single(g => g.Name == "Anderswo").Plain.Select(p => p.Id));
        var lager = groups.Single(g => g.Name == "Lager");
        Assert.Empty(lager.Profiles);
        Assert.Same(onlyTemplate, Assert.Single(lager.Templates).Template);
    }

    [Fact]
    public void A_search_finds_a_template_by_itself_or_by_one_of_its_connections()
    {
        var template = Template("Laden");
        var a = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid()) with { Name = "Kasse A" };
        var b = ConnectionTemplates.Derive(template, "app_b", Guid.NewGuid()) with { Name = "Kasse B" };

        var byConnection = Assert.Single(ConnectionSearch.Group([a, b], "app_b", templates: [template]));
        Assert.Equal([b.Id], Assert.Single(byConnection.Templates).Derived.Select(p => p.Id));

        var byTemplate = Assert.Single(ConnectionSearch.Group([a, b], "laden", templates: [template]));
        Assert.Empty(Assert.Single(byTemplate.Templates).Derived);

        Assert.Empty(ConnectionSearch.Group([a, b], "lager", templates: [template]));
    }

    [Fact]
    public async Task Expanded_templates_survive_a_restart_and_gone_ones_are_dropped()
    {
        var path = _folder.Combine("connection-groups.json");
        var state = new ConnectionGroupState(path);
        await state.LoadAsync(Ct);
        var kept = Guid.NewGuid();
        var gone = Guid.NewGuid();
        Assert.False(state.IsTemplateExpanded(kept));

        await state.ToggleTemplateAsync(kept, Ct);
        await state.ToggleTemplateAsync(gone, Ct);
        await state.SetOrderAsync(["ERP"], Ct); // another change keeps them
        await state.ForgetTemplatesExceptAsync(new HashSet<Guid> { kept }, Ct);
        var again = new ConnectionGroupState(path);
        await again.LoadAsync(Ct);

        Assert.True(again.IsTemplateExpanded(kept));
        Assert.False(again.IsTemplateExpanded(gone));
        await again.ToggleTemplateAsync(kept, Ct);
        Assert.False(again.IsTemplateExpanded(kept));
    }

    [Fact]
    public void Renaming_a_group_moves_its_templates_and_their_groups_count_as_groups()
    {
        var template = Template();
        var other = Template("Lager", "Lager");
        var connection = TestProfiles.HostPort("Shop Alt") with { Group = "Shop" };

        var rename = ConnectionGroupRename.Plan([connection], "Shop", "Laden", SettingsMap.Empty, connectionTemplates: [template, other]);
        var merge = ConnectionGroupRename.Plan([connection], "Shop", "lager", SettingsMap.Empty, connectionTemplates: [template, other]);

        Assert.Equal("Laden", Assert.Single(rename.Templates).Group);
        Assert.True(merge.Merges);
        Assert.Equal("Lager", merge.To);
    }

    [Fact]
    public void Import_and_export_never_carry_the_link_to_a_template()
    {
        var template = Template();
        var derived = ConnectionTemplates.Derive(template, "app_a", Guid.NewGuid());

        var exported = FerretSharpConnections.Export([derived], includeLocalPaths: false);
        // A file that names a template anyway (a connections.json of another installation).
        var withLink = exported.Replace("\"name\"", $"\"templateId\": \"{template.Id}\", \"name\"", StringComparison.Ordinal);
        var imported = ConnectionImportReader.Read(Encoding.UTF8.GetBytes(withLink), Ct);

        Assert.DoesNotContain("templateId", exported, StringComparison.Ordinal);
        Assert.Contains("templateId", withLink, StringComparison.Ordinal);
        Assert.Null(Assert.Single(imported.Candidates).Profile!.TemplateId);
    }

    private async Task<(ConnectionManager Manager, RecordingStore Store)> ManagerAsync()
    {
        var store = new RecordingStore();
        var manager = new ConnectionManager(store, new InMemorySecretStore());
        await manager.LoadAsync(Ct);
        return (manager, store);
    }

    /// <summary>Keeps the last file written, so a test sees what a write left out.</summary>
    private sealed class RecordingStore : IConnectionStore
    {
        public ConnectionsFile? Last { get; private set; }

        public Task<ConnectionsFile> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Last ?? new ConnectionsFile([]));

        public Task SaveAsync(ConnectionsFile file, CancellationToken cancellationToken)
        {
            Last = file;
            return Task.CompletedTask;
        }
    }
}
