using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using FerretSharp.Core.Resources;

namespace FerretSharp.Core.Connections.Transfer;

/// <summary>
/// Oracle connections from DBeaver (WP-35): a project's <c>.dbeaver/data-sources.json</c>, with the users from the
/// <c>credentials-config.json</c> beside it, or a project export (<c>.dbp</c>, a zip with <c>projects/&lt;project&gt;/.dbeaver/…</c>).
/// </summary>
public static class DbeaverConnections
{
    /// <summary>DBeaver's default project; its connections get the group the user picks in the preview.</summary>
    public const string DefaultProject = "General";

    internal const string CredentialsFile = "credentials-config.json";

    /// <summary>A project export: every project in it, each with its credentials. Only the entries needed are unpacked.</summary>
    internal static ImportFile ReadExport(byte[] zip, CancellationToken cancellationToken)
    {
        var read = new ProjectsRead();
        long unpacked = 0;
        byte[] Unpack(ZipArchiveEntry entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Counted in full until it is read: a damaged or too large entry only costs its project, the next is unpacked.
            var before = unpacked;
            unpacked += ImportLimits.MaxFileBytes;
            var content = ImportLimits.ReadEntry(entry);
            unpacked = before + content.LongLength;
            return content;
        }

        void RefuseLarge()
        {
            if (unpacked > ImportLimits.MaxZipBytes)
            {
                throw new ConnectionImportException(ConnectionText.ImportFileTooLarge);
            }
        }

        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var entries = archive.Entries.Take(ImportLimits.MaxZipEntries + 1).ToList();
            if (entries.Count > ImportLimits.MaxZipEntries)
            {
                throw new ConnectionImportException(ConnectionText.ImportFileTooLarge);
            }

            foreach (var project in entries.Select(ProjectOf).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                RefuseLarge(); // after the credentials of a project without data sources
                var folder = $"projects/{project}/.dbeaver/";
                var credentials = entries.FirstOrDefault(e => e.FullName == folder + CredentialsFile);
                var users = credentials is null ? ReadUsers(() => null) : ReadUsers(() => Unpack(credentials));
                foreach (var dataSources in entries.Where(e => IsDataSources(e.FullName, folder)))
                {
                    read.Add(project, () => Read(Unpack(dataSources), users, project));
                    RefuseLarge();
                }
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // A damaged or unusual zip (unsupported compression, encrypted entries).
            throw new ConnectionImportException(TextFormat.Format(ConnectionText.ImportUnreadable, ex.Message), ex);
        }

        return read.File();
    }

    /// <summary>A damaged or unusual zip entry, or a file that cannot be read.</summary>
    private static bool IsUnreadable(Exception ex) => ex is InvalidDataException or NotSupportedException or IOException or UnauthorizedAccessException;

    /// <summary>The users of a project's credentials; none if the file cannot be read – they are typed in the preview then.</summary>
    internal static IReadOnlyDictionary<string, string> ReadUsers(Func<byte[]?> credentials)
    {
        try
        {
            return DbeaverCredentials.ReadUsers(credentials());
        }
        catch (Exception ex) when (ex is ConnectionImportException || IsUnreadable(ex))
        {
            return DbeaverCredentials.ReadUsers(null);
        }
    }

    /// <summary>
    /// The files of several projects together. One that cannot be read leaves out only itself and is named (deep review 3.84.0
    /// outside-input, OI6: an empty file in a forgotten project kept the connections of all others out); if none can be read,
    /// the first reason is the error.
    /// </summary>
    internal sealed class ProjectsRead
    {
        private readonly List<ImportCandidate> _candidates = [];
        private readonly List<SkippedProject> _skipped = [];
        private ConnectionImportException? _first;
        private int _others;
        private bool _any;

        public void Add(string project, Func<ImportFile> read)
        {
            try
            {
                var file = read();
                _candidates.AddRange(file.Candidates);
                _others += file.OtherDatabases;
                _any = true;
            }
            catch (Exception ex) when (ex is ConnectionImportException || IsUnreadable(ex))
            {
                var error = ex as ConnectionImportException ?? new ConnectionImportException(TextFormat.Format(ConnectionText.ImportUnreadable, ex.Message), ex);
                _first ??= error;
                _skipped.Add(new SkippedProject(project, error.Message));
            }
        }

        public ImportFile File() => _first is not null && !_any
            ? throw _first
            : new ImportFile(ConnectionImportSource.DBeaver, _candidates, _others, Skipped: [.. _skipped.DistinctBy(s => s.Name)]);
    }

    /// <summary>One <c>data-sources*.json</c>.</summary>
    /// <param name="users">From the project's credentials (<see cref="DbeaverCredentials.ReadUsers"/>).</param>
    /// <param name="project">The project's name; null when unknown (a file picked on its own).</param>
    internal static ImportFile Read(byte[] json, IReadOnlyDictionary<string, string> users, string? project)
    {
        using var document = ImportJson.Parse(json);
        return Read(document.RootElement, users, project);
    }

    internal static ImportFile Read(JsonElement root, IReadOnlyDictionary<string, string> users, string? project)
    {
        // Not an object (an array, a string – in a damaged project export): TryGetProperty would throw (review 3.31.0, A45).
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("connections", out var connections) || connections.ValueKind != JsonValueKind.Object)
        {
            throw new ConnectionImportException(ConnectionText.ImportUnknownFormat);
        }

        var types = root.TryGetProperty("connection-types", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
        var projectGroup = project is null || project == DefaultProject ? null : project;
        var candidates = new List<ImportCandidate>();
        var others = 0;
        foreach (var connection in connections.EnumerateObject())
        {
            if (connection.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!IsOracle(connection.Value))
            {
                others++;
                continue;
            }

            candidates.Add(Candidate(ImportJson.Name(connection) ?? "?", connection.Value, types, users, projectGroup));
        }

        return new ImportFile(ConnectionImportSource.DBeaver, candidates, others);
    }

    /// <summary>Whether a parsed JSON file is DBeaver's: <c>connections</c> is an object keyed by id.</summary>
    internal static bool Recognizes(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("connections", out var connections)
        && connections.ValueKind == JsonValueKind.Object;

    internal static bool IsDataSources(string fileName) =>
        Path.GetFileName(fileName).StartsWith("data-sources", StringComparison.Ordinal)
        && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool IsDataSources(string entry, string folder) =>
        entry.StartsWith(folder, StringComparison.Ordinal)
        && !entry.AsSpan(folder.Length).Contains('/')
        && IsDataSources(entry);

    /// <summary><c>projects/&lt;project&gt;/…</c> → the project.</summary>
    private static string? ProjectOf(ZipArchiveEntry entry)
    {
        var parts = entry.FullName.Split('/');
        return parts.Length > 2 && parts[0] == "projects" && parts[1].Length > 0 ? parts[1] : null;
    }

    private static bool IsOracle(JsonElement connection) =>
        string.Equals(ImportJson.Text(connection, "provider"), "oracle", StringComparison.OrdinalIgnoreCase)
        || (ImportJson.Text(connection, "driver") ?? "").StartsWith("oracle", StringComparison.OrdinalIgnoreCase);

    private static ImportCandidate Candidate(
        string id, JsonElement connection, JsonElement types, IReadOnlyDictionary<string, string> users, string? projectGroup)
    {
        var name = ImportJson.Text(connection, "name") ?? id;
        var config = connection.TryGetProperty("configuration", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
        var properties = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("provider-properties", out var p) ? p : default;
        var connectionType = ImportJson.Text(properties, "@dbeaver-connection-type@");
        var url = JdbcUrl.ForDisplay(ImportJson.Text(config, "url")); // never with user/password, also when shown

        if (string.Equals(connectionType, "TNS", StringComparison.OrdinalIgnoreCase))
        {
            var alias = ImportJson.Text(config, "database") ?? "";
            return new ImportCandidate(name, $"TNS: {alias}", null, Unsupported: ConnectionText.ImportTnsUnsupported);
        }

        HostPortAddress? address;
        if (string.Equals(connectionType, "CUSTOM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ImportJson.Text(config, "configurationType"), "URL", StringComparison.OrdinalIgnoreCase))
        {
            address = JdbcUrl.TryParse(ImportJson.Text(config, "url"));
            if (address is null)
            {
                return new ImportCandidate(name, url ?? "", null, Unsupported: ConnectionText.ImportUrlUnsupported);
            }
        }
        else
        {
            address = BasicAddress(config, properties);
            if (address is null)
            {
                return new ImportCandidate(name, url ?? ImportJson.Text(config, "host") ?? "", null,
                    Unsupported: ConnectionText.ImportAddressIncomplete);
            }
        }

        var (kind, guessed) = Kind(ImportJson.Text(config, "type"), types, name);
        var user = ImportJson.Text(config, "user") ?? users.GetValueOrDefault(id) ?? "";
        var readOnly = connection.TryGetProperty("read-only", out var ro) && ro.ValueKind == JsonValueKind.True;
        var group = ImportJson.Text(connection, "folder") ?? projectGroup;
        var profile = new ConnectionProfile(Guid.NewGuid(), name, kind, address, user, null, readOnly, group);
        return new ImportCandidate(name, address.Display, profile, guessed);
    }

    private static HostPortAddress? BasicAddress(JsonElement config, JsonElement properties)
    {
        var host = ImportJson.Text(config, "host");
        var database = ImportJson.Text(config, "database");
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(database))
        {
            return null;
        }

        var portText = ImportJson.Text(config, "port");
        var port = HostPortAddress.DefaultPort;
        if (!string.IsNullOrWhiteSpace(portText)
            && !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port))
        {
            return null;
        }

        return string.Equals(ImportJson.Text(properties, "@dbeaver-sid-service@"), "SID", StringComparison.OrdinalIgnoreCase)
            ? new HostPortAddress(host.Trim(), port, null, database.Trim())
            : new HostPortAddress(host.Trim(), port, database.Trim(), null);
    }

    /// <summary>
    /// DBeaver's built-in types <c>dev</c>/<c>test</c>/<c>prod</c> say the environment. An own type is guessed from its
    /// name, then from the connection's name – and counts as guessed either way.
    /// </summary>
    private static (ConnectionKind Kind, bool Guessed) Kind(string? type, JsonElement types, string name)
    {
        switch (type?.ToLowerInvariant())
        {
            case "dev":
                return (ConnectionKind.Dev, false);
            case "test":
                return (ConnectionKind.Test, false);
            case "prod":
                return (ConnectionKind.Prod, false);
        }

        var typeName = type is not null && types.ValueKind == JsonValueKind.Object && types.TryGetProperty(type, out var definition)
            ? ImportJson.Text(definition, "name")
            : null;
        var fromType = ConnectionKindGuess.FromName(typeName ?? type);
        return (fromType != ConnectionKind.Other ? fromType : ConnectionKindGuess.FromName(name), true);
    }
}
