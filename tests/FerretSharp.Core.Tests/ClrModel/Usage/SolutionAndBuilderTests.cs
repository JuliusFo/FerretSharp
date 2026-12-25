using FerretSharp.Core.ClrModel;
using FerretSharp.Core.IO;
using FerretSharp.Core.Tests.ClrModel.UsageSamples;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.ClrModel.Usage;

/// <summary>Finding the solution of a linked project, its projects' assemblies, and the cache by MVID.</summary>
public sealed class SolutionAndBuilderTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Project(string relative, params string[] references)
    {
        var file = _folder.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var items = string.Concat(references.Select(r => $"<ProjectReference Include=\"{r}\" />"));
        File.WriteAllText(file, $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>{items}</ItemGroup></Project>");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
        return file;
    }

    /// <summary>Puts a real assembly (this test assembly, with its PDB) where the project's build would be.</summary>
    private static string Built(string project, string assemblyName)
    {
        var output = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "bin", "Debug", "net8.0"));
        var source = typeof(Customer).Assembly.Location;
        var dll = Path.Combine(output.FullName, assemblyName + ".dll");
        File.Copy(source, dll);
        File.Copy(Path.ChangeExtension(source, ".pdb"), Path.ChangeExtension(dll, ".pdb"));
        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddHours(-1));
        return dll;
    }

    [Fact]
    public void Both_solution_formats_list_their_projects_and_the_nearest_solution_with_the_project_wins()
    {
        var data = Project("src/Shop.Data/Shop.Data.csproj");
        var web = Project("src/Shop.Web/Shop.Web.csproj");
        File.WriteAllText(_folder.Combine("Shop.sln"), """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Shop.Data", "src\Shop.Data\Shop.Data.csproj", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Shop.Web", "src\Shop.Web\Shop.Web.csproj", "{33333333-3333-3333-3333-333333333333}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Gone", "src\Gone\Gone.csproj", "{44444444-4444-4444-4444-444444444444}"
            EndProject
            """);
        File.WriteAllText(_folder.Combine("Client.slnx"), """<Solution><Folder Name="/src/"><Project Path="src/Shop.Web/Shop.Web.csproj" /></Folder></Solution>""");
        File.WriteAllText(_folder.Combine("Server.slnx"), """<Solution><Folder Name="/src/"><Project Path="src\Shop.Data\Shop.Data.csproj" /></Folder></Solution>""");

        Assert.Equal([data, web], SolutionFile.Projects(_folder.Combine("Shop.sln")));
        Assert.Equal([web], SolutionFile.Projects(_folder.Combine("Client.slnx")));
        Assert.Equal([_folder.Combine("Server.slnx"), _folder.Combine("Shop.sln")], SolutionFile.Find(data));
        Assert.Empty(SolutionFile.Find(Project("other/Other.csproj")));
    }

    [Fact]
    public void A_project_is_built_stale_or_not_built()
    {
        var built = Project("Built/Built.csproj");
        Built(built, "Built");
        var stale = Project("Stale/Stale.csproj");
        Built(stale, "Stale");
        File.WriteAllText(_folder.Combine("Stale", "Changed.cs"), "class C {}");
        var none = Project("None/None.csproj");

        Assert.True(BuildOutputLocator.FindAssembly(built, "Debug") is { IsBuilt: true, IsStale: false });
        Assert.Equal(_folder.Combine("Stale", "Changed.cs"), BuildOutputLocator.FindAssembly(stale, "Debug").NewerSource);
        Assert.False(BuildOutputLocator.FindAssembly(none, "Debug").IsBuilt);
        Assert.False(BuildOutputLocator.FindAssembly(_folder.Combine("Missing", "Missing.csproj"), "Debug").IsBuilt);
    }

    /// <summary>
    /// After a change of the target framework the folder of the old one stays: its code said "unused" of what the new build uses. A
    /// reference assembly (older SDKs wrote it below <c>bin</c>) has no code at all – nothing would be used.
    /// </summary>
    [Fact]
    public void The_newest_assembly_with_code_is_read()
    {
        var project = Project("Shop/Shop.csproj");
        var now = DateTime.UtcNow;
        string Assembly(string folder, DateTime writtenAt)
        {
            var file = Path.Combine(Directory.CreateDirectory(_folder.Combine(["Shop", "bin", "Debug", .. folder.Split('/')])).FullName, "Shop.dll");
            File.WriteAllText(file, "");
            File.SetLastWriteTimeUtc(file, writtenAt);
            return file;
        }

        Assembly("net8.0", now.AddHours(-2));
        var newest = Assembly("net10.0", now.AddHours(-1));
        Assembly("net10.0/ref", now);
        Assembly("net9.0", now.AddHours(-3));

        Assert.Equal(newest, BuildOutputLocator.FindAssembly(project, "Debug").Assembly);
    }

    [Fact]
    public async Task The_builder_reads_each_assembly_once_and_takes_it_from_the_cache_by_mvid()
    {
        var project = Project("Shop/Shop.csproj");
        Built(project, "Shop");
        Project("NotBuilt/NotBuilt.csproj");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """<Solution><Project Path="Shop/Shop.csproj" /><Project Path="NotBuilt/NotBuilt.csproj" /></Solution>""");
        var cache = _folder.Combine("cache");
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var builder = new CodeUsageBuilder(cache, time);
        var link = new ClrProjectLink(project);

        var first = await builder.BuildAsync(link, _folder.Combine("Shop.slnx"), CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal(["Shop", "NotBuilt"], first.Projects.Select(p => p.Name));
        Assert.Null(first.Projects[1].Uses);
        Assert.False(first.Projects[1].Build!.IsBuilt);
        var file = Assert.Single(Directory.GetFiles(cache));
        Assert.Equal(CodeUsageBuilder.CacheFileName("Shop", typeof(Customer).Assembly.ManifestModule.ModuleVersionId, ["Shop", "NotBuilt"]), Path.GetFileName(file));
        Assert.DoesNotContain('\n', File.ReadAllText(file)); // a cache: not indented (review 3.44.0, A11)
        var customer = first.Index.Model.Entities.Single(e => e.Name == "Customer");
        Assert.NotEmpty(first.Index.ForProperty(customer, "Email"));

        // A cached result is used as it is: mark it, build again.
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"ReadEmail\"", "\"FromCache\"", StringComparison.Ordinal));
        var second = await builder.BuildAsync(link, _folder.Combine("Shop.slnx"), CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);
        Assert.Contains(second.Index.ForProperty(customer, "Email"), u => u.Use.CallerMethod == "FromCache");

        // Classified by an older FerretSharp (AssemblyUses.CurrentFormatVersion): read again.
        var format = $"\"formatVersion\":{AssemblyUses.CurrentFormatVersion}";
        Assert.Contains(format, File.ReadAllText(file), StringComparison.Ordinal);
        File.WriteAllText(file, File.ReadAllText(file).Replace(format, $"\"formatVersion\":{AssemblyUses.CurrentFormatVersion - 1}", StringComparison.Ordinal));
        var newer = await builder.BuildAsync(link, _folder.Combine("Shop.slnx"), CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(newer.Index.ForProperty(customer, "Email"), u => u.Use.CallerMethod == "FromCache");

        // Another set of solution assemblies, or a broken file: read again.
        File.WriteAllText(file, "{ broken");
        var third = await builder.BuildAsync(link, null, CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);
        Assert.Contains(third.Index.ForProperty(customer, "Email"), u => u.Use.CallerMethod == "ReadEmail");
        Assert.Null(third.Solution);
    }

    /// <summary>
    /// Projects not built leave "unused" uncertain only if their code could use the entity types: the project defining them
    /// (here the built Shop.Entities) and every project referencing it, directly or through others – read from the project
    /// files, so it is known without a build.
    /// </summary>
    [Fact]
    public async Task Only_projects_not_built_that_reach_the_entity_types_are_missing()
    {
        var entities = Project("Shop.Entities/Shop.Entities.csproj");
        Built(entities, "Shop.Entities");
        var data = Project("Shop.Data/Shop.Data.csproj", @"..\Shop.Entities\Shop.Entities.csproj");
        Project("Shop.Web/Shop.Web.csproj", "../Shop.Data/Shop.Data.csproj");
        Project("Tools/Tools.csproj");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """
            <Solution>
              <Project Path="Shop.Entities/Shop.Entities.csproj" />
              <Project Path="Shop.Data/Shop.Data.csproj" />
              <Project Path="Shop.Web/Shop.Web.csproj" />
              <Project Path="Tools/Tools.csproj" />
            </Solution>
            """);

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), _folder.Combine("Shop.slnx"),
            CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal([_folder.Combine("Shop.Entities", "Shop.Entities.csproj")], BuildOutputLocator.FindAssembly(data, "Debug").References);
        Assert.Equal([true, true, true, false], result.Projects.Select(p => p.ReachesModel));
        Assert.Equal(["Shop.Data", "Shop.Web"], result.Missing.Select(p => p.Name));
    }

    /// <summary>
    /// A test project not built leaves "unused" as it is – tests do not count there. Known from the project file: a test
    /// framework package, or IsTestProject, which wins both ways.
    /// </summary>
    [Fact]
    public async Task Test_projects_are_known_from_the_project_file_and_never_missing()
    {
        string WithItems(string relative, string items)
        {
            var file = Project(relative, "../Shop.Data/Shop.Data.csproj");
            File.WriteAllText(file, File.ReadAllText(file).Replace("</ItemGroup>", items + "</ItemGroup>", StringComparison.Ordinal));
            return file;
        }

        var data = Project("Shop.Data/Shop.Data.csproj");
        Built(data, "Shop.Data");
        var xunit = WithItems("Shop.Tests/Shop.Tests.csproj", """<PackageReference Include="xunit.v3" />""");
        var flagged = WithItems("Shop.Specs/Shop.Specs.csproj", "</ItemGroup><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup>");
        var helper = WithItems("Shop.Testing/Shop.Testing.csproj",
            """<PackageReference Include="NUnit" /></ItemGroup><PropertyGroup><IsTestProject>false</IsTestProject></PropertyGroup><ItemGroup>""");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """
            <Solution>
              <Project Path="Shop.Data/Shop.Data.csproj" />
              <Project Path="Shop.Tests/Shop.Tests.csproj" />
              <Project Path="Shop.Specs/Shop.Specs.csproj" />
              <Project Path="Shop.Testing/Shop.Testing.csproj" />
            </Solution>
            """);

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), _folder.Combine("Shop.slnx"),
            CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal([false, true, true, false], new[] { data, xunit, flagged, helper }.Select(p => BuildOutputLocator.FindAssembly(p, "Debug").IsTestProject));
        Assert.Equal(["Shop.Testing"], result.Missing.Select(p => p.Name));
    }

    /// <summary>
    /// Review of the PR: a reference read wrong made a project unable to reach the model, and the warning disappeared. What
    /// is not known now counts as reaching – an MSBuild property in the path, a file that does not exist, references in the
    /// Directory.Build.props MSBuild imports, and a project outside the solution (its references are not read).
    /// </summary>
    [Fact]
    public async Task References_that_are_not_known_from_the_project_file_count_as_reaching_the_model()
    {
        var entities = Project("Shop.Entities/Shop.Entities.csproj");
        Built(entities, "Shop.Entities");
        var property = Project("Web/Web.csproj", @"$(SolutionDir)Shop.Entities\Shop.Entities.csproj");
        var missingFile = Project("Api/Api.csproj", "../Gone/Gone.csproj");
        var imported = Project("Imported/Sub/Imported.csproj");
        File.WriteAllText(_folder.Combine("Imported", "Directory.Build.props"),
            """<Project><ItemGroup><ProjectReference Include="$(MSBuildThisFileDirectory)..\Shop.Entities\Shop.Entities.csproj" /></ItemGroup></Project>""");
        Project("Outside/Outside.csproj", "../Shop.Entities/Shop.Entities.csproj");
        var viaOutside = Project("Jobs/Jobs.csproj", "../Outside/Outside.csproj");
        var plain = Project("Tools/Tools.csproj", "../Shop.Entities/Shop.Entities.csproj");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """
            <Solution>
              <Project Path="Shop.Entities/Shop.Entities.csproj" />
              <Project Path="Web/Web.csproj" />
              <Project Path="Api/Api.csproj" />
              <Project Path="Imported/Sub/Imported.csproj" />
              <Project Path="Jobs/Jobs.csproj" />
              <Project Path="Tools/Tools.csproj" />
            </Solution>
            """);

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(entities), _folder.Combine("Shop.slnx"),
            CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal([true, true, true, false, false],
            new[] { property, missingFile, imported, viaOutside, plain }.Select(p => BuildOutputLocator.FindAssembly(p, "Debug").ReferencesUnknown));
        Assert.Equal(["Web", "Api", "Imported", "Jobs", "Tools"], result.Missing.Select(p => p.Name));
    }

    /// <summary>Review of the PR: an IsTestProject under a Condition (or with a property) is not known – the packages decide.</summary>
    [Fact]
    public void A_conditional_or_computed_IsTestProject_leaves_it_to_the_packages()
    {
        var conditional = Project("A/A.csproj");
        File.WriteAllText(conditional, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup Condition="'$(CI)' == 'true'"><IsTestProject>false</IsTestProject></PropertyGroup>
              <ItemGroup><PackageReference Include="xunit.v3" /></ItemGroup>
            </Project>
            """);
        var computed = Project("B/B.csproj");
        File.WriteAllText(computed, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><IsTestProject>$(IsUnitTest)</IsTestProject></PropertyGroup>
              <ItemGroup><PackageReference Include="MSTest" /></ItemGroup>
            </Project>
            """);

        Assert.True(BuildOutputLocator.FindAssembly(conditional, "Debug").IsTestProject);
        Assert.True(BuildOutputLocator.FindAssembly(computed, "Debug").IsTestProject);
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MD4: without a solution only the linked project is read. Entities in another project were
    /// all "unused" then, with no hint that nothing using them had been looked at.
    /// </summary>
    [Fact]
    public async Task Entities_of_a_project_that_was_not_read_are_never_unused()
    {
        var data = Project("Shop.Data/Shop.Data.csproj");
        var dll = Built(data, "Shop.Data");
        File.Copy(typeof(CodeUsageBuilder).Assembly.Location, dll, overwrite: true); // an assembly without the entities
        File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddHours(-1));

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), null, CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.NotNull(Assert.Single(result.Projects).Uses);
        Assert.Empty(result.Index.Unused());
    }

    [Fact]
    public async Task Without_a_project_defining_an_entity_type_every_project_not_built_is_missing()
    {
        var data = Project("Shop.Data/Shop.Data.csproj");
        Project("Tools/Tools.csproj");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """<Solution><Project Path="Shop.Data/Shop.Data.csproj" /><Project Path="Tools/Tools.csproj" /></Solution>""");

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), _folder.Combine("Shop.slnx"),
            CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal(["Shop.Data", "Tools"], result.Missing.Select(p => p.Name));
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-4: a project on a foreign share was looked up there, which signs in on that machine
    /// (every solution above the linked project is looked into). It is left alone, and its uses count as missing.
    /// </summary>
    [Fact]
    public async Task A_project_on_another_machine_is_not_looked_up_but_missing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "UNC paths are Windows paths.");
        var data = Project("Shop.Data/Shop.Data.csproj");
        Built(data, "Shop.Data");
        var solution = _folder.Combine("Shop.slnx");
        File.WriteAllText(solution, """<Solution><Project Path="Shop.Data/Shop.Data.csproj" /><Project Path="\\fremd.invalid\share\Web\Web.csproj" /></Solution>""");

        Assert.Equal([data], SolutionFile.Projects(solution));
        Assert.Equal([@"\\fremd.invalid\share\Web\Web.csproj"], SolutionFile.ProjectsElsewhere(solution));
        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), solution, CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);
        Assert.Equal(["Web"], result.Missing.Select(p => p.Name));
    }

    /// <summary>
    /// Deep review 3.84.0 clr-model, MG-3: an assembly name no file can have – here a path, which <c>EnumerateFiles</c> refuses
    /// as a pattern – cost the index of the whole solution, not just that project.
    /// </summary>
    [Fact]
    public async Task A_project_with_an_impossible_assembly_name_costs_only_itself()
    {
        var data = Project("Shop.Data/Shop.Data.csproj");
        Built(data, "Shop.Data");
        var odd = Project("Odd/Odd.csproj");
        Directory.CreateDirectory(_folder.Combine("Odd", "bin", "Debug"));
        File.WriteAllText(odd, $"<Project><PropertyGroup><AssemblyName>{_folder.Combine("elsewhere", "Odd")}</AssemblyName></PropertyGroup></Project>");
        File.WriteAllText(_folder.Combine("Shop.slnx"), """<Solution><Project Path="Shop.Data/Shop.Data.csproj" /><Project Path="Odd/Odd.csproj" /></Solution>""");

        var result = await new CodeUsageBuilder(_folder.Combine("cache")).BuildAsync(new ClrProjectLink(data), _folder.Combine("Shop.slnx"),
            CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.NotNull(result.Projects[0].Uses);
        Assert.NotNull(result.Projects[1].Error);
        Assert.Equal(["Odd"], result.Missing.Select(p => p.Name)); // not read: "unused" stays uncertain
    }

    [Fact]
    public async Task Cache_files_unused_for_thirty_days_are_removed()
    {
        var cache = Directory.CreateDirectory(_folder.Combine("cache")).FullName;
        var old = Path.Combine(cache, "old.json");
        var recent = Path.Combine(cache, "recent.json");
        File.WriteAllText(old, "{}");
        File.WriteAllText(recent, "{}");
        var now = DateTimeOffset.UtcNow;
        File.SetLastWriteTimeUtc(old, now.AddDays(-31).UtcDateTime);
        File.SetLastWriteTimeUtc(recent, now.AddDays(-29).UtcDateTime);

        await new CodeUsageBuilder(cache, new FakeTimeProvider(now)).BuildAsync(new ClrProjectLink(Project("P/P.csproj")), null, CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    /// <summary>
    /// Review 3.44.0, A11: every build of a changed project left a new file for 30 days. Of one assembly the most recently
    /// used few stay; files of other assemblies (and of another form) are not counted against them.
    /// </summary>
    [Fact]
    public async Task Of_one_assembly_only_the_most_recently_used_builds_stay()
    {
        var cache = Directory.CreateDirectory(_folder.Combine("cache")).FullName;
        var now = DateTimeOffset.UtcNow;
        var builds = Enumerable.Range(0, CodeUsageBuilder.BuildsKeptPerAssembly + 2)
            .Select(i => (File: Path.Combine(cache, CodeUsageBuilder.CacheFileName("Shop.Data", Guid.NewGuid(), ["Shop.Data"])), Used: now.AddHours(-i)))
            .ToList();
        var other = Path.Combine(cache, CodeUsageBuilder.CacheFileName("Shop.Web", Guid.NewGuid(), ["Shop.Web"]));
        foreach (var (file, used) in builds.Append((other, now.AddDays(-1))))
        {
            File.WriteAllText(file, "{}");
            File.SetLastWriteTimeUtc(file, used.UtcDateTime);
        }

        await new CodeUsageBuilder(cache, new FakeTimeProvider(now)).BuildAsync(new ClrProjectLink(Project("P/P.csproj")), null, CodeUsageIndexTests.Model(), TestContext.Current.CancellationToken);

        Assert.Equal(builds.Take(CodeUsageBuilder.BuildsKeptPerAssembly).Select(b => b.File).Append(other).Order(), Directory.GetFiles(cache).Order());
    }

    /// <summary>Review 3.44.0, A27: a result holds only the uses of the solution's types – another solution, another file.</summary>
    [Fact]
    public void The_cache_file_names_the_set_of_solution_assemblies()
    {
        var mvid = Guid.NewGuid();

        Assert.Equal(CodeUsageBuilder.CacheFileName("Shop", mvid, ["Shop", "Shop.Data"]), CodeUsageBuilder.CacheFileName("Shop", mvid, ["shop.data", "SHOP"]));
        Assert.NotEqual(CodeUsageBuilder.CacheFileName("Shop", mvid, ["Shop"]), CodeUsageBuilder.CacheFileName("Shop", mvid, ["Shop", "Shop.Data"]));
    }

    /// <summary>
    /// Review of <c>fix-suggested-file-names</c>: the assembly name from the project file went into the cache file's name
    /// as it was – with <c>../</c> outside the cache folder. A usual name stays as it is, so existing cache files stay valid.
    /// </summary>
    [Theory]
    [InlineData("MyApp.Data", "MyApp.Data")]
    [InlineData("../../x", ".._.._x")]
    [InlineData(@"..\..\x", ".._.._x")]
    [InlineData("..", "_")]
    [InlineData("NUL", "_NUL")]
    [InlineData("C:x", "C_x")]
    public void The_assembly_name_becomes_one_file_name_in_the_cache_folder(string assemblyName, string expected)
    {
        var mvid = Guid.NewGuid();
        var cache = _folder.Combine("cache");

        var file = CodeUsageBuilder.CacheFileName(assemblyName, mvid, ["Shop"]);

        Assert.StartsWith($"{expected}.{mvid:N}.", file);
        Assert.Equal(cache, Path.GetDirectoryName(Path.GetFullPath(Path.Combine(cache, file))));
    }

    /// <summary>The name is cut before build and set are appended, so the whole name stays within what NTFS allows.</summary>
    [Fact]
    public void A_long_assembly_name_is_cut_to_leave_room_for_build_and_set()
    {
        var mvid = Guid.NewGuid();

        var file = CodeUsageBuilder.CacheFileName("Shop." + new string('x', 300), mvid, ["Shop"]);

        Assert.Equal(SuggestedFileName.MaxLength, file.Length);
        Assert.StartsWith("Shop.xxx", file);
        Assert.Contains($".{mvid:N}.", file);
    }
}
