using FerretSharp.Core.Connections;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>Texts of the shell's state classes in both UI languages (WP-29).</summary>
public sealed class ShellTextTests
{
    [Fact]
    public void Connection_kinds_are_named_in_the_UI_language()
    {
        Assert.Equal("Produktion", ConnectionKindInfo.Label(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod)));
        Assert.Equal("Sonstige", ConnectionKindInfo.Label(ConnectionEnvironments.BuiltIn(ConnectionKind.Other)));

        using (UiCulture.Use("en"))
        {
            Assert.Equal("Production", ConnectionKindInfo.Label(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod)));
            Assert.Equal("Development", ConnectionKindInfo.Label(ConnectionEnvironments.BuiltIn(ConnectionKind.Dev)));
            Assert.Equal("Other", ConnectionKindInfo.Label(ConnectionEnvironments.BuiltIn(ConnectionKind.Other)));
        }

        // The badge is the same in both languages.
        Assert.Equal("PROD", ConnectionKindInfo.Short(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod)));

        // A plain list says production in words – not twice for the built-in Prod (second review of WP-103).
        Assert.Equal("Produktion", ConnectionKindInfo.Choice(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod)));
        Assert.Equal("Abnahme · Prod", ConnectionKindInfo.Choice(new ConnectionEnvironment(ConnectionKind.FromId("env-a"), "Abnahme", IsProduction: true)));
        Assert.Equal("Live · Prod", ConnectionKindInfo.Choice(ConnectionEnvironments.BuiltIn(ConnectionKind.Prod) with { Name = "Live" }));
    }

    [Fact]
    public void Editing_a_connection_keeps_its_script_folder()
    {
        var profile = TestApp.Profile("ERP") with { ScriptFolder = @"C:\Repos\Erp\db" };

        var (edited, errors) = ConnectionForm.FromProfile(profile).ToProfile();

        Assert.Empty(errors);
        Assert.Equal(profile, edited);
    }

    /// <summary>The form dropped the solution chosen for the code usage: every save in the dialog cleared it.</summary>
    [Fact]
    public void Editing_or_copying_a_connection_keeps_its_chosen_solution()
    {
        var profile = TestApp.Profile("ERP") with { CodeSolution = @"C:\Repos\Erp\Erp.slnx" };

        Assert.Equal(profile, ConnectionForm.FromProfile(profile).ToProfile().Profile);
        Assert.Equal(profile.CodeSolution, ConnectionForm.Duplicate(profile).ToProfile().Profile.CodeSolution);
        Assert.Equal(profile.CodeSolution, ConnectionForm.TemplateFrom(profile).ToProfile().Profile.CodeSolution);
    }

    [Fact]
    public void The_app_environment_is_edited_and_trimmed()
    {
        var profile = TestApp.Profile("ERP") with { AppEnvironment = "erp-test" };
        var form = ConnectionForm.FromProfile(profile);
        Assert.Equal("erp-test", form.AppEnvironment);

        form.AppEnvironment = "  erp-dev ";
        Assert.Equal("erp-dev", form.ToProfile().Profile.AppEnvironment);

        form.AppEnvironment = " ";
        Assert.Null(form.ToProfile().Profile.AppEnvironment);

        Assert.Equal("", ConnectionForm.Duplicate(profile).AppEnvironment); // a copy usually points to another database
    }

    [Fact]
    public void Access_for_agents_is_kept_when_editing_and_starts_off_in_a_duplicate()
    {
        var profile = TestApp.Profile("ERP") with { AgentAccess = FerretSharp.Core.Agent.AgentAccess.Schema, AgentUi = true };
        var withdrawn = ConnectionForm.FromProfile(profile);
        withdrawn.AgentAccess = FerretSharp.Core.Agent.AgentAccess.Off;

        Assert.Equal((FerretSharp.Core.Agent.AgentAccess.Schema, true), ConnectionForm.FromProfile(profile).ToProfile().Profile is var kept ? (kept.AgentAccess, kept.AgentUi) : default);
        Assert.Equal((FerretSharp.Core.Agent.AgentAccess.Off, false), ConnectionForm.Duplicate(profile).ToProfile().Profile is var copy ? (copy.AgentAccess, copy.AgentUi) : default); // WP-99
        Assert.False(withdrawn.ToProfile().Profile.AgentUi); // acting in the window needs a release (M3)
    }

    [Fact]
    public void A_duplicate_is_named_in_the_language_it_was_made_in()
    {
        var original = TestApp.Profile("ERP");

        Assert.Equal("ERP (Kopie)", ConnectionForm.Duplicate(original).Name);
        using (UiCulture.Use("en"))
        {
            Assert.Equal("ERP (copy)", ConnectionForm.Duplicate(original).Name);
        }
    }

    /// <summary>WP-64: the project field also takes a model file; configuration and DbContext then do not apply.</summary>
    [Fact]
    public void The_project_field_takes_a_model_file()
    {
        var form = ConnectionForm.FromProfile(TestApp.Profile("ERP"));
        form.ClrProjectFile = @" C:\Modelle\Erp.Data.ferretmodel.json ";
        form.ClrContextType = "ErpContext";

        var (profile, errors) = form.ToProfile();

        Assert.True(form.IsModelFile);
        Assert.Empty(errors);
        Assert.Equal((null, @"C:\Modelle\Erp.Data.ferretmodel.json"), (profile.ClrProject, profile.ClrModelFile));
        Assert.Equal(profile.ClrModelFile, ConnectionForm.FromProfile(profile).ClrProjectFile);

        form.ClrProjectFile = @"C:\src\Erp.Data\Erp.Data.csproj";
        Assert.Equal((false, "ErpContext", null), (form.IsModelFile, form.ToProfile().Profile.ClrProject?.ContextType, form.ToProfile().Profile.ClrModelFile));
    }
}
