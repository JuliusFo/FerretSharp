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
        Assert.Equal(here with { ReadOnly = there.ReadOnly }, edit.Onto(here with { ReadOnly = Opened.ReadOnly }, there)); // both: the edit wins where it changed something
    }

    [Fact]
    public void What_the_form_tidied_up_is_saved_as_long_as_nobody_else_changed_it()
    {
        var saved = Opened with { Group = " ERP ", DefaultSchema = "" };
        var shown = saved with { Group = "ERP", DefaultSchema = null };
        var edit = new ConnectionEdit(saved, shown);

        Assert.Equal(shown, edit.Onto(shown, saved));
        Assert.Equal("Kasse", edit.Onto(shown, saved with { Group = "Kasse" }).Group);
    }

    [Fact]
    public void A_project_and_a_model_file_never_come_together()
    {
        var project = new ClrProjectLink("Shop.csproj");
        var edit = new ConnectionEdit(Opened, Opened);

        var result = edit.Onto(Opened with { ClrProject = project }, Opened with { ClrModelFile = "shop.json" });

        Assert.Equal((project, null), (result.ClrProject, result.ClrModelFile));
        Assert.Equal((null, "shop.json"), edit.Onto(Opened, Opened with { ClrModelFile = "shop.json" }) is var kept ? (kept.ClrProject, kept.ClrModelFile) : default);
    }
}
