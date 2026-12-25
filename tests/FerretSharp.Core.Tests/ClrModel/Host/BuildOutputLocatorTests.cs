using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>Finding the build output of a linked project in a fake project folder (no build involved).</summary>
public sealed class BuildOutputLocatorTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Project(string name, string body = "", string sdk = "Microsoft.NET.Sdk")
    {
        var directory = Directory.CreateDirectory(_folder.Combine(name));
        var file = Path.Combine(directory.FullName, name + ".csproj");
        File.WriteAllText(file, $"<Project Sdk=\"{sdk}\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>{body}</Project>");
        File.WriteAllText(Path.Combine(directory.FullName, "Context.cs"), "class C {}");
        File.SetLastWriteTimeUtc(Path.Combine(directory.FullName, "Context.cs"), DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        return file;
    }

    private static string Built(string project, string assembly, string framework = ".NETCoreApp,Version=v8.0", string configuration = "Debug", string tfm = "net8.0", bool efCore = true)
    {
        var output = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "bin", configuration, tfm));
        File.WriteAllText(Path.Combine(output.FullName, assembly + ".deps.json"), $$"""{ "runtimeTarget": { "name": "{{framework}}" }, "libraries": { {{(efCore ? "\"Microsoft.EntityFrameworkCore/8.0.0\": {}" : "")}} } }""");
        var dll = Path.Combine(output.FullName, assembly + ".dll");
        File.WriteAllText(dll, "");
        return dll;
    }

    [Fact]
    public void Finds_the_output_of_the_configuration_with_framework_and_package_folders()
    {
        var project = Project("Shop.Data");
        var dll = Built(project, "Shop.Data");
        Built(project, "Shop.Data", configuration: "Release");
        var packages = Directory.CreateDirectory(_folder.Combine("packages"));
        Directory.CreateDirectory(_folder.Combine("Shop.Data", "obj"));
        File.WriteAllText(_folder.Combine("Shop.Data", "obj", "project.assets.json"),
            // NuGet writes the folder with a trailing separator – '\' on Windows, '/' elsewhere (CI runs on Linux too).
            $$"""{ "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(packages.FullName + Path.DirectorySeparatorChar)}}: {} } }""");

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.Equal(dll, output.Assembly);
        Assert.Equal(new Version(8, 0), output.TargetFramework);
        Assert.Equal([packages.FullName + Path.DirectorySeparatorChar], output.PackageFolders);
        Assert.False(output.IsStale);
    }

    [Fact]
    public void A_project_without_ef_core_is_refused_with_a_hint()
    {
        var project = Project("Shop.Entities");
        Built(project, "Shop.Entities", efCore: false);

        Assert.Equal(ClrModelErrorKind.NoEfCore, Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(project))).Kind);
    }

    [Fact]
    public void Check_reports_a_project_that_cannot_work_but_accepts_one_that_is_not_built_yet()
    {
        var noEf = Project("Shop.Entities");
        Built(noEf, "Shop.Entities", efCore: false);
        var notBuilt = Project("Shop.Data");
        var good = Project("Shop.Good");
        Built(good, "Shop.Good");

        Assert.Contains("EF Core", BuildOutputLocator.Check(new ClrProjectLink(noEf)));
        Assert.Null(BuildOutputLocator.Check(new ClrProjectLink(notBuilt)));
        Assert.Null(BuildOutputLocator.Check(new ClrProjectLink(good)));
        Assert.NotNull(BuildOutputLocator.Check(new ClrProjectLink(_folder.Combine("gone.csproj"))));
    }

    /// <summary>
    /// Review 3.75.0, A27: a helper project below the project writes its <c>obj/…AssemblyInfo.cs</c> on every build – only
    /// <c>bin</c> and <c>obj</c> right under the project were left out, so the project always counted as stale.
    /// </summary>
    [Fact]
    public void Build_folders_of_a_project_below_do_not_make_it_stale()
    {
        var project = Project("Shop.Data");
        var dll = Built(project, "Shop.Data");
        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddMinutes(-10));
        var helperObj = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "Tools", "Helper", "obj", "Debug", "net8.0"));
        File.WriteAllText(Path.Combine(helperObj.FullName, "Helper.AssemblyInfo.cs"), "");

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.Null(output.NewerSource);
    }

    [Fact]
    public void A_source_file_newer_than_the_build_also_in_a_referenced_project_makes_it_stale()
    {
        var entities = Project("Shop.Entities");
        var project = Project("Shop.Data", """<ItemGroup><ProjectReference Include="..\Shop.Entities\Shop.Entities.csproj" /></ItemGroup>""");
        var dll = Built(project, "Shop.Data");
        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddMinutes(-10));
        var changed = Path.Combine(Path.GetDirectoryName(entities)!, "Kunde.cs");
        File.WriteAllText(changed, "class Kunde {}");
        // Files in bin and obj never count.
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "obj"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(project)!, "obj", "Generated.cs"), "");

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.True(output.IsStale);
        Assert.Equal(changed, output.NewerSource);
    }

    /// <summary>
    /// Code review of R21, 9: folders on another machine were looked up at every load, which signs in there. A local folder
    /// written like a share (<c>\\?\C:\…</c>) stands for one: it is there, so only leaving it alone keeps it out. Not the package folders:
    /// the restore of this computer wrote them, and without the one on the share no model loaded.
    /// </summary>
    [Fact]
    public void Source_folders_on_a_share_are_left_alone_package_folders_are_not()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "UNC paths are Windows paths.");
        var entities = @"\\?\" + Project("Shop.Entities");
        var packages = @"\\?\" + Directory.CreateDirectory(_folder.Combine("packages")).FullName;
        Assert.True(File.Exists(entities) && Directory.Exists(packages));
        var project = Project("Shop.Data", $"<ItemGroup><ProjectReference Include=\"{entities}\" /></ItemGroup>");
        File.SetLastWriteTimeUtc(Built(project, "Shop.Data"), DateTime.UtcNow.AddMinutes(-10));
        File.WriteAllText(_folder.Combine("Shop.Entities", "Kunde.cs"), "class Kunde {}");
        Directory.CreateDirectory(_folder.Combine("Shop.Data", "obj"));
        var local = Directory.CreateDirectory(_folder.Combine("offline")).FullName;
        File.WriteAllText(_folder.Combine("Shop.Data", "obj", "project.assets.json"),
            $$"""{ "packageFolders": { {{System.Text.Json.JsonSerializer.Serialize(packages + '\\')}}: {}, {{System.Text.Json.JsonSerializer.Serialize(local)}}: {} } }""");

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.Null(output.NewerSource);
        Assert.Equal([packages + '\\', local], output.PackageFolders);
    }

    /// <summary>A package added or a new version in the project file: the build does not have it yet, whatever the sources say.</summary>
    [Fact]
    public void A_project_file_newer_than_the_build_makes_it_stale()
    {
        var project = Project("Shop.Data");
        File.SetLastWriteTimeUtc(Built(project, "Shop.Data"), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(project)!, "Context.cs"), DateTime.UtcNow.AddHours(-3));

        Assert.Equal(project, BuildOutputLocator.Find(new ClrProjectLink(project)).NewerSource);
    }

    /// <summary>What a build that failed or another configuration left behind is newer, but not the build of the link.</summary>
    [Fact]
    public void Only_a_build_with_its_assembly_and_of_the_configuration_counts()
    {
        var project = Project("Shop.Data");
        var dll = Built(project, "Shop.Data");
        File.SetLastWriteTimeUtc(Path.ChangeExtension(dll, ".deps.json"), DateTime.UtcNow.AddHours(-1));
        File.Delete(Built(project, "Shop.Data", tfm: "net9.0")); // the deps.json alone

        Assert.Equal(dll, BuildOutputLocator.Find(new ClrProjectLink(project)).Assembly);

        // The artifacts layout has the configurations side by side in one folder.
        var api = Project("Shop.Api");
        var debug = Artifact("debug", DateTime.UtcNow.AddHours(-1));
        Artifact("release", DateTime.UtcNow);

        Assert.Equal(debug, BuildOutputLocator.Find(new ClrProjectLink(api)).Assembly);
        Assert.Equal(debug, BuildOutputLocator.FindAssembly(api, "Debug").Assembly);

        string Artifact(string configuration, DateTime writtenAt)
        {
            var output = Directory.CreateDirectory(_folder.Combine("artifacts", "bin", "Shop.Api", configuration)).FullName;
            var built = Path.Combine(output, "Shop.Api.dll");
            File.WriteAllText(built, "");
            File.WriteAllText(Path.Combine(output, "Shop.Api.deps.json"),
                """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
            File.SetLastWriteTimeUtc(built, writtenAt);
            File.SetLastWriteTimeUtc(Path.Combine(output, "Shop.Api.deps.json"), writtenAt);
            return built;
        }
    }

    [Fact]
    public void Assembly_name_and_web_sdk_come_from_the_project_file()
    {
        var project = Project("Shop.Api", """<PropertyGroup><AssemblyName>Shop</AssemblyName></PropertyGroup><ItemGroup><FrameworkReference Include="Microsoft.WindowsDesktop.App" /></ItemGroup>""", sdk: "Microsoft.NET.Sdk.Web");
        var dll = Built(project, "Shop");

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.Equal(dll, output.Assembly);
        Assert.Equal(["Microsoft.WindowsDesktop.App", "Microsoft.AspNetCore.App"], output.SharedFrameworks);
        Assert.Contains("\"Microsoft.AspNetCore.App\"", ModelHostRunner.RuntimeConfig(output));
    }

    [Fact]
    public void Missing_project_missing_build_and_old_frameworks_are_explained()
    {
        Assert.Equal(ClrModelErrorKind.ProjectNotFound,
            Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(_folder.Combine("x.csproj")))).Kind);

        var notBuilt = Project("Shop.Neu");
        var error = Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(notBuilt)));
        Assert.Equal(ClrModelErrorKind.NotBuilt, error.Kind);
        Assert.Contains("bitte das Projekt bauen", error.Message);

        var old = Project("Shop.Alt");
        Built(old, "Shop.Alt", ".NETCoreApp,Version=v5.0", tfm: "net5.0");
        Assert.Contains("ab EF Core 8", Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(old))).Message);

        var standard = Project("Shop.Std");
        Built(standard, "Shop.Std", ".NETStandard,Version=v2.0", tfm: "netstandard2.0");
        Assert.Equal(ClrModelErrorKind.UnsupportedFramework, Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(standard))).Kind);
    }

    [Fact]
    public void Build_files_are_read_without_locking_out_a_build_writing_them()
    {
        var project = Project("Shop.Data");
        var dll = Built(project, "Shop.Data");
        var obj = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "obj"));
        var assets = Path.Combine(obj.FullName, "project.assets.json");
        File.WriteAllText(assets, """{ "packageFolders": {} }""");

        // Sharing is symmetric: a read that succeeds while a writer has the file open also lets a writer open it while FerretSharp reads.
        using var deps = new FileStream(Path.ChangeExtension(dll, ".deps.json"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        using var restore = new FileStream(assets, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        var output = BuildOutputLocator.Find(new ClrProjectLink(project));

        Assert.Equal(new Version(8, 0), output.TargetFramework);

        // Code review of R21, 8: the file that says where the first build will go, too.
        File.WriteAllText(_folder.Combine("Directory.Build.props"), "<Project><PropertyGroup><UseArtifactsOutput>true</UseArtifactsOutput></PropertyGroup></Project>");
        using var props = new FileStream(_folder.Combine("Directory.Build.props"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Assert.Equal(_folder.Path, BuildOutputLocator.WatchedFolder(new ClrProjectLink(project), null));
    }

    [Fact]
    public void The_runtime_config_rolls_forward_to_a_newer_runtime()
    {
        var output = new BuildOutput("a.dll", "a.deps.json", new Version(9, 0), DateTime.UtcNow, [], [], null);

        Assert.Equal(
            """{"runtimeOptions":{"tfm":"net9.0","rollForward":"Major","frameworks":[{"name":"Microsoft.NETCore.App","version":"9.0.0"}]}}""",
            ModelHostRunner.RuntimeConfig(output));
    }

    /// <summary>Deep review 3.84.0 clr-model, MG-3: every caller knows <see cref="ClrModelException"/>, none the exceptions of XML, JSON and numbers.</summary>
    [Theory]
    [InlineData("<<<<<<< HEAD", null)]
    [InlineData("", null)]
    [InlineData(null, "[]")]
    [InlineData(null, "{ \"runtimeTarget\": \"net8.0\" }")]
    [InlineData(null, "{ \"runtimeTarget\": { \"name\": \".NETCoreApp,Version=v99999999999.0\" } }")]
    public void A_project_or_deps_json_that_cannot_be_understood_says_so(string? projectText, string? depsText)
    {
        var project = Project("Shop.Data");
        var dll = Built(project, "Shop.Data");
        if (projectText is not null)
        {
            File.WriteAllText(project, projectText);
        }

        if (depsText is not null)
        {
            File.WriteAllText(Path.ChangeExtension(dll, ".deps.json"), depsText);
        }

        var error = Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(new ClrProjectLink(project)));

        Assert.StartsWith(TextFormat.Format(ClrModelText.ProjectNotReadable, ""), error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-1: the configuration of an imported link became a path. An absolute one replaced the project's
    /// folder, <c>..</c> led out of it: another DLL ran than the one of the project shown.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_configuration_that_is_a_path_leads_to_no_build_elsewhere(bool absolute)
    {
        var project = Project("Shop.Data");
        var foreign = Directory.CreateDirectory(_folder.Combine("foreign")).FullName;
        File.WriteAllText(Path.Combine(foreign, "Shop.Data.dll"), "");
        File.WriteAllText(Path.Combine(foreign, "Shop.Data.deps.json"),
            """{ "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }, "libraries": { "Microsoft.EntityFrameworkCore/8.0.0": {} } }""");
        Directory.CreateDirectory(_folder.Combine("Shop.Data", "bin"));
        var configuration = absolute ? foreign : Path.Combine("..", "..", "foreign");
        var link = new ClrProjectLink(project, configuration);

        var error = Assert.Throws<ClrModelException>(() => BuildOutputLocator.Find(link));

        Assert.Contains(configuration, error.Message, StringComparison.Ordinal);
        Assert.False(BuildOutputLocator.FindAssembly(project, configuration).IsBuilt);
    }
}
