using FerretSharp.Core.Agent;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

/// <summary>Saving an edit beside what others changed since it began: another window's read-only or agent setting was put back.</summary>
public sealed class ConnectionEditTests
{
    private static readonly ConnectionProfile Opened = TestProfiles.HostPort("ERP");

    /// <summary>Another value in every field.</summary>
    private static ConnectionProfile Other(string tag, ConnectionKind kind, AgentAccess access) => new(
        Guid.NewGuid(), tag, kind, new TnsAliasAddress(tag, null), tag, tag, ReadOnly: !Opened.ReadOnly, tag, new ClrProjectLink($"{tag}.csproj"), tag, tag, tag, tag,
        $"{tag}.json", access, tag, AgentUi: true, Guid.NewGuid());

    [Fact]
    public void Every_field_keeps_the_change_of_the_one_who_made_it()
    {
        var there = Other("there", ConnectionKind.Prod, AgentAccess.Schema);
        var here = Other("here", ConnectionKind.Dev, AgentAccess.Data);
        var edit = new ConnectionEdit(Opened, Opened);

        Assert.All(typeof(ConnectionProfile).GetProperties().Where(p => p.SetMethod is { IsPublic: true }),
            p => Assert.NotEqual(p.GetValue(Opened), p.GetValue(there))); // a new field needs a value in Other
        Assert.Equal(there, edit.Onto(Opened, there));
        Assert.Equal(here, edit.Onto(here, Opened));
        Assert.Equal(there with { Name = "here" }, edit.Onto(Opened with { Name = "here" }, there));
        Assert.Equal(here with { ScriptFolder = "there" }, edit.Onto(here with { ScriptFolder = Opened.ScriptFolder }, Opened with { ScriptFolder = "there" }));
        Assert.Equal("here", edit.Onto(Opened with { Name = "here" }, there with { Name = "there" })!.Name); // both: the user of the edit
    }

    /// <summary>
    /// Review of this branch: each side was protected in itself, both taken field by field were not – test and writable, data
    /// without the hidden column, production and writable, a production database released for data.
    /// </summary>
    [Fact]
    public void Two_changes_of_the_protection_are_never_mixed()
    {
        Assert.All(
            new (ConnectionProfile Opened, ConnectionProfile Here, ConnectionProfile There)[]
            {
                Case(Opened with { Kind = ConnectionKind.Prod, ReadOnly = true }, p => p with { Kind = ConnectionKind.Test }, p => p with { ReadOnly = false }),
                Case(Opened with { AgentAccess = AgentAccess.Schema, AgentHiddenColumns = "SALARY" }, p => p with { AgentAccess = AgentAccess.Data }, p => p with { AgentHiddenColumns = null }),
                Case(Opened with { ReadOnly = true }, p => p with { ReadOnly = false }, p => p with { Kind = ConnectionKind.Prod }),
                Case(Opened, p => p with { AgentAccess = AgentAccess.Data }, p => p with { Kind = ConnectionKind.Prod, Address = new TnsAliasAddress("PROD", null) }),
                Case(Opened with { AgentAccess = AgentAccess.Data }, p => p with { AgentHiddenColumns = "IBAN" }, p => p with { AgentHiddenColumns = "SALARY" }),
                Case(Opened with { AgentAccess = AgentAccess.Data }, p => p with { AgentAccess = AgentAccess.Schema }, p => p with { AgentAccess = AgentAccess.Off }),
                Case(Opened with { AgentAccess = AgentAccess.Data }, p => p with { AgentAccess = AgentAccess.Off }, p => p with { AgentUi = true }),
            },
            c =>
            {
                var edit = new ConnectionEdit(c.Opened, c.Opened);
                Assert.Null(edit.Onto(c.Here, c.There));
                Assert.Equal(c.There with { Name = "neu" }, edit.Renewed(c.Here with { Name = "neu" }, c.There)); // what the dialog shows then
                Assert.Equal(c.Here, edit.Onto(c.Here, c.Here)); // both did the same
            });

        static (ConnectionProfile, ConnectionProfile, ConnectionProfile) Case(ConnectionProfile opened, Func<ConnectionProfile, ConnectionProfile> here, Func<ConnectionProfile, ConnectionProfile> there) =>
            (opened, here(opened), there(opened));
    }

    /// <summary>
    /// The list of environments took "production" away, or set it, while the edit made the connection writable: its own fields are
    /// as they were, and the result was protected by neither (review of the last fixes, C2).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_production_flag_of_the_environment_counts_as_a_change_of_the_protection(bool production)
    {
        var staging = new ConnectionEnvironment(ConnectionKind.FromId("env-staging"), "Staging", IsProduction: production);
        ConnectionEnvironments With(ConnectionEnvironment environment) => ConnectionEnvironments.From([.. ConnectionEnvironments.Default.All, environment]);
        var opened = (Opened with { Kind = staging.Kind, ReadOnly = true }).In(With(staging));
        var there = opened.In(With(staging with { IsProduction = !production }));
        var edit = new ConnectionEdit(opened, opened);

        Assert.Null(edit.Onto(opened with { ReadOnly = false }, there));
        Assert.Equal("neu", edit.Onto(opened with { Name = "neu" }, there)!.Name);
        Assert.False(edit.In(With(staging with { IsProduction = !production })).Onto(there with { ReadOnly = false }, there)!.ReadOnly); // the user was told
    }

    /// <summary>Typed for the user of this edit, it would have replaced the password of another one.</summary>
    [Fact]
    public void A_password_never_goes_to_another_login()
    {
        var edit = new ConnectionEdit(Opened, Opened);

        Assert.Null(edit.Onto(Opened, Opened with { User = "APP_B" }, newPassword: true));
        Assert.NotNull(edit.Onto(Opened, Opened with { ReadOnly = !Opened.ReadOnly }, newPassword: true));
        Assert.NotNull(edit.Onto(Opened, Opened with { User = "APP_B" }));
    }

    [Fact]
    public void What_the_form_tidied_up_is_saved_as_long_as_nobody_else_changed_it()
    {
        var saved = Opened with { Group = " ERP ", DefaultSchema = "" };
        var shown = saved with { Group = "ERP", DefaultSchema = null };
        var edit = new ConnectionEdit(saved, shown);

        Assert.Equal(shown, edit.Onto(shown, saved));
        Assert.Equal("Kasse", edit.Onto(shown, saved with { Group = "Kasse" })!.Group);
        Assert.True(edit.Onto(shown, saved with { ReadOnly = !saved.ReadOnly })!.ReadOnly != saved.ReadOnly); // tidying up is no change of the user
    }

    [Fact]
    public void A_project_and_a_model_file_never_come_together()
    {
        var project = new ClrProjectLink("Shop.csproj");
        var edit = new ConnectionEdit(Opened, Opened);
        var file = Opened with { ClrModelFile = "shop.json" };

        Assert.Equal(Opened with { ClrProject = project }, edit.Onto(Opened with { ClrProject = project }, file));
        Assert.Equal(file, edit.Onto(Opened, file));
    }
}
