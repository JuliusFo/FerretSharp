using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>The environments dialog's draft and the connection form's choice of environment (WP-103).</summary>
public sealed class EnvironmentsDraftTests
{
    private static readonly ConnectionEnvironment Staging = new(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);
    private static readonly ConnectionEnvironments List = ConnectionEnvironments.Default.With([Staging]);

    private static EnvironmentRow RowOf(EnvironmentsDraft draft, ConnectionKind kind) => draft.Rows.Single(r => r.Kind == kind);

    /// <summary>What connections use stays, and so does Other (imports land there); everything else can go.</summary>
    [Fact]
    public void Only_an_unused_environment_other_than_Other_can_be_deleted()
    {
        var draft = new EnvironmentsDraft(List, () => [TestApp.Profile("A", ConnectionKind.Test), TestApp.Profile("B", Staging.Kind), TestApp.Profile("C", Staging.Kind)]);

        Assert.Equal(2, draft.CountOf(RowOf(draft, Staging.Kind)));
        Assert.False(draft.CanDelete(RowOf(draft, ConnectionKind.Test)));
        Assert.False(draft.CanDelete(RowOf(draft, ConnectionKind.Other)));
        Assert.True(draft.CanDelete(RowOf(draft, ConnectionKind.Prod)));

        draft.Delete(RowOf(draft, ConnectionKind.Other));
        draft.Delete(RowOf(draft, ConnectionKind.Prod));

        Assert.Equal([ConnectionKind.Dev, ConnectionKind.Test, ConnectionKind.Other, Staging.Kind], draft.Rows.Select(r => r.Kind));
        Assert.Empty(draft.Problems);
        Assert.True(draft.Changed);
    }

    [Fact]
    public void A_new_environment_takes_a_free_color_needs_a_name_and_moves_in_the_list()
    {
        var draft = new EnvironmentsDraft(List, () => []);

        var added = draft.Add();

        Assert.Equal(4, added.Color); // 1, 2, 3 and 8 are taken
        Assert.False(added.IsProduction);
        Assert.True(added.CanChangeProduction);
        Assert.Contains("Namen", Assert.Single(draft.Problems), StringComparison.Ordinal);

        added.Name = " Schulung ";
        draft.Move(added, -1);
        Assert.False(draft.CanMove(draft.Rows[0], -1));

        Assert.Empty(draft.Problems);
        var saved = ConnectionEnvironments.From(draft.ToList());
        Assert.Equal(added.Kind, saved.All[^2].Kind);
        Assert.Equal("Schulung", saved.Of(added.Kind).Name);
    }

    [Fact]
    public void A_built_in_environment_keeps_its_flag_and_its_default_names_stay_empty()
    {
        var draft = new EnvironmentsDraft(ConnectionEnvironments.Default, () => []);
        var prod = RowOf(draft, ConnectionKind.Prod);

        Assert.False(prod.CanChangeProduction);
        Assert.Equal(("", ""), (prod.Name, prod.Short));
        Assert.False(draft.Changed);

        prod.Name = "Live";
        Assert.True(draft.Changed);
        Assert.Equal(("Live", null), (ConnectionEnvironments.From(draft.ToList()).Of(ConnectionKind.Prod).Name, ConnectionEnvironments.From(draft.ToList()).Of(ConnectionKind.Prod).Short));
    }

    /// <summary>
    /// Review WP-103: an environment connections use that the list does not hold gets a line – built-in as by default, an own
    /// one production and waiting for a name; before, "still used" blocked saving with nothing to fix.
    /// </summary>
    [Fact]
    public void An_environment_connections_use_outside_the_list_gets_a_line_to_save_it()
    {
        var withoutTest = ConnectionEnvironments.From(ConnectionEnvironments.Default.All.Where(e => e.Kind != ConnectionKind.Test));
        var gone = ConnectionKind.FromId("env-gone");
        var draft = new EnvironmentsDraft(withoutTest, () => [TestApp.Profile("A", ConnectionKind.Test), TestApp.Profile("B", gone), TestApp.Profile("C", gone)]);

        Assert.Equal([ConnectionKind.Test, gone], draft.Rows.Skip(withoutTest.All.Count).Select(r => r.Kind));
        Assert.Equal((true, 3), (RowOf(draft, gone).IsProduction, RowOf(draft, gone).Color)); // 1, 2 and 8 are taken (E2E WP-103)
        Assert.Contains("Namen", Assert.Single(draft.Problems), StringComparison.Ordinal);

        RowOf(draft, gone).Name = "Altsystem";

        Assert.Empty(draft.Problems);
        Assert.True(draft.Changed);
    }

    [Fact]
    public void Taking_the_flag_away_names_the_connections_before_saving()
    {
        var erp = TestApp.Profile("ERP Staging", Staging.Kind).In(List);
        var draft = new EnvironmentsDraft(List, () => [erp, TestApp.Profile("ERP Prod", ConnectionKind.Prod)]);

        RowOf(draft, Staging.Kind).IsProduction = false;

        Assert.Equal([erp], draft.LoseProtection);
    }

    /// <summary>Picking an environment sets read-only from its flag until the user sets read-only by hand.</summary>
    [Fact]
    public void The_form_defaults_read_only_from_the_environment_and_starts_in_one_of_the_list()
    {
        var withoutDev = ConnectionEnvironments.From([Staging, .. ConnectionEnvironments.Default.All.Where(e => e.Kind != ConnectionKind.Dev)]);
        var form = ConnectionForm.New(null, withoutDev);

        Assert.Equal((Staging.Kind, true), (form.Kind, form.ReadOnly));

        form.Kind = ConnectionKind.Test;
        Assert.False(form.ReadOnly);
        form.Kind = Staging.Kind;
        Assert.True(form.IsProduction);
        Assert.True(form.ReadOnly);

        form.SetReadOnly(false);
        form.Kind = ConnectionKind.Prod;
        Assert.False(form.ReadOnly);

        // Review WP-103: the flag set in the environments dialog over the form sets the default as well.
        var fresh = ConnectionForm.New(null, ConnectionEnvironments.Default.With([Staging with { IsProduction = false }]));
        fresh.Kind = Staging.Kind;
        Assert.False(fresh.ReadOnly);
        fresh.Environments = List;
        Assert.True(fresh.ReadOnly);
    }

    /// <summary>A connection whose environment the list no longer holds is saved only after picking one.</summary>
    [Fact]
    public void The_form_asks_for_an_environment_the_list_does_not_hold()
    {
        var form = ConnectionForm.FromProfile(TestApp.Profile("ERP", ConnectionKind.FromId("env-gone")), List);

        Assert.Equal(ConnectionText.EnvironmentMissing, form.ToProfile().Errors[ConnectionField.Environment]);

        form.Kind = Staging.Kind;
        var (profile, errors) = form.ToProfile();
        Assert.Empty(errors);
        Assert.Equal(Staging, profile.Environment);
    }
}
