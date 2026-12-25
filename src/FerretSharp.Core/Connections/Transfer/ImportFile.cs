using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections.Transfer;

/// <summary>Where imported connections come from (WP-35).</summary>
public enum ConnectionImportSource
{
    FerretSharp,
    DBeaver,
    SqlDeveloper,
}

/// <summary>
/// One connection found in a file. <see cref="Profile"/> is what would be saved (a new id; <see cref="ConnectionProfile.Group"/>
/// null when the source has none, <see cref="ConnectionProfile.User"/> empty when the source did not say,
/// <see cref="ConnectionProfile.ReadOnly"/> only what the source itself says – the preview adds Prod and guessed kinds,
/// see <see cref="ImportRow.ReadOnly"/>) – or null when FerretSharp cannot connect that way, with the reason in
/// <see cref="Unsupported"/>.
/// </summary>
/// <param name="Name">The name in the source.</param>
/// <param name="Address">The address as the preview shows it, also for connections that cannot be imported.</param>
/// <param name="KindGuessed">The source says nothing about the environment: the kind was guessed from the name.</param>
public sealed record ImportCandidate(
    string Name,
    string Address,
    ConnectionProfile? Profile,
    bool KindGuessed = false,
    string? Unsupported = null);

/// <summary>What a file or an installation holds.</summary>
/// <param name="OtherDatabases">Connections to other databases than Oracle; they are left out.</param>
/// <param name="Environments">
/// The environments a FerretSharp file defines (WP-103); the ones this computer does not know are added with the import.
/// Empty for other sources.
/// </param>
/// <param name="Skipped">DBeaver's projects of which a file could not be read; the others are there (deep review 3.84.0 outside-input, OI6).</param>
public sealed record ImportFile(
    ConnectionImportSource Source, IReadOnlyList<ImportCandidate> Candidates, int OtherDatabases = 0, IReadOnlyList<ConnectionEnvironment>? Environments = null,
    IReadOnlyList<SkippedProject>? Skipped = null)
{
    /// <summary>At most <see cref="ImportLimits.MaxConnections"/>, whatever the format: every reader ends here.</summary>
    public IReadOnlyList<ImportCandidate> Candidates { get; init; } = Candidates.Count <= ImportLimits.MaxConnections
        ? Candidates
        : throw new ConnectionImportException(TextFormat.Format(ConnectionText.ImportTooManyConnections, ImportLimits.MaxConnections));
}

/// <summary>A project that could not be read (or not all of it), and why – for the user.</summary>
public sealed record SkippedProject(string Name, string Reason);

/// <summary>A file that cannot be imported; the message is for the user.</summary>
public sealed class ConnectionImportException(string message, Exception? inner = null) : Exception(message, inner);
