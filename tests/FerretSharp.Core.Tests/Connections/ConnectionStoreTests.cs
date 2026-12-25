using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

public sealed class ConnectionStoreTests : IDisposable
{
    private readonly TestFolder _folder = new();

    private string FilePath => _folder.Combine("connections.json");

    [Fact]
    public async Task Missing_file_yields_empty_list()
    {
        var store = new ConnectionStore(FilePath);

        var file = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(file.Profiles);
        Assert.Null(file.Environments);
    }

    [Fact]
    public async Task Round_trips_both_address_kinds()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new ConnectionStore(FilePath);
        ConnectionProfile[] profiles = [TestProfiles.HostPort(), TestProfiles.HostPort(service: null, sid: "ORCL"), TestProfiles.Tns()];

        await store.SaveAsync(new ConnectionsFile(profiles), ct);
        var loaded = await new ConnectionStore(FilePath).LoadAsync(ct);

        Assert.Equal(profiles, loaded.Profiles);
    }

    [Fact]
    public async Task Writes_versioned_document_with_type_discriminator_and_no_temp_file()
    {
        var ct = TestContext.Current.CancellationToken;
        await new ConnectionStore(FilePath).SaveAsync(new ConnectionsFile([TestProfiles.HostPort(), TestProfiles.Tns()]), ct);

        var json = await File.ReadAllTextAsync(FilePath, ct);

        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"type\": \"hostPort\"", json);
        Assert.Contains("\"type\": \"tnsAlias\"", json);
        Assert.Contains("\"kind\": \"prod\"", json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("effectiveSchema", json, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task Newer_format_version_is_rejected()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, """{ "version": 99, "connections": [] }""", ct);

        var ex = await Assert.ThrowsAsync<ConnectionStoreException>(() => new ConnectionStore(FilePath).LoadAsync(ct));
        Assert.Contains("neueren", ex.Message);
    }

    /// <summary>
    /// Review 3.31.0, A6: these got through as other exceptions – the manager then saw no load error, and the first new
    /// connection replaced all others in the file.
    /// </summary>
    [Theory]
    [InlineData("""{ "version": 1, "connections": [ { "id": "6f1e1b6e-0000-0000-0000-000000000001", "name": "A", "kind": "Dev", "address": { "host": "db", "port": 1521, "serviceName": "S" }, "user": "u", "readOnly": false } ] }""")]
    [InlineData("{ not json")]
    [InlineData("""{ "version": 1, "connections": [ null ] }""")]
    [InlineData("""{ "version": 1, "connections": [ { "name": "ohne Adresse", "kind": "Dev", "user": "u" } ] }""")]
    [InlineData("""{ "version": 99, "connections": [ { "address": { "type": "neu" } } ] }""")]
    public async Task Every_unreadable_file_raises_a_store_exception(string content)
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, content, ct);

        await Assert.ThrowsAsync<ConnectionStoreException>(() => new ConnectionStore(FilePath).LoadAsync(ct));
    }

    [Fact]
    public async Task A_file_without_a_list_has_no_connections()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, """{ "version": 1 }""", ct);

        Assert.Empty((await new ConnectionStore(FilePath).LoadAsync(ct)).Profiles);
    }

    [Fact]
    public async Task A_locked_file_raises_a_store_exception()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks a file against reading.");
        var ct = TestContext.Current.CancellationToken;
        await new ConnectionStore(FilePath).SaveAsync(new ConnectionsFile([TestProfiles.HostPort()]), ct);
        await using var locked = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        await Assert.ThrowsAsync<ConnectionStoreException>(() => new ConnectionStore(FilePath).LoadAsync(ct));
    }

    /// <summary>
    /// WP-103: a file of an older version (the kind as enum name, or as number from before the enum was written as text)
    /// reads as before; the built-in ids did not change.
    /// </summary>
    [Theory]
    [InlineData("\"prod\"", "prod")]
    [InlineData("\"Prod\"", "prod")]
    [InlineData("\"test\"", "test")]
    [InlineData("0", "dev")]
    [InlineData("1", "test")]
    [InlineData("2", "prod")]
    [InlineData("3", "other")]
    public async Task An_old_file_reads_its_kinds(string kind, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, $$"""
            { "version": 1, "connections": [ { "id": "6f1e1b6e-0000-0000-0000-000000000001", "name": "A", "kind": {{kind}},
              "address": { "type": "hostPort", "host": "db", "port": 1521, "serviceName": "S" }, "user": "u", "readOnly": true } ] }
            """, ct);

        var file = await new ConnectionStore(FilePath).LoadAsync(ct);

        var profile = Assert.Single(file.Profiles);
        Assert.Equal(ConnectionKind.FromId(expected), profile.Kind);
        Assert.True(profile.ReadOnly);
        Assert.Null(file.Environments);
    }

    /// <summary>WP-103: the file stays at version 1 (older FerretSharp reads it) while the list is the default.</summary>
    [Fact]
    public async Task The_default_list_keeps_version_1_without_environments()
    {
        var ct = TestContext.Current.CancellationToken;
        await new ConnectionStore(FilePath).SaveAsync(new ConnectionsFile([TestProfiles.HostPort()], ConnectionEnvironments.Default.All), ct);

        var json = await File.ReadAllTextAsync(FilePath, ct);

        Assert.Contains("\"version\": 1", json);
        Assert.DoesNotContain("environments", json, StringComparison.Ordinal);
    }

    /// <summary>WP-103: an own environment, a renamed or recolored one or another order writes version 2 with the list.</summary>
    [Fact]
    public async Task An_own_environment_writes_version_2_with_the_list()
    {
        var ct = TestContext.Current.CancellationToken;
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging01"), "Staging", "STG", 3, IsProduction: true);
        var list = ConnectionEnvironments.Default.With([staging]);
        var profile = TestProfiles.HostPort() with { Kind = staging.Kind };

        await new ConnectionStore(FilePath).SaveAsync(new ConnectionsFile([profile], list.All), ct);
        var json = await File.ReadAllTextAsync(FilePath, ct);
        var loaded = await new ConnectionStore(FilePath).LoadAsync(ct);

        Assert.Contains("\"version\": 2", json);
        Assert.Contains("\"kind\": \"env-staging01\"", json);
        Assert.Equal(list.All, ConnectionEnvironments.From(loaded.Environments).All);
        Assert.Equal(staging.Kind, Assert.Single(loaded.Profiles).Kind);
    }

    /// <summary>WP-103: a connection of an environment the list does not know is never written without it (version 2).</summary>
    [Fact]
    public async Task A_connection_of_an_unknown_environment_writes_version_2()
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = TestProfiles.HostPort() with { Kind = ConnectionKind.FromId("env-lost") };

        await new ConnectionStore(FilePath).SaveAsync(new ConnectionsFile([profile]), ct);

        Assert.Contains("\"version\": 2", await File.ReadAllTextAsync(FilePath, ct));
    }

    public void Dispose()
    {
        _folder.Dispose();
    }

    /// <summary>Review 3.83.0 windows, A19: a block copied by hand – connecting one opened the other. Refused, and so never overwritten.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // code review R14, 14
    public async Task One_id_twice_is_refused_with_both_names(bool templates)
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = TestProfiles.HostPort();
        var store = new ConnectionStore(FilePath);
        ConnectionProfile[] twice = [profile with { Name = "DEV" }, profile with { Name = "PROD" }];
        await store.SaveAsync(templates ? new ConnectionsFile([], null, twice) : new ConnectionsFile(twice), ct);

        var error = await Assert.ThrowsAsync<ConnectionStoreException>(() => store.LoadAsync(ct));

        Assert.Contains("„DEV“ und „PROD“", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Review 3.83.0 windows, A31.</summary>
    [Fact]
    public async Task Names_from_a_file_lose_invisible_characters()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new ConnectionStore(FilePath);
        await store.SaveAsync(new ConnectionsFile([TestProfiles.HostPort() with { Name = "DEV\u202EDORP", Group = "\u200B" }]), ct);

        var profile = Assert.Single((await store.LoadAsync(ct)).Profiles);

        Assert.Equal(("DEVDORP", null), (profile.Name, profile.Group));
    }

    /// <summary>Code review R23, 3: a stricter notion of invisible never costs a saved connection, only its dialog and an import ask for another user.</summary>
    [Fact]
    public async Task A_connection_saved_before_loads_whatever_its_names_hold()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new ConnectionStore(FilePath);
        var kind = ConnectionKind.FromId("env-x");
        await store.SaveAsync(new ConnectionsFile(
            [TestProfiles.HostPort() with { Name = "❤\uFE0F ERP\u3164", Group = "❤\uFE0F", User = "APP\u3164", Kind = kind }],
            [.. ConnectionEnvironments.Default.All, new ConnectionEnvironment(kind, "Abnahme\uFE0F")]), ct);

        var file = await store.LoadAsync(ct);

        var profile = Assert.Single(file.Profiles);
        Assert.Equal(("❤\uFE0F ERP", "❤\uFE0F", "APP\u3164"), (profile.Name, profile.Group, profile.User));
        Assert.Equal("Abnahme", ConnectionEnvironments.From(file.Environments).Of(kind).Name);
    }
}
