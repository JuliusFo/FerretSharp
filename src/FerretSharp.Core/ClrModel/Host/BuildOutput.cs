using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.ClrModel;

/// <summary>The build output the model is read from.</summary>
/// <param name="TargetFramework">Runtime version of the output, e.g. <c>8.0</c>.</param>
/// <param name="PackageFolders">NuGet package folders (where the deps.json's packages are).</param>
/// <param name="SharedFrameworks">Shared frameworks besides Microsoft.NETCore.App, e.g. Microsoft.AspNetCore.App.</param>
/// <param name="NewerSource">A source file changed after the build; null if the build is current.</param>
public sealed record BuildOutput(
    string Assembly,
    string DepsFile,
    Version TargetFramework,
    DateTime BuiltAtUtc,
    IReadOnlyList<string> PackageFolders,
    IReadOnlyList<string> SharedFrameworks,
    string? NewerSource)
{
    public bool IsStale => NewerSource is not null;
}

/// <summary>The compiled assembly of one project of a solution (WP-40).</summary>
/// <param name="Assembly">The newest <c>.dll</c> of the configuration; null if the project is not built.</param>
/// <param name="NewerSource">A source file of the project changed after the build; null if the build is current.</param>
/// <param name="References">The projects it references (<c>ProjectReference</c>), full paths; read without building.</param>
/// <param name="IsTestProject">
/// The project file says it is a test project (<c>IsTestProject</c>, a test framework package); read without building, so
/// known for a project not built. Packages added in a <c>Directory.Build.props</c> are not seen.
/// </param>
/// <param name="ReferencesUnknown">
/// Not every reference is known from the project file alone: an MSBuild property in a path (<c>$(SolutionDir)…</c>), a
/// referenced file that does not exist, or project references in a <c>Directory.Build.props/targets</c>. It may then reach
/// any project (review of the PR: such a project counted as unable to use the model).
/// </param>
public sealed record ProjectBuild(string ProjectFile, string AssemblyName, string? Assembly, DateTime? BuiltAtUtc, string? NewerSource,
    IReadOnlyList<string>? References = null, bool IsTestProject = false, bool ReferencesUnknown = false)
{
    public bool IsBuilt => Assembly is not null;

    public bool IsStale => NewerSource is not null;
}

/// <summary>
/// Finds the build output of a linked project without building it: <c>bin/&lt;Configuration&gt;/&lt;tfm&gt;</c> (or an
/// artifacts folder), the deps.json, the NuGet package folders from <c>obj/project.assets.json</c>, and whether a source
/// file is newer than the build.
/// </summary>
public static partial class BuildOutputLocator
{
    /// <summary>EF Core 8 needs .NET 8; the model host is built for it (ADR 0009).</summary>
    public static readonly Version MinimumFramework = new(8, 0);

    /// <summary>
    /// Early check for the connection dialog: a message if the linked project cannot work (missing, no EF Core, too old),
    /// null if it can – also when it is not built yet, which is no reason to refuse the link. Does not scan the sources.
    /// </summary>
    public static string? Check(ClrProjectLink link)
    {
        try
        {
            Find(link, checkSources: false);
            return null;
        }
        catch (ClrModelException ex) when (ex.Kind == ClrModelErrorKind.NotBuilt)
        {
            return null;
        }
        catch (ClrModelException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TextFormat.Format(ClrModelText.ProjectNotReadable, ex.Message);
        }
    }

    /// <exception cref="ClrModelException">No build, or one that cannot be used; also a project file or deps.json that cannot be understood.</exception>
    /// <exception cref="IOException">A file is being written right now, or the folder cannot be reached.</exception>
    /// <exception cref="UnauthorizedAccessException">A file or folder may not be read.</exception>
    public static BuildOutput Find(ClrProjectLink link, bool checkSources = true)
    {
        try
        {
            return Read(link, checkSources);
        }
        catch (Exception ex) when (ex is not (ClrModelException or IOException or UnauthorizedAccessException))
        {
            // Conflict marks in the project file, a deps.json of another shape: whatever XML, JSON or number did not fit. One
            // place, so that every caller has the reason instead of an exception it does not know (deep review 3.84.0 clr-model,
            // MG-3: the LINQ console stayed at "starting" and its tab broke).
            throw new ClrModelException(ClrModelErrorKind.HostFailed, TextFormat.Format(ClrModelText.ProjectNotReadable, ex.Message));
        }
    }

    private static BuildOutput Read(ClrProjectLink link, bool checkSources)
    {
        if (!ClrProjectLink.IsPlainConfiguration(link.Configuration))
        {
            throw new ClrModelException(ClrModelErrorKind.HostFailed, ClrProjectLink.ConfigurationProblem(link.Configuration));
        }

        if (!File.Exists(link.ProjectFile))
        {
            throw new ClrModelException(ClrModelErrorKind.ProjectNotFound, TextFormat.Format(ClrModelText.ProjectFileNotFound, link.ProjectFile));
        }

        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(link.ProjectFile))!;
        var project = ReadProject(link.ProjectFile);
        var assemblyName = project.AssemblyName ?? link.ProjectName;

        var deps = OutputDirectories(projectDirectory, link.ProjectName, link.Configuration)
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, assemblyName + ".deps.json", SearchOption.AllDirectories))
            .Where(f => File.Exists(Path.Combine(Path.GetDirectoryName(f)!, assemblyName + ".dll")))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new ClrModelException(ClrModelErrorKind.NotBuilt,
                TextFormat.Format(ClrModelText.NotBuilt, assemblyName, link.Configuration));

        var assembly = Path.Combine(Path.GetDirectoryName(deps)!, assemblyName + ".dll");
        Version framework;
        bool efCore;
        using (var stream = SharedFile.OpenRead(deps))
        using (var json = JsonDocument.Parse(stream))
        {
            framework = RuntimeTarget(json.RootElement);
            efCore = ReferencesEfCore(json.RootElement);
        }

        if (framework < MinimumFramework)
        {
            throw new ClrModelException(ClrModelErrorKind.UnsupportedFramework,
                TextFormat.Format(ClrModelText.FrameworkTooOld, assemblyName, framework));
        }

        if (!efCore)
        {
            throw new ClrModelException(ClrModelErrorKind.NoEfCore,
                TextFormat.Format(ClrModelText.NoEfCore, assemblyName));
        }

        var builtAt = File.GetLastWriteTimeUtc(assembly);
        var newer = !checkSources ? null : SourceDirectories(projectDirectory, project)
            .SelectMany(SourceFiles)
            .Select(f => (File: f, At: File.GetLastWriteTimeUtc(f)))
            .Where(f => f.At > builtAt)
            .OrderByDescending(f => f.At)
            .Select(f => f.File)
            .FirstOrDefault();

        return new BuildOutput(assembly, deps, framework, builtAt, PackageFolders(projectDirectory, Environment.GetEnvironmentVariable("NUGET_PACKAGES")), project.SharedFrameworks, newer);
    }

    private sealed record ProjectInfo(string? AssemblyName, IReadOnlyList<string> SharedFrameworks, IReadOnlyList<string> ProjectReferences, bool IsTestProject);

    private static ProjectInfo ReadProject(string projectFile)
    {
        var document = SharedFile.LoadXml(projectFile);
        var elements = document.Descendants().ToList();
        var assemblyName = elements.FirstOrDefault(e => e.Name.LocalName == "AssemblyName" && !string.IsNullOrWhiteSpace(e.Value))?.Value.Trim();

        var frameworks = elements
            .Where(e => e.Name.LocalName == "FrameworkReference")
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .ToList();
        if (((string?)document.Root?.Attribute("Sdk"))?.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) == true)
        {
            frameworks.Add("Microsoft.AspNetCore.App");
        }

        var references = elements
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .ToList();

        // An explicit IsTestProject wins (false: a helper library that brings a test package for its own use) – but only a
        // plain one: under a Condition or with an MSBuild property its value is not known here (review of the PR).
        var isTest = elements.LastOrDefault(e => e.Name.LocalName == "IsTestProject" && IsPlainFlag(e)) is { } flag
            ? flag.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)
            : elements
                .Where(e => e.Name.LocalName == "PackageReference")
                .Select(e => (string?)e.Attribute("Include"))
                .OfType<string>()
                .Any(TestFrameworks.IsTestPackage);
        return new ProjectInfo(assemblyName, frameworks.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), references, isTest);
    }

    /// <summary><c>true</c> or <c>false</c>, set without a Condition on it or its property group.</summary>
    private static bool IsPlainFlag(XElement element) =>
        element.Attribute("Condition") is null && element.Parent?.Attribute("Condition") is null
        && element.Value.Trim() is var value
        && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The project's references as full paths, and whether they may be more: a path with an MSBuild property or item
    /// (<c>$(SolutionDir)…</c>), a referenced file that does not exist, or project references in the
    /// <c>Directory.Build.props/targets</c> MSBuild imports for it.
    /// </summary>
    private static (IReadOnlyList<string> Resolved, bool Unknown) ResolveReferences(string projectDirectory, IReadOnlyList<string> references)
    {
        var resolved = new List<string>();
        var unknown = false;
        foreach (var reference in references)
        {
            var path = reference.Contains("$(", StringComparison.Ordinal) || reference.Contains("@(", StringComparison.Ordinal)
                ? null
                : Path.GetFullPath(Path.Combine(projectDirectory, reference.Replace('\\', Path.DirectorySeparatorChar)));
            if (path is not null && GitFolder.Followed(path, projectDirectory) && File.Exists(path)) // no sign-in elsewhere (MG-4)
            {
                resolved.Add(path);
            }
            else
            {
                unknown = true;
            }
        }

        return (resolved, unknown || ImportsProjectReferences(projectDirectory, "Directory.Build.props") || ImportsProjectReferences(projectDirectory, "Directory.Build.targets"));
    }

    /// <summary>The nearest file of this name in the project's folder or above (the one MSBuild imports) has a ProjectReference.</summary>
    private static bool ImportsProjectReferences(string projectDirectory, string fileName)
    {
        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            var file = Path.Combine(directory.FullName, fileName);
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                return SharedFile.LoadXml(file).Descendants().Any(e => e.Name.LocalName == "ProjectReference");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return true; // not known: it may add references
            }
        }

        return false;
    }

    /// <summary>
    /// The newest compiled assembly of any project (WP-40, the projects of the solution): unlike <see cref="Find"/> no
    /// deps.json, framework or EF Core is needed. Not built is a state here, not an error.
    /// </summary>
    /// <exception cref="IOException">The project file could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The project file could not be read.</exception>
    /// <exception cref="System.Xml.XmlException">The project file is no XML.</exception>
    public static ProjectBuild FindAssembly(string projectFile, string configuration)
    {
        var projectName = Path.GetFileNameWithoutExtension(projectFile);
        if (!File.Exists(projectFile))
        {
            return new ProjectBuild(projectFile, projectName, null, null, null);
        }

        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        var project = ReadProject(projectFile);
        var assemblyName = project.AssemblyName ?? projectName;
        var (references, referencesUnknown) = ResolveReferences(projectDirectory, project.ProjectReferences);
        var assembly = OutputDirectories(projectDirectory, projectName, configuration)
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, assemblyName + ".dll", SearchOption.AllDirectories))
            // Reference assemblies have no method bodies (older SDKs wrote them to bin/…/ref).
            .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) is not ("ref" or "refint"))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (assembly is null)
        {
            return new ProjectBuild(projectFile, assemblyName, null, null, null, references, project.IsTestProject, referencesUnknown);
        }

        var builtAt = File.GetLastWriteTimeUtc(assembly);
        var newer = SourceFiles(projectDirectory)
            .Select(f => (File: f, At: File.GetLastWriteTimeUtc(f)))
            .Where(f => f.At > builtAt)
            .OrderByDescending(f => f.At)
            .Select(f => f.File)
            .FirstOrDefault();
        return new ProjectBuild(projectFile, assemblyName, assembly, builtAt, newer, references, project.IsTestProject, referencesUnknown);
    }

    /// <summary>
    /// <c>bin/&lt;Configuration&gt;</c>, or an artifacts layout (<c>UseArtifactsOutput</c>) further up; none for a configuration
    /// that is no plain name.
    /// </summary>
    private static IEnumerable<string> OutputDirectories(string projectDirectory, string projectName, string configuration)
    {
        if (!ClrProjectLink.IsPlainConfiguration(configuration))
        {
            yield break; // MG-1: as a path it led out of bin
        }

        yield return Path.Combine(projectDirectory, "bin", configuration);
        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            var artifacts = Path.Combine(directory.FullName, "artifacts", "bin", projectName);
            if (Directory.Exists(artifacts))
            {
                foreach (var output in Directory.EnumerateDirectories(artifacts)
                             .Where(d => Path.GetFileName(d).StartsWith(configuration, StringComparison.OrdinalIgnoreCase)))
                {
                    yield return output;
                }

                yield break;
            }
        }
    }

    /// <summary>
    /// The folder to watch for the next build. With an <paramref name="output"/>: all of <c>bin/&lt;Configuration&gt;</c> – only the
    /// folder read, and a build for another target framework beside it went unnoticed (deep review 3.84.0 clr-model, MS17) –, or
    /// the output folder in another layout. Without one: the project's folder, or the one <c>artifacts</c> will be in.
    /// </summary>
    internal static string WatchedFolder(ClrProjectLink link, BuildOutput? output)
    {
        var project = Path.GetDirectoryName(Path.GetFullPath(link.ProjectFile))!;
        if (output is null)
        {
            return ArtifactsRoot(project) ?? project;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(output.DepsFile))!;
        var bin = Path.Combine(project, "bin", link.Configuration);
        var relative = Path.GetRelativePath(bin, directory);
        return Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ? directory : bin;
    }

    /// <summary>The folder of the <c>Directory.Build.props</c> above the project that says <c>UseArtifactsOutput</c>; null without one.</summary>
    private static string? ArtifactsRoot(string projectDirectory)
    {
        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            var file = Path.Combine(directory.FullName, "Directory.Build.props");
            try
            {
                if (File.Exists(file) && SharedFile.LoadXml(file).Descendants()
                        .Any(e => e.Name.LocalName == "UseArtifactsOutput" && e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)))
                {
                    return directory.FullName;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                // not known: the project's folder, as without it
            }
        }

        return null;
    }

    /// <summary>The deps.json lists <c>Microsoft.EntityFrameworkCore</c>; without it the host cannot load any EF type.</summary>
    private static bool ReferencesEfCore(JsonElement deps) =>
        deps.TryGetProperty("libraries", out var libraries)
        && libraries.EnumerateObject().Any(l => l.Name.StartsWith("Microsoft.EntityFrameworkCore/", StringComparison.OrdinalIgnoreCase));

    /// <summary><c>"runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" }</c> → 8.0.</summary>
    private static Version RuntimeTarget(JsonElement deps)
    {
        var name = deps.TryGetProperty("runtimeTarget", out var target) && target.TryGetProperty("name", out var value)
            ? value.GetString() ?? ""
            : "";
        var match = FrameworkVersion().Match(name);
        if (!name.StartsWith(".NETCoreApp", StringComparison.Ordinal) || !match.Success)
        {
            throw new ClrModelException(ClrModelErrorKind.UnsupportedFramework,
                TextFormat.Format(ClrModelText.UnknownFramework, name));
        }

        return new Version(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// From <c>obj/project.assets.json</c>, without those on a share the project is not on (<see cref="GitFolder.Followed"/>)
    /// unless the user set it; otherwise what the user set or the default folder.
    /// </summary>
    /// <param name="configured"><c>NUGET_PACKAGES</c>: the user's own setting, also on a share.</param>
    internal static IReadOnlyList<string> PackageFolders(string projectDirectory, string? configured)
    {
        var assets = Path.Combine(projectDirectory, "obj", "project.assets.json");
        if (File.Exists(assets))
        {
            try
            {
                using var stream = SharedFile.OpenRead(assets);
                using var json = JsonDocument.Parse(stream);
                if (json.RootElement.TryGetProperty("packageFolders", out var folders))
                {
                    var result = folders.EnumerateObject().Select(p => p.Name)
                        .Where(p => (GitFolder.Followed(p, projectDirectory) || IsConfigured(p)) && Directory.Exists(p)).ToList();
                    if (result.Count > 0)
                    {
                        return result;
                    }
                }
            }
            catch (JsonException)
            {
                // fall through to the defaults
            }
        }

        var fallback = !string.IsNullOrEmpty(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return Directory.Exists(fallback) ? [fallback] : [];

        // NuGet writes the folder with a separator at its end.
        bool IsConfigured(string folder) => !string.IsNullOrEmpty(configured)
            && string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(configured), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The project and the projects it references (entities often live in another project). Not one on a share the project is
    /// not on: every load signed in there (code review of R21, 9).
    /// </summary>
    private static IEnumerable<string> SourceDirectories(string projectDirectory, ProjectInfo project)
    {
        yield return projectDirectory;
        foreach (var reference in project.ProjectReferences)
        {
            var path = Path.GetFullPath(Path.Combine(projectDirectory, reference.Replace('\\', Path.DirectorySeparatorChar)));
            if (GitFolder.Followed(path, projectDirectory) && Path.GetDirectoryName(path) is { } directory && Directory.Exists(directory))
            {
                yield return directory;
            }
        }
    }

    /// <summary>
    /// The <c>.cs</c> files below the folder and its project files; <c>bin</c>, <c>obj</c>, dot folders and links skipped at
    /// every depth (review 3.75.0, A27: a helper project below wrote its <c>obj/…AssemblyInfo.cs</c> on every build, and the
    /// project always counted as stale).
    /// </summary>
    private static IEnumerable<string> SourceFiles(string directory) =>
        UserFolderPaths.SourceFiles(directory).Concat(Directory.EnumerateFiles(directory, "*.csproj"));

    [GeneratedRegex(@"Version=v(\d+)\.(\d+)")]
    private static partial Regex FrameworkVersion();
}
