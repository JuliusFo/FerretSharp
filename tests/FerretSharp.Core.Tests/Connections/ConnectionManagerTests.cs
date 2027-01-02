using FerretSharp.Core.Connections;
using FerretSharp.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace FerretSharp.Core.Tests.Connections;

public class ConnectionManagerTests
{
    private readonly IConnectionStore _store = Substitute.For<IConnectionStore>();
    private readonly InMemorySecretStore _secrets = new();
    private readonly ConnectionManager _manager;

    public ConnectionManagerTests() => _manager = new ConnectionManager(_store, _secrets);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Load_sorts_by_name_and_raises_changed()
    {
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([TestProfiles.HostPort("b"), TestProfiles.HostPort("A")]));
        var raised = 0;
        _manager.Changed += () => raised++;

        await _manager.LoadAsync(Ct);

        Assert.Equal(["A", "b"], _manager.Profiles.Select(p => p.Name));
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Load_failure_is_reported_instead_of_thrown()
    {
        _store.LoadAsync(Arg.Any<CancellationToken>()).Throws(new ConnectionStoreException("kaputt"));

        Assert.False(_manager.IsLoaded); // review WP-112: empty before reading is not "none" – windows.json forgot every window

        await _manager.LoadAsync(Ct);

        Assert.Empty(_manager.Profiles);
        Assert.Equal("kaputt", _manager.LoadError);
        Assert.True(_manager.IsLoaded);
    }

    /// <summary>R4a: with the list empty after a load failure, the first new connection replaced the file – all others were lost.</summary>
    [Fact]
    public async Task A_file_that_could_not_be_read_is_never_written()
    {
        _store.LoadAsync(Arg.Any<CancellationToken>()).Throws(new ConnectionStoreException("kaputt"));
        await _manager.LoadAsync(Ct);

        var saved = await Assert.ThrowsAsync<IOException>(() => _manager.SaveAsync(TestProfiles.HostPort("Neu"), "pw", Ct));
        await Assert.ThrowsAsync<IOException>(() => _manager.DeleteAsync(Guid.NewGuid(), Ct));

        Assert.StartsWith("Die Verbindungsdatei ließ sich beim Start nicht lesen", saved.Message);
        await _store.DidNotReceive().SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.Empty(_manager.Profiles);
    }

    /// <summary>
    /// Review 3.75.0, A18: the code index saves a connection's solution in the background while the user saves another
    /// connection – each computed the list from before the other's write, and the last write dropped the first change.
    /// </summary>
    [Fact]
    public async Task Two_saves_at_once_keep_both_changes()
    {
        var first = TestProfiles.HostPort("Erste");
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([first]));
        await _manager.LoadAsync(Ct);
        var held = new TaskCompletionSource();
        var writes = 0;
        ConnectionsFile? last = null;
        _store.SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var file = call.Arg<ConnectionsFile>();
            if (Interlocked.Increment(ref writes) == 1)
            {
                await held.Task; // the first write is slow
            }

            last = file;
        });

        var solution = _manager.SetCodeSolutionAsync(first.Id, "Shop.slnx", Ct);
        var second = _manager.SaveAsync(TestProfiles.HostPort("Zweite"), null, Ct);
        held.SetResult();
        await Task.WhenAll(solution, second);

        Assert.Equal(["Erste", "Zweite"], _manager.Profiles.Select(p => p.Name));
        Assert.Equal("Shop.slnx", _manager.Profiles[0].CodeSolution);
        Assert.Equal(("Shop.slnx", 2), (last!.Profiles.Single(p => p.Id == first.Id).CodeSolution, last.Profiles.Count));
    }

    /// <summary>The connection dialog saved its copy without the solution and cleared it; one read before a choice set it back.</summary>
    [Fact]
    public async Task Saving_a_connection_keeps_its_chosen_solution()
    {
        var first = TestProfiles.HostPort("Erste");
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([first]));
        await _manager.LoadAsync(Ct);
        await _manager.SetCodeSolutionAsync(first.Id, "Shop.slnx", Ct);

        await _manager.SaveAsync(first with { Name = "Erste neu" }, null, Ct); // read before the solution was chosen

        Assert.Equal(("Erste neu", "Shop.slnx"), (_manager.Profiles[0].Name, _manager.Profiles[0].CodeSolution));
    }

    [Fact]
    public async Task Save_new_profile_persists_profile_and_password_separately()
    {
        var profile = TestProfiles.HostPort();

        await _manager.SaveAsync(profile, "s3cret", Ct);

        await _store.Received(1).SaveAsync(
            Arg.Is<ConnectionsFile>(f => f.Profiles.Count == 1 && f.Profiles[0] == profile), Arg.Any<CancellationToken>());
        Assert.Equal("s3cret", _secrets.GetPassword(profile.Id));
        Assert.True(_manager.HasPassword(profile.Id));
    }

    [Fact]
    public async Task Update_without_password_keeps_stored_password()
    {
        var profile = TestProfiles.HostPort();
        await _manager.SaveAsync(profile, "old", Ct);

        await _manager.SaveAsync(profile with { Name = "Renamed" }, null, Ct);

        Assert.Equal("Renamed", Assert.Single(_manager.Profiles).Name);
        Assert.Equal("old", _secrets.GetPassword(profile.Id));
    }

    [Fact]
    public async Task Invalid_profile_is_not_saved()
    {
        var profile = TestProfiles.HostPort() with { Name = "" };

        await Assert.ThrowsAsync<ArgumentException>(() => _manager.SaveAsync(profile, "pw", Ct));

        await _store.DidNotReceive().SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.Empty(_secrets.Passwords);
    }

    [Fact]
    public async Task Script_folder_is_remembered_on_the_stored_profile_and_keeps_the_password()
    {
        var profile = TestProfiles.HostPort();
        await _manager.SaveAsync(profile, "pw", Ct);
        _store.ClearReceivedCalls();

        await _manager.SetScriptFolderAsync(profile.Id, @"C:\Repos\Erp\db", Ct);
        await _manager.SetScriptFolderAsync(profile.Id, @"C:\Repos\Erp\db", Ct); // unchanged: not saved again
        await _manager.SetScriptFolderAsync(Guid.NewGuid(), @"C:\anders", Ct); // gone: nothing

        Assert.Equal(@"C:\Repos\Erp\db", Assert.Single(_manager.Profiles).ScriptFolder);
        await _store.Received(1).SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.Equal("pw", _secrets.GetPassword(profile.Id));
    }

    [Fact]
    public async Task Delete_removes_profile_and_password()
    {
        var profile = TestProfiles.HostPort();
        await _manager.SaveAsync(profile, "pw", Ct);

        await _manager.DeleteAsync(profile.Id, Ct);

        Assert.Empty(_manager.Profiles);
        Assert.Null(_secrets.GetPassword(profile.Id));
    }

    [Fact]
    public async Task Save_many_writes_once_replaces_by_id_and_keeps_passwords()
    {
        var kept = TestProfiles.HostPort("Kept");
        var replaced = TestProfiles.HostPort("Old name");
        await _manager.SaveAsync(kept, "pw-kept", Ct);
        await _manager.SaveAsync(replaced, "pw-replaced", Ct);
        _store.ClearReceivedCalls();
        var raised = 0;
        _manager.Changed += () => raised++;

        await _manager.SaveManyAsync([replaced with { Name = "New name" }, TestProfiles.Tns()], Ct);

        Assert.Equal(["Kept", "New name", "Prod ERP"], _manager.Profiles.Select(p => p.Name));
        await _store.Received(1).SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.Equal(1, raised);
        Assert.Equal("pw-replaced", _manager.GetPassword(replaced.Id));
    }

    [Fact]
    public async Task Save_many_saves_nothing_if_one_profile_is_invalid()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.SaveManyAsync([TestProfiles.HostPort(), TestProfiles.HostPort() with { User = "" }], Ct));

        await _store.DidNotReceive().SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.Empty(_manager.Profiles);
    }

    /// <summary>
    /// R26: rules came later than some connections – a pattern of hidden columns with an invisible character is kept on purpose. Renaming
    /// its group failed for every connection in it. What was not wrong before is refused all the same.
    /// </summary>
    [Fact]
    public async Task A_connection_saved_before_a_rule_does_not_keep_the_others_from_being_saved()
    {
        var old = TestProfiles.HostPort("Old") with { AgentHiddenColumns = "KUNDE.IB\u200BAN" };
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile([old, TestProfiles.HostPort("B")]));
        await _manager.LoadAsync(Ct);

        await _manager.SaveManyAsync([.. _manager.Profiles.Select(p => p with { Group = "Shop" })], Ct);

        Assert.All(_manager.Profiles, p => Assert.Equal("Shop", p.Group));
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.SaveManyAsync([_manager.Profiles[0] with { AgentHiddenColumns = "X.\u200BY" }], Ct)); // the same message, another value
        await Assert.ThrowsAsync<ArgumentException>(() => _manager.SaveManyAsync([_manager.Profiles[0] with { User = "" }], Ct));
    }

    [Fact]
    public async Task A_password_for_this_run_only_is_used_but_not_saved()
    {
        var profile = TestProfiles.HostPort();
        await _manager.SaveAsync(profile, null, Ct);
        Assert.False(_manager.HasPassword(profile.Id));

        _manager.SetPassword(profile.Id, "session", remember: false);

        Assert.Equal("session", _manager.GetPassword(profile.Id));
        Assert.Empty(_secrets.Passwords);

        _manager.SetPassword(profile.Id, "saved", remember: true);
        Assert.Empty(_secrets.Passwords); // saved once a connection worked with it (review 3.31.0, A11)
        Assert.True(_manager.PasswordWorked(profile, "saved"));

        Assert.Equal("saved", _secrets.GetPassword(profile.Id));
        await _manager.DeleteAsync(profile.Id, Ct);
        Assert.False(_manager.HasPassword(profile.Id));
    }

    /// <summary>WP-103: the list is saved with the connections, which then follow it; the window hears of it.</summary>
    [Fact]
    public async Task Saving_the_environments_resolves_every_connection_in_them()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3);
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ConnectionsFile(
            [TestProfiles.HostPort("A") with { Kind = staging.Kind }], [.. ConnectionEnvironments.Default.All, staging with { IsProduction = true }]));
        await _manager.LoadAsync(Ct);
        Assert.True(Assert.Single(_manager.Profiles).IsProduction);
        var raised = 0;
        _manager.Changed += () => raised++;
        await Assert.ThrowsAsync<ConnectionChangedException>(() => // "A" would lose its protection and nobody was told (review of the last fixes, C4)
            _manager.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct, named: new HashSet<Guid>()));

        await _manager.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, staging], Ct);

        Assert.Equal(1, raised);
        Assert.Equal(staging, Assert.Single(_manager.Profiles).Environment);
        Assert.Equal(staging, _manager.Environments.Of(staging.Kind));
        await _store.Received(1).SaveAsync(Arg.Is<ConnectionsFile>(f => f.Environments!.Contains(staging) && f.Profiles.Count == 1), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_environment_connections_use_cannot_go()
    {
        await _manager.SaveAsync(TestProfiles.HostPort(), null, Ct);
        _store.ClearReceivedCalls();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _manager.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All.Where(e => e.Kind != ConnectionKind.Test)], Ct));

        await _store.DidNotReceive().SaveAsync(Arg.Any<ConnectionsFile>(), Arg.Any<CancellationToken>());
        Assert.True(_manager.Environments.IsDefault);
    }

    /// <summary>WP-103: saving a connection writes the list along and resolves the connection in it.</summary>
    [Fact]
    public async Task Saving_a_connection_keeps_the_list_and_resolves_it()
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging");
        await _manager.SaveEnvironmentsAsync([staging, .. ConnectionEnvironments.Default.All], Ct);

        await _manager.SaveAsync(TestProfiles.HostPort() with { Kind = staging.Kind }, null, Ct);

        Assert.False(Assert.Single(_manager.Profiles).IsProduction);
        await _store.Received().SaveAsync(Arg.Is<ConnectionsFile>(f => f.Environments![0] == staging), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Code review R14, 10: a name pasted with an invisible character stayed so until the next start, and nobody could open a link to
    /// the connection.
    /// </summary>
    [Theory]
    [InlineData("one")]
    [InlineData("many")]
    [InlineData("template")]
    public async Task Saving_takes_invisible_characters_out_of_the_name(string way)
    {
        var profile = TestProfiles.HostPort() with { Name = "ERP\u200B Test" };

        await (way switch
        {
            "one" => _manager.SaveAsync(profile, null, Ct),
            "many" => _manager.SaveManyAsync([profile], Ct),
            _ => _manager.SaveTemplateAsync(profile, Ct),
        });

        Assert.Equal("ERP Test", Assert.Single(way == "template" ? _manager.Templates : _manager.Profiles).Name);
    }
}
