using System.Security.Cryptography;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.ClrModel;

/// <summary>What happened to one file of a plan.</summary>
public enum FileWriteOutcome
{
    Written,
    Created,

    /// <summary>Not written: the file changed since the analysis (decision of the user), or a new file exists now.</summary>
    Changed,

    /// <summary>Not written because another file of the plan could not be – a plan is written whole or not at all.</summary>
    Skipped,

    Failed,

    /// <summary>Written, then another file of the plan failed, and this one could not be put back: it is left changed.</summary>
    NotRestored,
}

/// <param name="Message">Why it was not written; null if it was.</param>
public sealed record FileWriteResult(string Relative, FileWriteOutcome Outcome, string? Message = null)
{
    public bool Succeeded => Outcome is FileWriteOutcome.Written or FileWriteOutcome.Created;
}

/// <summary>
/// Writes a plan into the work clone (WP-41, ADR 0050). Every file is checked before any is written: strictly below the
/// work clone, no link on the way (a junction or symbolic link could lead out of it), a changed file still with the bytes
/// it was analysed with, a new file not there yet. Only then are the files written, each into a temporary file beside it
/// first and moved over (<see cref="AtomicFile.WriteInUserFolderAsync{T}"/>; a new file without replacing one that came
/// up meanwhile). If one fails all the same, those written before it are put back. Nothing is built and nothing committed.
/// </summary>
public static class CodeChangeWriter
{
    public static async Task<IReadOnlyList<FileWriteResult>> WriteAsync(CodeChangePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.CanWrite)
        {
            throw new InvalidOperationException("A plan with problems or without files is not written.");
        }

        var refused = plan.Files.Select(f => (File: f, Reason: Refusal(plan.Root, f))).Where(f => f.Reason is not null).ToList();
        if (refused.Count > 0)
        {
            return [.. plan.Files.Select(f => refused.FirstOrDefault(r => r.File == f) is { File: not null } r
                ? new FileWriteResult(f.Relative, r.Reason!.Value.Outcome, r.Reason.Value.Message)
                : new FileWriteResult(f.Relative, FileWriteOutcome.Skipped, CodeEditText.Write_Skipped))];
        }

        var written = new List<(FileChange File, byte[]? Before, byte[] Hash)>();
        foreach (var file in plan.Files)
        {
            // Cancelling counts until the first file is written, then the plan is written whole: closing the view stopped it
            // between two files – a property without its configuration (review 3.70.0, A8).
            var token = written.Count == 0 ? cancellationToken : CancellationToken.None;
            token.ThrowIfCancellationRequested();
            FileWriteResult? failed = null;
            try
            {
                var bytes = file.Format.Encode(file.NewText);
                var before = file.IsNew ? null : await File.ReadAllBytesAsync(file.Path, token);
                if (before is not null && !SHA256.HashData(before).AsSpan().SequenceEqual(file.Original!.Hash))
                {
                    failed = new FileWriteResult(file.Relative, FileWriteOutcome.Changed, CodeEditText.Write_ChangedMeanwhile); // since the check of all
                }
                else
                {
                    await PutAsync(file.Path, bytes, file.IsNew, token);
                    written.Add((file, before, SHA256.HashData(bytes)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed = new FileWriteResult(file.Relative, FileWriteOutcome.Failed, ex.Message);
            }

            if (failed is not null)
            {
                var left = await PutBackAsync(written);
                return [.. plan.Files.Select(f => f == file ? failed
                    : left.TryGetValue(f, out var why) ? new FileWriteResult(f.Relative, FileWriteOutcome.NotRestored, TextFormat.Format(CodeEditText.Write_NotRestored, why))
                    : new FileWriteResult(f.Relative, FileWriteOutcome.Skipped, CodeEditText.Write_Skipped))];
            }
        }

        return [.. written.Select(w => new FileWriteResult(w.File.Relative, w.File.IsNew ? FileWriteOutcome.Created : FileWriteOutcome.Written))];
    }

    private static Task<bool> PutAsync(string path, byte[] bytes, bool create, CancellationToken cancellationToken)
    {
        async Task<bool> Write(Stream stream, CancellationToken ct)
        {
            await stream.WriteAsync(bytes, ct);
            return true;
        }

        return create
            ? AtomicFile.CreateInUserFolderAsync(path, Write, cancellationToken)
            : AtomicFile.WriteInUserFolderAsync(path, Write, cancellationToken);
    }

    /// <summary>
    /// A file failed although all could be written a moment before (a virus scanner holds it, the disk is full): the ones written
    /// get their old bytes back, a new one goes – only if they still are what was written, never over a change of someone else's.
    /// A part of a plan left there was not completed by a second one: the property was in the class already, its configuration
    /// stayed missing (deep review 3.84.0 code-write, GW-3).
    /// </summary>
    /// <returns>The files that could not be put back, and why.</returns>
    private static async Task<Dictionary<FileChange, string>> PutBackAsync(List<(FileChange File, byte[]? Before, byte[] Hash)> written)
    {
        var left = new Dictionary<FileChange, string>(ReferenceEqualityComparer.Instance);
        foreach (var (file, before, hash) in Enumerable.Reverse(written))
        {
            try
            {
                if (!SHA256.HashData(await File.ReadAllBytesAsync(file.Path)).AsSpan().SequenceEqual(hash))
                {
                    left[file] = CodeEditText.Write_ChangedAgain;
                }
                else if (before is null)
                {
                    File.Delete(file.Path);
                }
                else
                {
                    await PutAsync(file.Path, before, create: false, CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left[file] = ex.Message;
            }
        }

        return left;
    }

    /// <summary>Why a file may not be written now; null if it may.</summary>
    internal static (FileWriteOutcome Outcome, string Message)? Refusal(string root, FileChange file)
    {
        if (!Below(root, file.Path))
        {
            return (FileWriteOutcome.Failed, TextFormat.Format(CodeEditText.Write_OutsideRoot, file.Path));
        }

        try
        {
            if (file.IsNew)
            {
                return File.Exists(file.Path) || Directory.Exists(file.Path) ? (FileWriteOutcome.Changed, CodeEditText.Write_ExistsNow) : null;
            }

            if (CodeScan.IsLink(file.Path))
            {
                return (FileWriteOutcome.Failed, TextFormat.Format(CodeEditText.Write_Link, file.Relative));
            }

            var now = File.ReadAllBytes(file.Path);
            if (!SHA256.HashData(now).AsSpan().SequenceEqual(file.Original!.Hash))
            {
                return (FileWriteOutcome.Changed, CodeEditText.Write_ChangedMeanwhile);
            }

            // Read-only or locked shows now, before any file is written – not halfway through the plan (review WP-41).
            if (File.GetAttributes(file.Path).HasFlag(FileAttributes.ReadOnly))
            {
                return (FileWriteOutcome.Failed, CodeEditText.Write_ReadOnly);
            }

            // Without sharing: the move over it needs delete access, which a program holding it open without FILE_SHARE_DELETE
            // refuses only at the move – halfway through the plan (second review of WP-41).
            using (new FileStream(file.Path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (FileWriteOutcome.Failed, ex.Message);
        }
    }

    /// <summary>
    /// The path lies strictly below the root, and no folder between them is a link: the scan skipped links, so a path through
    /// one did not come from it.
    /// </summary>
    internal static bool Below(string root, string path)
    {
        if (!UserFolderPaths.IsBelow(root, path))
        {
            return false; // also a drive as root (S:\), review WP-41
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(path);
        for (var folder = Path.GetDirectoryName(full); folder is not null && folder.Length > fullRoot.Length; folder = Path.GetDirectoryName(folder))
        {
            if (Directory.Exists(folder) && CodeScan.IsLink(folder))
            {
                return false;
            }
        }

        return true;
    }
}
