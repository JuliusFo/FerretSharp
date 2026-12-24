using FerretSharp.Core.AppTrace;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>
/// Opens a use in the editor (WP-40, ADR 0030): the file in the group's work clone (or the linked clone), the Visual
/// Studio instance by the solution at the same place, and a notice if that did not work out as planned.
/// </summary>
public sealed class CodeUsageOpener(ICodeEditorLauncher launcher, WorkClones workClones, AppSettingsService settings)
{
    /// <summary>The source file of the use as it would open now; null if no file exists.</summary>
    public SourceLocation? Locate(CodeUse use, ClrProjectLink link, string? group, CancellationToken cancellationToken) =>
        use.Document is null ? null : WorkCloneMapping.Resolve(use.Document, link.ProjectFile, workClones.ActiveFor(group), use.CallerType, cancellationToken);

    /// <returns>A notice for the user (opened elsewhere, failed, no file); null if it opened as planned.</returns>
    public async Task<string?> OpenAsync(CodeUse use, ClrProjectLink link, string? solution, string? group, CancellationToken cancellationToken)
    {
        if (use.Document is null)
        {
            return ModelViewText.Usage_NoSourceFile;
        }

        // The mapping of the solution reads the file system too (Git root, files): with the location off the render thread
        // (review 3.44.0, A24).
        var (location, vsSolution) = await Task.Run(() =>
        {
            var found = Locate(use, link, group, cancellationToken);
            var workClone = workClones.ActiveFor(group);
            return (found, found is null || solution is null ? null : WorkCloneMapping.MapSolution(solution, link.ProjectFile, found.InWorkClone ? workClone : null));
        }, cancellationToken);
        if (location is null)
        {
            return TextFormat.Format(ModelViewText.Usage_FileMissing, use.Document);
        }

        var result = await launcher.OpenAsync(settings.Current.CodeEditor, location.Path, location.ByType ? null : use.Line, vsSolution, cancellationToken);
        return Notice(result) ?? (location.ByType ? ModelViewText.Usage_OpenedByType : null);
    }

    /// <summary>
    /// Opens a place in a running app's code (WP-45): the file its PDB names – the clone the app was built from, which need
    /// not be the linked one. Only if that is not on this computer (a deterministic build, moved since) through the project
    /// linked to the app's connection.
    /// </summary>
    /// <returns>A notice for the user; null if it opened as planned.</returns>
    public async Task<string?> OpenBuiltAsync(CodeFrame frame, ConnectionProfile? profile, CancellationToken cancellationToken)
    {
        if (frame.Document is not { } document)
        {
            return ModelViewText.Usage_NoSourceFile;
        }

        // Never a share: File.Exists would sign in there (review 3.54.0, A9).
        var here = Path.IsPathFullyQualified(document) && !GitFolder.IsShare(document)
            && await Task.Run(() => File.Exists(document), cancellationToken);
        if (here)
        {
            return Notice(await launcher.OpenAsync(settings.Current.CodeEditor, document, frame.Line, null, cancellationToken));
        }

        return profile?.ClrProject is { } link
            ? await OpenAsync(new CodeUse(frame.Type, "", CodeUseKind.Query, frame.Type, frame.Method, document, frame.Line), link, profile.CodeSolution, profile.Group, cancellationToken)
            : TextFormat.Format(ModelViewText.Usage_FileMissing, document);
    }

    private static string? Notice(CodeOpenResult result) => result.Outcome switch
    {
        CodeOpenOutcome.Failed => result.Message ?? ModelViewText.Usage_OpenFailed,
        CodeOpenOutcome.OpenedElsewhere => ModelViewText.Usage_OpenedElsewhere,
        _ => null,
    };
}
