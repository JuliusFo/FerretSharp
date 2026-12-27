using FerretSharp.Core.Settings;

namespace FerretSharp.Core.Tests.Settings;

public sealed class ShortcutMapTests
{
    private static KeyChord Chord(string text) => KeyChord.Parse(text)!;

    /// <summary>Until WP-25 these were constants in Shell.razor, grid.js and RowFormPanel – the defaults keep them.</summary>
    [Fact]
    public void Defaults_are_the_keys_before_wp_25()
    {
        var map = new ShortcutMap();

        Assert.Equal(
            // ctrl+shift+u since WP-30 (change overview)
            ["ctrl+shift+o", "alt+o", "alt+arrowleft", "alt+arrowright", "ctrl+enter", "f5", "ctrl+f", "ctrl+s", "ctrl+shift+enter", "ctrl+shift+u", "ctrl+shift+q", "ctrl+shift+l", "alt+x",
             // WP-39: the workspaces, the user's exception to "no default key after 3.20"
             "ctrl+1", "ctrl+2", "ctrl+3", "ctrl+4", "ctrl+5", "ctrl+6", "ctrl+7", "ctrl+8", "ctrl+9"],
            map.GlobalCombos);
        Assert.Equal(Chord("alt+enter"), map.Chord(ShortcutAction.ToggleForm));
        Assert.Equal(Chord("alt+arrowup"), map.Chord(ShortcutAction.FormPrevious));
        Assert.Equal(Chord("alt+arrowdown"), map.Chord(ShortcutAction.FormNext));
        Assert.Equal(Chord("ctrl+z"), map.Chord(ShortcutAction.UndoEdit)); // WP-30, only in the grid
        Assert.Equal(Chord("ctrl+y"), map.Chord(ShortcutAction.RedoEdit));
        Assert.Null(map.Chord(ShortcutAction.CloseTab)); // after 3.20: new actions start without a key
        Assert.Null(map.Chord(ShortcutAction.CloseOtherTabs));
        Assert.Null(map.Chord(ShortcutAction.CloseAllTabs));
        Assert.Null(map.Chord(ShortcutAction.QuickOpen)); // WP-38
        Assert.Null(map.Chord(ShortcutAction.CommandPalette));
        Assert.False(map.HasChanges);
    }

    [Fact]
    public void Every_action_has_a_valid_unique_default()
    {
        var map = new ShortcutMap();

        Assert.Equal(Enum.GetValues<ShortcutAction>(), ShortcutMap.Definitions.Select(d => d.Action));
        var keyed = ShortcutMap.Definitions.Where(d => d.DefaultChord is not null).ToList();
        Assert.All(keyed, d =>
        {
            var check = map.Check(d.Action, d.DefaultChord!);
            Assert.Null(check.Error);
            Assert.Null(check.Conflict);
        });
        Assert.Equal(keyed.Count, keyed.Select(d => d.Default).Distinct().Count());
    }

    /// <summary>
    /// Deep review 3.84.0 settings-keys, SK11: two actions with one key in the file – the page and the tooltips named it for both, only
    /// the first ran. In the grid a global key always comes first. The entries of the file stay.
    /// </summary>
    [Fact]
    public void A_key_stored_for_two_actions_belongs_to_the_one_that_runs()
    {
        var stored = SettingsMap.From([new("Refresh", "ctrl+k"), new("Flush", "ctrl+k"), new("ToggleForm", "ctrl+m"), new("CloseTab", "ctrl+m")]);

        var map = new ShortcutMap(stored);

        var first = map.ActionFor("ctrl+k", ShortcutScope.Global);
        Assert.Equal(Chord("ctrl+k"), map.Chord(first!.Value));
        Assert.Null(map.Chord(first == ShortcutAction.Refresh ? ShortcutAction.Flush : ShortcutAction.Refresh));
        Assert.Equal((Chord("ctrl+m"), null), (map.Chord(ShortcutAction.CloseTab), map.Chord(ShortcutAction.ToggleForm)));
        Assert.Equal(stored, map.Overrides);

        // Given to a third action or a connection, both lose it – the other one had it again at once (code review of R33, 1).
        var given = new ShortcutMap(map.With(ShortcutAction.QuickOpen, Chord("ctrl+k")));
        Assert.Equal((Chord("ctrl+k"), null, null), (given.Chord(ShortcutAction.QuickOpen), given.Chord(ShortcutAction.Refresh), given.Chord(ShortcutAction.Flush)));
        var toConnection = new ShortcutMap(map.Losing(first.Value), SettingsMap.From([new(Kasse.ToString(), "ctrl+k")]));
        Assert.Equal(Chord("ctrl+k"), toConnection.ConnectionChord(Kasse));
    }

    /// <summary>Code review of R33, 2: the grid and the form do not meet – both may have the same key.</summary>
    [Fact]
    public void The_grid_and_the_form_may_have_the_same_key()
    {
        var map = new ShortcutMap(SettingsMap.From([new("FormNext", "ctrl+m"), new("CopyAsTable", "ctrl+m")]));

        Assert.Equal((Chord("ctrl+m"), Chord("ctrl+m")), (map.Chord(ShortcutAction.FormNext), map.Chord(ShortcutAction.CopyAsTable)));
    }

    /// <summary>Code review of R33, 7: "Find column" back on Ctrl+F said that the editors lose their search – which it opens.</summary>
    [Fact]
    public void An_action_gets_its_own_default_back_without_a_warning()
    {
        var map = new ShortcutMap(SettingsMap.From([new("FindColumn", "f9")]));

        Assert.True(map.Check(ShortcutAction.FindColumn, Chord("ctrl+f")).IsFine);
        Assert.NotNull(map.Check(ShortcutAction.QuickOpen, Chord("ctrl+f")).Warning);
    }

    /// <summary>SK12: ^ and ´ of a German keyboard both arrive as "Dead" – with Ctrl one ran the other's action.</summary>
    [Theory]
    [InlineData("Dead")]
    [InlineData("Process")]
    [InlineData("Unidentified")]
    public void A_key_that_cannot_be_told_apart_is_none(string key)
    {
        Assert.Null(KeyChord.FromEvent(key, ctrl: true, shift: false, alt: false));
        Assert.Null(KeyChord.Parse("ctrl+" + key));
    }

    /// <summary>The definitions as if Alt+X's action had come after 3.20: new actions start without a key.</summary>
    private static IReadOnlyList<ShortcutDefinition> RunScriptUnbound =>
        [.. ShortcutMap.Definitions.Select(d => d.Action == ShortcutAction.RunScript ? d with { Default = null } : d)];

    [Fact]
    public void An_action_without_a_default_key_is_unchanged_until_the_user_gives_it_one()
    {
        var map = new ShortcutMap(RunScriptUnbound);

        Assert.Null(map.Chord(ShortcutAction.RunScript));
        Assert.True(map.IsDefault(ShortcutAction.RunScript));
        Assert.False(map.HasChanges);
        Assert.Null(map.ActionFor("alt+x", ShortcutScope.Global));
        Assert.DoesNotContain("alt+x", map.GlobalCombos);
    }

    [Fact]
    public void A_key_for_an_action_without_a_default_is_stored_and_removed_again()
    {
        var overrides = new ShortcutMap(RunScriptUnbound).With(ShortcutAction.RunScript, Chord("ctrl+k"));
        var map = new ShortcutMap(RunScriptUnbound, overrides);

        Assert.Equal(SettingsMap.From(new Dictionary<string, string> { ["RunScript"] = "ctrl+k" }), overrides);
        Assert.Equal(ShortcutAction.RunScript, map.ActionFor("ctrl+k", ShortcutScope.Global));
        Assert.False(map.IsDefault(ShortcutAction.RunScript));
        Assert.Empty(map.With(ShortcutAction.RunScript, null)); // no key is its default: nothing to store
        Assert.Empty(map.Without(ShortcutAction.RunScript));
    }

    [Fact]
    public void A_changed_shortcut_replaces_the_default()
    {
        var map = new ShortcutMap(new ShortcutMap().With(ShortcutAction.Flush, Chord("ctrl+shift+s")));

        Assert.Equal(ShortcutAction.Flush, map.ActionFor("ctrl+shift+s", ShortcutScope.Global));
        Assert.Null(map.ActionFor("ctrl+s", ShortcutScope.Global));
        Assert.Contains("ctrl+shift+s", map.GlobalCombos);
        Assert.Equal(SettingsMap.From(new Dictionary<string, string> { ["Flush"] = "ctrl+shift+s" }), map.Overrides);
    }

    [Fact]
    public void Local_shortcuts_are_found_only_where_they_are_caught()
    {
        var map = new ShortcutMap();

        Assert.Null(map.ActionFor("alt+enter", ShortcutScope.Global));
        Assert.Equal(ShortcutAction.ToggleForm, map.ActionFor("alt+enter", ShortcutScope.GridAndForm, ShortcutScope.Form));
        Assert.Equal(ShortcutAction.FormNext, map.ActionFor("alt+arrowdown", ShortcutScope.GridAndForm, ShortcutScope.Form));
        Assert.DoesNotContain("alt+enter", map.GlobalCombos);
    }

    [Fact]
    public void Taking_over_a_used_key_leaves_the_other_action_without_one()
    {
        var map = new ShortcutMap();
        Assert.Equal(ShortcutAction.Refresh, map.Check(ShortcutAction.Flush, Chord("f5")).Conflict);

        var changed = new ShortcutMap(map.With(ShortcutAction.Flush, Chord("f5")));

        Assert.Equal(ShortcutAction.Flush, changed.ActionFor("f5", ShortcutScope.Global));
        Assert.Null(changed.Chord(ShortcutAction.Refresh));
        Assert.Equal("", changed.Overrides["Refresh"]);
    }

    [Fact]
    public void Setting_the_default_again_removes_the_entry()
    {
        var changed = new ShortcutMap(new ShortcutMap().With(ShortcutAction.Flush, Chord("ctrl+shift+s")));

        Assert.Empty(changed.With(ShortcutAction.Flush, Chord("ctrl+s")));
        Assert.Empty(changed.Without(ShortcutAction.Flush));
    }

    /// <summary>
    /// R4a: Refresh moved to F6, Find column got F5, then Refresh was reset – both had F5, and Find column did nothing (the
    /// first definition wins). The reset now takes the key back like setting it.
    /// </summary>
    [Fact]
    public void A_reset_takes_the_default_key_back_from_the_action_that_has_it_meanwhile()
    {
        var map = new ShortcutMap(new ShortcutMap().With(ShortcutAction.Refresh, Chord("f6")));
        map = new ShortcutMap(map.With(ShortcutAction.FindColumn, Chord("f5")));
        Assert.Equal(ShortcutAction.FindColumn, map.Check(ShortcutAction.Refresh, Chord("f5")).Conflict); // what the page asks first

        var reset = new ShortcutMap(map.Without(ShortcutAction.Refresh));

        Assert.Equal(Chord("f5"), reset.Chord(ShortcutAction.Refresh));
        Assert.Null(reset.Chord(ShortcutAction.FindColumn));
        Assert.Equal(ShortcutAction.Refresh, reset.ActionFor("f5", ShortcutScope.Global));
    }

    [Theory]
    [InlineData("alt+f4")]
    [InlineData("f12")]
    [InlineData("ctrl+alt+q")] // AltGr+Q is @ on a German keyboard
    [InlineData("o")]
    [InlineData("shift+o")]
    [InlineData("enter")]
    public void Refuses_keys_windows_takes_or_typing_needs(string text) =>
        Assert.NotNull(new ShortcutMap().Check(ShortcutAction.Flush, Chord(text)).Error);

    [Theory]
    [InlineData(ShortcutAction.Flush, "ctrl+z", true)] // Monaco's undo
    [InlineData(ShortcutAction.Flush, "ctrl+space", true)]
    [InlineData(ShortcutAction.Flush, "alt+shift+s", true)] // keyboard layout switch
    [InlineData(ShortcutAction.FormNext, "alt+arrowdown", false)] // only in the form: Monaco keeps its key
    [InlineData(ShortcutAction.Flush, "f9", false)]
    public void Warns_when_the_editors_lose_a_key(ShortcutAction action, string text, bool warns) =>
        Assert.Equal(warns, new ShortcutMap().Check(action, Chord(text)).Warning is not null);

    [Fact]
    public void A_grid_action_never_gets_ctrl_c()
    {
        Assert.NotNull(new ShortcutMap().Check(ShortcutAction.CopyColumnValues, Chord("ctrl+c")).Error);
        Assert.NotNull(new ShortcutMap().Check(ShortcutAction.ToggleForm, Chord("ctrl+c")).Error);
        Assert.Null(new ShortcutMap().Check(ShortcutAction.Flush, Chord("ctrl+c")).Error); // global: before the grid, with a warning
    }

    [Theory]
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+a", true)] // select all rows
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+space", true)]
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+shift+arrowdown", true)]
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+arrowdown", true)] // review 3.44.0, A34: to the last row
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+end", true)]
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+d", true)] // WP-59: fill down
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+v", true)] // fix-grid-paste: a value into the cells
    [InlineData(ShortcutAction.CopyColumnValues, "ctrl+shift+k", false)]
    [InlineData(ShortcutAction.FormNext, "ctrl+a", false)] // only in the form
    public void Warns_when_the_grid_loses_a_key(ShortcutAction action, string text, bool warns) =>
        Assert.Equal(warns, new ShortcutMap().Check(action, Chord(text)).Warning is not null);

    /// <summary>Shift+Alt+F formats SQL in the editor (WP-111): listed with the fixed keys, named when a global action takes it (review).</summary>
    [Fact]
    public void Shift_alt_f_is_listed_as_formatting_and_named_when_an_action_takes_it()
    {
        Assert.Equal("Shift+Alt+F", ShortcutMap.Fixed.Single(f => f.Label == "SQL formatieren: die Markierung, sonst das ganze Skript").Keys);
        Assert.Contains("SQL formatieren im SQL-Editor", new ShortcutMap().Check(ShortcutAction.Flush, Chord("shift+alt+f")).Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void The_fixed_keys_list_the_grid_selection_keys()
    {
        var keys = ShortcutMap.Fixed.ToDictionary(f => f.Label, f => f.Keys);

        Assert.Equal("Shift+↑, Shift+↓, Shift+Bild↑, Shift+Bild↓", keys["Markierung erweitern (die Pfeiltasten allein verschieben sie)"]);
        Assert.Equal("Shift+Pos1, Shift+Ende, Ctrl+Shift+↑, Ctrl+Shift+↓", keys["Bis zur ersten oder letzten Zeile markieren"]);
        Assert.Equal("Shift+←, Shift+→", keys["Zellen ab der fokussierten markieren (danach erweitern Shift+↑ ↓ und Shift+Bild↑/↓; Ziehen mit der Maus geht auch)"]);
        Assert.Equal("Leertaste", keys["Fokussierte Zeile markieren oder Markierung aufheben"]);
        Assert.Equal("Ctrl+D", keys["Markierte Zellen mit den Werten der obersten Zeile nach unten ausfüllen"]); // WP-59
        Assert.Equal("Ctrl+V", keys["Einen Wert in die markierten Zellen, die markierten Zeilen oder die Zelle einfügen"]);
        Assert.Equal("Ctrl+A", keys["Alle Zeilen markieren"]);
        Assert.Equal("Esc", keys["Markierung aufheben"]);
    }

    [Fact]
    public void Removed_unknown_and_broken_entries_are_handled()
    {
        var map = new ShortcutMap(SettingsMap.From(new Dictionary<string, string>
        {
            ["NewLinq"] = "",
            ["SomethingNewer"] = "ctrl+k",
            ["Flush"] = "nonsense+",
            ["Commit"] = "alt+f4",
        }));

        Assert.Null(map.Chord(ShortcutAction.NewLinq));
        Assert.DoesNotContain("ctrl+shift+l", map.GlobalCombos);
        Assert.Equal(Chord("ctrl+s"), map.Chord(ShortcutAction.Flush)); // unreadable: default
        Assert.Equal(Chord("ctrl+shift+enter"), map.Chord(ShortcutAction.Commit)); // reserved: default
        Assert.Equal("ctrl+k", map.With(ShortcutAction.Refresh, Chord("f6"))["SomethingNewer"]);
        Assert.Equal(SettingsMap.From(new Dictionary<string, string> { ["SomethingNewer"] = "ctrl+k" }), map.Reset());
    }

    [Fact]
    public async Task Shortcuts_round_trip_through_the_settings_file()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));
        var overrides = new ShortcutMap().With(ShortcutAction.RunScript, Chord("ctrl+shift+x"));

        await store.SaveAsync(new AppSettings { Shortcuts = overrides }, TestContext.Current.CancellationToken);
        var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(overrides, loaded.Shortcuts);
        Assert.Contains("\"RunScript\": \"ctrl+shift+x\"", await File.ReadAllTextAsync(store.FilePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Files_from_before_wp_25_have_no_changes()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));
        await File.WriteAllTextAsync(store.FilePath, """{ "version": 1, "settings": { "theme": "dark" } }""", TestContext.Current.CancellationToken);

        Assert.Empty((await store.LoadAsync(TestContext.Current.CancellationToken)).Shortcuts);
    }

    /// <summary>
    /// WP-39: Ctrl+1 … 9 switch workspaces by default, but a key the user gave another action or a connection stays there – the
    /// switch then has none, and that counts as its default (nothing to reset, no change to report).
    /// </summary>
    [Fact]
    public void Workspace_keys_yield_to_keys_the_user_gave_an_action_or_a_connection()
    {
        var map = new ShortcutMap(
            SettingsMap.From(new Dictionary<string, string> { ["CloseTab"] = "ctrl+2", ["SwitchWorkspace4"] = "alt+4", ["SwitchWorkspace5"] = "" }),
            Connections((Erp, "ctrl+3")));

        Assert.Equal(ShortcutAction.SwitchWorkspace1, map.ActionFor("ctrl+1", ShortcutScope.Global));
        Assert.Equal(ShortcutAction.CloseTab, map.ActionFor("ctrl+2", ShortcutScope.Global));
        Assert.Equal(Erp, map.ConnectionFor("ctrl+3"));
        Assert.Null(map.ActionFor("ctrl+3", ShortcutScope.Global));
        Assert.Equal([null, null], [map.Chord(ShortcutAction.SwitchWorkspace2), map.Chord(ShortcutAction.SwitchWorkspace3)]);
        Assert.True(map.HasYielded(ShortcutAction.SwitchWorkspace2) && map.IsDefault(ShortcutAction.SwitchWorkspace2));
        Assert.True(map.HasYielded(ShortcutAction.SwitchWorkspace3) && map.IsDefault(ShortcutAction.SwitchWorkspace3));
        Assert.Equal(Chord("alt+4"), map.Chord(ShortcutAction.SwitchWorkspace4)); // set by the user: no yielding
        Assert.Null(map.Chord(ShortcutAction.SwitchWorkspace5)); // removed by the user
        Assert.False(map.HasYielded(ShortcutAction.SwitchWorkspace5) || map.IsDefault(ShortcutAction.SwitchWorkspace5));

        // Taking the key back on purpose takes it from the action; resetting all keeps the connection's key.
        var takenBack = map.With(ShortcutAction.SwitchWorkspace2, Chord("ctrl+2"));
        Assert.False(takenBack.TryGetValue("CloseTab", out _)); // back to its default: no key
        Assert.Equal(ShortcutAction.SwitchWorkspace2, new ShortcutMap(takenBack).ActionFor("ctrl+2", ShortcutScope.Global));
        Assert.Equal(map.ConnectionOverrides, map.ConnectionsWithout(map.Defaults));
        Assert.Equal(ShortcutAction.SwitchWorkspace2, new ShortcutMap(map.Reset(), map.ConnectionOverrides).ActionFor("ctrl+2", ShortcutScope.Global));
    }

    [Theory]
    [InlineData(1, ShortcutAction.SwitchWorkspace1)]
    [InlineData(9, ShortcutAction.SwitchWorkspace9)]
    [InlineData(0, null)]
    [InlineData(10, null)]
    public void A_workspace_position_and_its_switch_action_map_both_ways(int position, ShortcutAction? action)
    {
        Assert.Equal(action, ShortcutMap.SwitchWorkspace(position));
        if (action is { } a)
        {
            Assert.Equal(position, ShortcutMap.WorkspacePosition(a));
        }
    }

    /// <summary>
    /// Review WP-39: a key given away after the update (to an action or a connection) leaves no "no key" entry for the switch –
    /// it gives way by itself and comes back once the key is free. A connection entry this version ignores takes nothing.
    /// </summary>
    [Fact]
    public void A_workspace_key_given_away_later_comes_back_when_it_is_free_again()
    {
        var toAction = new ShortcutMap(new ShortcutMap().With(ShortcutAction.CloseTab, Chord("ctrl+2")));
        Assert.False(toAction.Overrides.ContainsKey("SwitchWorkspace2"));
        Assert.True(toAction.HasYielded(ShortcutAction.SwitchWorkspace2) && toAction.IsDefault(ShortcutAction.SwitchWorkspace2));
        Assert.Equal(ShortcutAction.SwitchWorkspace2,
            new ShortcutMap(toAction.With(ShortcutAction.CloseTab, Chord("ctrl+w"))).ActionFor("ctrl+2", ShortcutScope.Global));

        var plain = new ShortcutMap();
        var toConnection = new ShortcutMap(plain.Losing(ShortcutAction.SwitchWorkspace1), plain.WithConnection(Erp, Chord("ctrl+1")));
        Assert.Equal(Erp, toConnection.ConnectionFor("ctrl+1"));
        Assert.Equal(ShortcutAction.SwitchWorkspace1,
            new ShortcutMap(toConnection.Overrides, toConnection.WithConnection(Erp, null)).ActionFor("ctrl+1", ShortcutScope.Global));
        Assert.Equal("", plain.Losing(ShortcutAction.Flush)["Flush"]); // any other action loses its key as before

        var ignored = new ShortcutMap(null, SettingsMap.From(new Dictionary<string, string> { ["not-a-guid"] = "ctrl+1" }));
        Assert.Equal(ShortcutAction.SwitchWorkspace1, ignored.ActionFor("ctrl+1", ShortcutScope.Global));
    }

    private static readonly Guid Erp = Guid.Parse("6f1e1b6e-0000-0000-0000-000000000001");
    private static readonly Guid Kasse = Guid.Parse("6f1e1b6e-0000-0000-0000-000000000002");

    private static SettingsMap Connections(params (Guid Id, string Combo)[] keys) =>
        SettingsMap.From(keys.Select(k => new KeyValuePair<string, string>(k.Id.ToString(), k.Combo)));

    /// <summary>WP-66: a connection's key is caught everywhere like a global action and leads to the connection.</summary>
    [Fact]
    public void A_connection_key_is_global_and_finds_its_connection()
    {
        var map = new ShortcutMap(connections: Connections((Erp, "alt+1")));

        Assert.Contains("alt+1", map.GlobalCombos);
        Assert.Equal(Chord("alt+1"), map.ConnectionChord(Erp));
        Assert.Equal(Erp, map.ConnectionFor("alt+1"));
        Assert.Null(map.ConnectionFor("alt+2"));
        Assert.Null(map.ConnectionChord(Kasse));
        Assert.Null(map.ActionFor("alt+1", ShortcutScope.Global));
    }

    /// <summary>Stored by hand or before an action got the key: unusable keys do nothing, an action's key stays the action's.</summary>
    [Fact]
    public void Unusable_or_taken_connection_keys_do_nothing_but_stay_stored()
    {
        var stored = SettingsMap.From(
        [
            new(Erp.ToString(), "alt+o"), // the previous connection's
            new(Kasse.ToString(), "ctrl+alt+k"), // AltGr
            new("not-a-guid", "alt+3"),
        ]);

        var map = new ShortcutMap(connections: stored);

        Assert.Null(map.ConnectionChord(Erp));
        Assert.Null(map.ConnectionChord(Kasse));
        Assert.Equal(ShortcutAction.PreviousConnection, map.ActionFor("alt+o", ShortcutScope.Global));
        Assert.DoesNotContain("alt+3", map.GlobalCombos);
        Assert.Equal(stored, map.ConnectionOverrides);
        Assert.Equal("alt+3", map.WithConnection(Erp, Chord("alt+1"))["not-a-guid"]);
    }

    [Fact]
    public void Checking_a_connection_key_names_the_action_or_connection_that_has_it()
    {
        var map = new ShortcutMap(connections: Connections((Erp, "alt+1")));

        Assert.True(map.CheckConnection(Kasse, Chord("alt+2")).IsFine);
        Assert.True(map.CheckConnection(Erp, Chord("alt+1")).IsFine); // its own
        Assert.Equal(Erp, map.CheckConnection(Kasse, Chord("alt+1")).ConflictConnection);
        Assert.Equal(ShortcutAction.PreviousConnection, map.CheckConnection(Kasse, Chord("alt+o")).Conflict);
        Assert.NotNull(map.CheckConnection(Kasse, Chord("ctrl+alt+1")).Error);
        Assert.NotNull(map.CheckConnection(Kasse, Chord("k")).Error);
        Assert.NotNull(map.CheckConnection(Kasse, Chord("ctrl+c")).Warning); // the editors' copy
        Assert.Equal(Erp, map.Check(ShortcutAction.CloseTab, Chord("alt+1")).ConflictConnection);
    }

    [Fact]
    public void Giving_a_key_takes_it_from_the_connection_that_had_it()
    {
        var map = new ShortcutMap(connections: Connections((Erp, "alt+1")));

        Assert.Equal(Connections((Kasse, "alt+1")), map.WithConnection(Kasse, Chord("alt+1")));
        Assert.Equal(SettingsMap.Empty, map.WithConnection(Erp, null));
        Assert.Equal(SettingsMap.Empty, map.ConnectionsWithout([Chord("alt+1")]));
        Assert.Equal(map.ConnectionOverrides, map.ConnectionsWithout([Chord("alt+2"), null]));
    }

    [Fact]
    public async Task Connection_keys_round_trip_through_the_settings_file()
    {
        using var folder = new TestFolder();
        var store = new SettingsStore(folder.Combine("settings.json"));
        var keys = Connections((Erp, "alt+1"));

        await store.SaveAsync(new AppSettings { ConnectionShortcuts = keys }, TestContext.Current.CancellationToken);
        Assert.Equal(keys, (await store.LoadAsync(TestContext.Current.CancellationToken)).ConnectionShortcuts);

        await File.WriteAllTextAsync(store.FilePath, """{ "version": 1, "settings": { "connectionShortcuts": null } }""", TestContext.Current.CancellationToken);
        Assert.Same(SettingsMap.Empty, (await store.LoadAsync(TestContext.Current.CancellationToken)).ConnectionShortcuts);
    }
}
