using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>The user's list of environments (WP-103) and the protection that hangs on its production flag.</summary>
public sealed class ConnectionEnvironmentsTests
{
    private static readonly ConnectionKind Staging = ConnectionKind.FromId("env-staging");
    private static readonly ConnectionKind Training = ConnectionKind.FromId("env-training");

    private static ConnectionProfile In(ConnectionKind kind) => TestProfiles.HostPort() with { Kind = kind };

    /// <summary>
    /// The built-in flags are fixed whatever the file says (decision of the user, 2026-12-05), colors outside the palette fall
    /// back, Other is always there, an id counts once – the first wins. Names and short labels lose invisible characters and
    /// what is longer than the dialog allows; an own environment without a name gets one (review WP-103).
    /// </summary>
    [Fact]
    public void A_list_from_a_file_is_made_whole()
    {
        var list = ConnectionEnvironments.From(
        [
            new ConnectionEnvironment(ConnectionKind.Prod, "Live", Color: 3, IsProduction: false),
            new ConnectionEnvironment(ConnectionKind.Dev, " Entwicklung ", "DEV", Color: 42, IsProduction: true),
            new ConnectionEnvironment(Staging, "Staging", Color: 99, IsProduction: true),
            new ConnectionEnvironment(Staging, "Staging twice"),
            null,
            new ConnectionEnvironment(Training, "Sch‮ulung\u0007" + new string('x', 100), "TRAINING​"),
            new ConnectionEnvironment(ConnectionKind.FromId("env-nameless"), " "),
        ]);

        Assert.Equal(("Schulung" + new string('x', ConnectionEnvironments.MaxNameLength - 8), "TRAINI"), (list.Of(Training).Name, list.Of(Training).Short));
        Assert.Equal("Umgebung ohne Namen (less)", list.Of(ConnectionKind.FromId("env-nameless")).Name);
        Assert.Equal([ConnectionKind.Prod, ConnectionKind.Dev, Staging, Training, ConnectionKind.FromId("env-nameless"), ConnectionKind.Other], list.All.Select(e => e.Kind));
        Assert.True(list.IsProduction(ConnectionKind.Prod));
        Assert.False(list.IsProduction(ConnectionKind.Dev));
        Assert.Equal(("Entwicklung", null, 1), (list.Of(ConnectionKind.Dev).Name, list.Of(ConnectionKind.Dev).Short, list.Of(ConnectionKind.Dev).Color));
        Assert.Equal(("Staging", 0, true), (list.Of(Staging).Name, list.Of(Staging).Color, list.Of(Staging).IsProduction));
        Assert.Same(ConnectionEnvironments.Default, ConnectionEnvironments.From(null));
        Assert.True(ConnectionEnvironments.From([.. ConnectionEnvironments.Default.All]).IsDefault);
    }

    /// <summary>
    /// Without the list a connection is never less protected than with it: built-in environments as by default, any other
    /// as production until the list says otherwise.
    /// </summary>
    [Theory]
    [InlineData("prod", true)]
    [InlineData("test", false)]
    [InlineData("other", false)]
    [InlineData("env-staging", true)]
    public void An_unresolved_connection_is_production_unless_its_environment_is_a_built_in_one_without_the_flag(string kind, bool production) =>
        Assert.Equal(production, In(ConnectionKind.FromId(kind)).IsProduction);

    [Fact]
    public void A_resolved_connection_follows_the_flag_of_its_environment()
    {
        var list = ConnectionEnvironments.Default.With([new ConnectionEnvironment(Staging, "Staging", "STG", 3)]);

        var profile = In(Staging).In(list);

        Assert.False(profile.IsProduction);
        Assert.False(profile.MasksValues);
        Assert.Equal("STG", profile.Environment.ShortLabel);
        Assert.True((profile with { Kind = Training }).IsProduction); // moved to an unknown one: protected again
    }

    /// <summary>A built-in profile resolved in an unchanged list equals the same profile never resolved (the window compares them).</summary>
    [Fact]
    public void Resolving_in_the_default_list_changes_nothing()
    {
        var profile = In(ConnectionKind.Test);

        Assert.Equal(profile, profile.In(ConnectionEnvironments.Default));
    }

    [Theory]
    [InlineData("without other", "Sonstige")]
    [InlineData("used one removed", "noch Verbindungen")]
    [InlineData("own without name", "Namen")]
    [InlineData("name too long", "höchstens")]
    [InlineData("short too long", "höchstens")]
    [InlineData("own with a name nobody sees", "Namen")]
    [InlineData("name twice", "Zwei Umgebungen")]
    [InlineData("name twice but for a filler", "Zwei Umgebungen")] // saved without it (code review R23, 3)
    [InlineData("fine", null)]
    public void A_list_that_cannot_be_saved_says_why(string what, string? expected)
    {
        List<ConnectionEnvironment> list = [.. ConnectionEnvironments.Default.All, new(Staging, "Staging")];
        switch (what)
        {
            case "without other": list.RemoveAll(e => e.Kind == ConnectionKind.Other); break;
            case "used one removed": list.RemoveAll(e => e.Kind == Staging); break;
            case "own without name": list[^1] = list[^1] with { Name = " " }; break;
            case "name too long": list[^1] = list[^1] with { Name = new string('x', ConnectionEnvironments.MaxNameLength + 1) }; break;
            case "short too long": list[^1] = list[^1] with { Short = new string('x', ConnectionEnvironments.MaxShortLength + 1) }; break;
            case "own with a name nobody sees": list[^1] = list[^1] with { Name = "\u3164" }; break;
            case "name twice": list[0] = list[0] with { Name = "staging" }; break;
            case "name twice but for a filler": list[0] = list[0] with { Name = "Staging\uFE0F\u3164" }; break;
        }

        var problems = ConnectionEnvironments.Problems(list, [Staging, ConnectionKind.Test]);

        if (expected is null)
        {
            Assert.Empty(problems);
        }
        else
        {
            Assert.Contains(expected, Assert.Single(problems), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Taking_the_flag_away_names_the_connections_that_lose_protection()
    {
        var before = ConnectionEnvironments.Default.With([new ConnectionEnvironment(Staging, "Staging", IsProduction: true)]);
        var after = ConnectionEnvironments.From([.. before.All.Select(e => e.Kind == Staging ? e with { IsProduction = false } : e)]);
        var staging = In(Staging) with { Name = "ERP Staging" };

        Assert.Equal([staging], before.LoseProtection(after, [staging, In(ConnectionKind.Prod), In(ConnectionKind.Test)]));
        Assert.Empty(after.LoseProtection(before, [staging]));
    }

    /// <summary>An import brings the definitions of unknown environments; the ones known here keep this computer's.</summary>
    [Fact]
    public void Environments_of_an_import_are_added_at_the_end_known_ones_stay()
    {
        var local = ConnectionEnvironments.Default.With([new ConnectionEnvironment(Staging, "Staging", Color: 3)]);

        var merged = local.With([new ConnectionEnvironment(Staging, "Other name", IsProduction: true), new ConnectionEnvironment(Training, "Schulung")]);

        Assert.Equal([.. local.All.Select(e => e.Kind), Training], merged.All.Select(e => e.Kind));
        Assert.Equal("Staging", merged.Of(Staging).Name);
        Assert.Same(local, local.With([local.Of(Staging)]));
    }

    [Theory]
    [InlineData("prod", "PROD")]
    [InlineData("Dev", "DEV")]
    [InlineData("other", "")]
    public void Built_in_ids_are_read_in_any_case_and_keep_their_short_label(string id, string shortLabel)
    {
        var kind = ConnectionKind.FromId(id);

        Assert.True(kind.IsBuiltIn);
        Assert.Equal(shortLabel, ConnectionEnvironments.Default.Of(kind).ShortLabel);
    }

    [Fact]
    public void A_new_environment_gets_an_id_no_built_in_one_has()
    {
        var kind = ConnectionKind.NewCustom();

        Assert.False(kind.IsBuiltIn);
        Assert.StartsWith("env-", kind.Id, StringComparison.Ordinal);
        Assert.NotEqual(kind, ConnectionKind.NewCustom());
    }
}
