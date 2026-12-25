using FerretSharp.Core.Resources;

namespace FerretSharp.Core.ClrModel;

/// <summary>The .NET project linked to a connection (WP-11): the project with the DbContext.</summary>
/// <param name="ProjectFile">Full path of the <c>.csproj</c>.</param>
/// <param name="Configuration">Build configuration whose output is read; a plain name (<see cref="IsPlainConfiguration"/>).</param>
/// <param name="ContextType">DbContext type (full or short name) if the project has several; null = its only one.</param>
public sealed record ClrProjectLink(string ProjectFile, string Configuration = "Debug", string? ContextType = null)
{
    public string ProjectName => Path.GetFileNameWithoutExtension(ProjectFile);

    /// <summary>
    /// Whether <paramref name="configuration"/> is a name as projects have them: letters, digits, spaces and <c>_ - . + ( )</c>,
    /// a letter or digit first. It becomes a folder below <c>bin</c>, whose DLL runs, and an argument of <c>dotnet build</c> – and
    /// may come from an imported file (deep review 3.84.0 clr-model, MG-1): an absolute path or <c>..</c> led to a DLL elsewhere,
    /// a <c>;</c> to further MSBuild properties.
    /// </summary>
    public static bool IsPlainConfiguration(string? configuration) =>
        configuration is { Length: > 0 and <= 100 }
        && char.IsLetterOrDigit(configuration[0])
        && configuration[^1] is not (' ' or '.')
        && configuration.All(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' or '+' or '(' or ')')
        && VisibleText.IsClean(configuration); // some fillers nobody sees are letters

    /// <summary>Why the configuration is refused, for the dialog, the import and a load.</summary>
    internal static string ConfigurationProblem(string? configuration) =>
        TextFormat.Format(ClrModelText.ConfigurationInvalid, VisibleText.Clean(configuration));
}
