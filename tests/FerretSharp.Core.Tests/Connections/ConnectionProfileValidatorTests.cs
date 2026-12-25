using FerretSharp.Core.Connections;

namespace FerretSharp.Core.Tests.Connections;

public class ConnectionProfileValidatorTests
{
    [Fact]
    public void Valid_profiles_have_no_errors()
    {
        Assert.Empty(ConnectionProfileValidator.Validate(TestProfiles.HostPort()));
        Assert.Empty(ConnectionProfileValidator.Validate(TestProfiles.HostPort(service: null, sid: "ORCL")));
        Assert.Empty(ConnectionProfileValidator.Validate(TestProfiles.Tns(tnsAdmin: null)));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\u202E\u200B")] // a row of the import without a visible name (code review R14, 9)
    public void Reports_missing_name_user_and_host(string name)
    {
        var profile = TestProfiles.HostPort() with { Name = name, User = "", Address = new HostPortAddress("", 1521, "SVC", null) };

        var errors = ConnectionProfileValidator.Validate(profile);

        Assert.Contains(ConnectionField.Name, errors.Keys);
        Assert.Contains(ConnectionField.User, errors.Keys);
        Assert.Contains(ConnectionField.Host, errors.Keys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void Rejects_out_of_range_port(int port)
    {
        var profile = TestProfiles.HostPort() with { Address = new HostPortAddress("db", port, "SVC", null) };

        Assert.Contains(ConnectionField.Port, ConnectionProfileValidator.Validate(profile).Keys);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("SVC", "SID")]
    public void Requires_exactly_one_of_service_and_sid(string? service, string? sid)
    {
        var profile = TestProfiles.HostPort() with { Address = new HostPortAddress("db", 1521, service, sid) };

        Assert.Contains(ConnectionField.ServiceOrSid, ConnectionProfileValidator.Validate(profile).Keys);
    }

    [Fact]
    public void Requires_tns_alias()
    {
        Assert.Contains(ConnectionField.Alias, ConnectionProfileValidator.Validate(TestProfiles.Tns(alias: "")).Keys);
    }

    [Fact]
    public void Effective_schema_falls_back_to_upper_cased_user()
    {
        Assert.Equal("APP_USER", TestProfiles.HostPort().EffectiveSchema);
        Assert.Equal("ERP", TestProfiles.Tns().EffectiveSchema);
    }

    /// <summary>One field in the dialog for project and model file (WP-64): a .csproj or a .json, never both.</summary>
    [Fact]
    public void The_C_sharp_model_is_a_csproj_or_a_model_file_but_not_both()
    {
        var project = new FerretSharp.Core.ClrModel.ClrProjectLink(@"C:\src\Shop.Data\Shop.Data.csproj");
        static bool Invalid(ConnectionProfile p) => ConnectionProfileValidator.Validate(p).ContainsKey(ConnectionField.ClrProject);

        Assert.False(Invalid(TestProfiles.HostPort() with { ClrProject = project }));
        Assert.False(Invalid(TestProfiles.HostPort() with { ClrModelFile = @"C:\Modelle\Shop.Data.ferretmodel.json" }));
        Assert.True(Invalid(TestProfiles.HostPort() with { ClrProject = project with { ProjectFile = @"C:\src\Shop.sln" } }));
        Assert.True(Invalid(TestProfiles.HostPort() with { ClrModelFile = @"C:\Modelle\Shop.Data.dll" }));
        Assert.True(Invalid(TestProfiles.HostPort() with { ClrProject = project, ClrModelFile = @"C:\Modelle\Shop.Data.ferretmodel.json" }));
    }

    /// <summary>WP-99 M2: a pattern the agent tools could not read would hide nothing – the dialog names it.</summary>
    [Fact]
    public void Columns_hidden_from_agents_must_be_patterns()
    {
        var errors = ConnectionProfileValidator.Validate(TestProfiles.HostPort() with { AgentHiddenColumns = "*.EMAIL\nA.B.C.D" });

        Assert.Contains("A.B.C.D", errors[ConnectionField.AgentHiddenColumns], StringComparison.Ordinal);
        Assert.Empty(ConnectionProfileValidator.Validate(TestProfiles.HostPort() with { AgentHiddenColumns = "*.EMAIL" }));
    }

    /// <summary>Deep review 3.84.0 clr-model, MG-1: it becomes a folder name below <c>bin</c> and an argument of <c>dotnet build</c>.</summary>
    [Theory]
    [InlineData("Debug", true)]
    [InlineData("Release EF 8.0_test-x64 (neu)", true)]
    [InlineData(@"\\host\share\Debug", false)]
    [InlineData("../../foreign", false)]
    [InlineData("C:foreign", false)]
    [InlineData("..", false)]
    [InlineData("Debug;CustomAfterMicrosoftCommonTargets=x", false)]
    [InlineData("Debug;Release", false)]
    [InlineData("Debug,A=1", false)]
    [InlineData("@args.rsp", false)]
    [InlineData("-o", false)]
    [InlineData("Debug ", false)]
    [InlineData("Debug\u202E", false)]
    [InlineData("Debug\u3164", false)]
    [InlineData("", false)]
    [InlineData(null, false)] // "configuration": null in a file
    public void The_build_configuration_of_the_project_is_a_plain_name(string? configuration, bool valid)
    {
        var profile = TestProfiles.HostPort() with { ClrProject = new Core.ClrModel.ClrProjectLink("Shop.Data.csproj", configuration!) };

        Assert.Equal(valid, !ConnectionProfileValidator.Validate(profile).ContainsKey(ConnectionField.ClrProject));
    }
}
