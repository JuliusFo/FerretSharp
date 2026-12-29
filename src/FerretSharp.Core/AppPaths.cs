namespace FerretSharp.Core;

/// <summary>
/// Well-known locations for per-user application data (connections, workspaces, logs).
/// </summary>
public sealed class AppPaths
{
    public const string AppFolderName = "FerretSharp";

    /// <param name="cacheRoot">Where caches go; <c>cache</c> below <paramref name="root"/> if null (<c>--data-dir</c>, tests).</param>
    public AppPaths(string root, string? cacheRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = root;
        CacheRoot = cacheRoot ?? Path.Combine(root, "cache");
    }

    /// <summary>
    /// %APPDATA%\FerretSharp on Windows, ~/.config/FerretSharp on Linux; the caches in %LOCALAPPDATA%\FerretSharp\cache
    /// (~/.local/share): a roaming profile would carry them along at every logon (review 3.44.0, A11).
    /// </summary>
    public static AppPaths Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName, "cache"));

    public string Root { get; }

    /// <summary>Data that can be built again: exported models, code usage.</summary>
    public string CacheRoot { get; }

    /// <summary>
    /// The caches' folder up to 3.44 (below <see cref="Root"/>, roaming), if the caches live elsewhere now; null otherwise.
    /// Removed at start.
    /// </summary>
    public string? FormerCacheDirectory =>
        Path.Combine(Root, "cache") is var former && !string.Equals(Path.GetFullPath(former), Path.GetFullPath(CacheRoot), StringComparison.OrdinalIgnoreCase)
            ? former
            : null;

    public string LogsDirectory => Path.Combine(Root, "logs");

    public string ConnectionsFile => Path.Combine(Root, "connections.json");

    public string RecentConnectionsFile => Path.Combine(Root, "recent.json");

    public string WorkspacesDirectory => Path.Combine(Root, "workspaces");

    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Exported C# models of linked projects, reused while their build is unchanged (WP-16).</summary>
    public string ModelCacheDirectory => Path.Combine(CacheRoot, "models");

    /// <summary>What the IL scanner read from each assembly of a linked solution, one file per MVID (WP-40).</summary>
    public string CodeUsageCacheDirectory => Path.Combine(CacheRoot, "code-usage");

    /// <summary>The schema of each connection as read last, what the user saw of it (WP-47) and what the background check compares with (WP-120), three files per connection.</summary>
    public string SchemaCacheDirectory => Path.Combine(CacheRoot, "schema");

    /// <summary>The active work clone of each connection group and the recently chosen folders (WP-40).</summary>
    public string WorkClonesFile => Path.Combine(Root, "work-clones.json");

    /// <summary>The scripts last started from a cell (WP-84): folder kind, group, path and time, no values.</summary>
    public string ScriptUsageFile => Path.Combine(Root, "script-usage.json");

    /// <summary>Where the windows were and which connections the other windows showed (WP-112).</summary>
    public string WindowsFile => Path.Combine(Root, "windows.json");

    /// <summary>Open work while Windows wanted to end the session (R14); there only until the app ends in order.</summary>
    public string UnfinishedExitFile => Path.Combine(Root, "unfinished-exit.json");

    /// <summary>The order of the connection groups and which are collapsed (WP-66).</summary>
    public string ConnectionGroupsFile => Path.Combine(Root, "connection-groups.json");

    /// <summary>The SQL editor's history, one file per connection (WP-17).</summary>
    public string SqlHistoryDirectory => Path.Combine(Root, "history");

    /// <summary>The conditions last applied in table tabs, one file per connection (WP-79).</summary>
    public string ConditionHistoryDirectory => Path.Combine(Root, "conditions");

    /// <summary>Saved schema comparisons (WP-20).</summary>
    public string ComparisonsFile => Path.Combine(Root, "comparisons.json");

    /// <summary>The objects last opened, one file per connection (WP-91).</summary>
    public string RecentObjectsDirectory => Path.Combine(Root, "recent-objects");

    /// <summary>What the data quality check found last, one file per connection (WP-43).</summary>
    public string DataQualityDirectory => Path.Combine(Root, "data-quality");

    /// <summary>What changed in the schema of each connection (WP-120), one file per connection. Not a cache: it cannot be read again.</summary>
    public string SchemaHistoryDirectory => Path.Combine(Root, "schema-history");

    /// <summary>The favorites of the explorer, for all connections (WP-91).</summary>
    public string FavoritesFile => Path.Combine(Root, "favorites.json");

    /// <summary>Filter presets of all tables (WP-37).</summary>
    public string FilterPresetsFile => Path.Combine(Root, "filter-presets.json");

    /// <summary>Display columns (WP-31) unless the settings name another file.</summary>
    public string DisplayColumnsFile => Path.Combine(Root, "display-columns.json");

    /// <summary>The exceptions of the report (WP-72) when the settings name no file of their own.</summary>
    public string ReportExceptionsFile => Path.Combine(Root, "report-exceptions.json");

    /// <summary>The personal SQL scripts unless the settings name another folder (WP-77).</summary>
    public string ScriptsDirectory => Path.Combine(Root, "scripts");

    /// <summary>Held by the running instance for this data folder (WP-32, <see cref="IO.InstanceLock"/>).</summary>
    public string InstanceLockFile => Path.Combine(Root, "instance.lock");

    /// <summary>The process id of the instance holding <see cref="InstanceLockFile"/>, so a second start can bring its window forward.</summary>
    public string InstanceProcessFile => Path.Combine(Root, "instance.pid");
}
