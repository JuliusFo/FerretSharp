using FerretSharp.Core.Connections;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>The sections of the settings page (WP-34), in the order of the list at the left.</summary>
public enum SettingsPart { Appearance, DataView, ClrModel, Connection, Audit, DisplayColumns, Scripts, Agents, Updates, Diagnostics, Shortcuts }

/// <summary>The rows of the settings page outside the shortcuts; the page asks the filter by these keys.</summary>
public enum SettingKey
{
    Language,
    ColorScheme,
    ConnectionGroup,
    ConnectionsInBar,
    ExplorerViews,
    TabBar,
    OpenView,
    LoadRows,
    PreviewTabs,
    LinkOpens,
    FilterStart,
    HeaderTypes,
    HeaderNotNull,
    FilterSql,
    DdlWithoutOwner,
    CompletionLowercase,
    SqlFormatKeywordCase,
    SqlFormatIndent,
    SqlEnumHints,
    SqlNameMarkers,
    ClrNames,
    CodeEditor,
    ReportExceptionsFile,
    ReportExceptionsGroups,
    KeepAlive,
    AutoReconnect,
    SchemaFromCache,
    SinceLastVisit,
    WatchSchema,
    LockWait,
    FkCounts,
    LinkProtocol,
    AuditSyncInDesigner,
    AuditCreateTables,
    AuditHighlightChanges,
    AuditTemplate,
    AuditTemplateGroups,
    AuditTemplateConnections,
    ShowDisplayNames,
    DisplayColumnsFile,
    ScriptsPersonal,
    ScriptsGeneral,
    ScriptsGroups,
    AgentServer,
    AgentAppStatements,
    AgentSetup,
    Version,
    CheckForUpdates,
    UpdateCheckInterval,
    DiagnoseUiStalls,
}

/// <summary>One row of the settings page as the search sees it.</summary>
/// <param name="Id">The row's identity (<see cref="SettingsCatalog.IdOf(SettingKey)"/>, <see cref="SettingsCatalog.IdOf(ShortcutAction)"/>, <see cref="SettingsCatalog.IdOf(FixedShortcut)"/>).</param>
/// <param name="Hint">The hint as the page shows it.</param>
/// <param name="Group">The group of a shortcut; null for a setting.</param>
/// <param name="Words">What the page shows besides label and hint: code in the hint, the key of a shortcut.</param>
public sealed record SettingsEntry(string Id, SettingsPart Part, string Label, string? Hint, string? Group, IReadOnlyList<string> Words);

/// <summary>
/// Everything the settings page shows, for its search (WP-34): one list, so a row the page shows cannot be missing from the
/// search (<c>SettingsCatalogTests</c> checks every <see cref="SettingKey"/>), and the code shown in hints is a constant here
/// that the page uses as well.
/// </summary>
public static class SettingsCatalog
{
    public const string KeepAliveQuery = FerretSharp.Core.Oracle.OracleSession.PingSql;
    public const string KeepAliveProfileLimit = "IDLE_TIME";
    public const string LockWaitClause = "SELECT … FOR UPDATE WAIT n";
    public const string DisplayNameExample = "4711 · PetersPizza";
    public const string ConnectionGroupExample = "Kunde A" + ConnectionLabel.Separator + "DEV";
    public const string StallTool = "dotnet-stack";
    public const string StallFiles = "stall-*.txt";
    public const string HeaderTypeExample = "NUMBER(10)";
    public const string NotNull = ColumnHeaderLines.NotNullText;
    public const string FilterSqlStar = FerretSharp.Core.Query.QueryBuilder.StarSelect;
    public const string DdlOwnerExample = "\"OWNER\".";

    // Properties, not static fields: the texts would keep the language of the first access.
    public static IReadOnlyList<(SettingsPart Part, string Label)> Parts =>
    [
        (SettingsPart.Appearance, SettingsViewText.Settings_Appearance),
        (SettingsPart.DataView, SettingsViewText.Settings_DataView),
        (SettingsPart.ClrModel, SettingsViewText.Settings_ClrModel),
        (SettingsPart.Connection, SettingsViewText.Settings_Connection),
        (SettingsPart.Audit, SettingsViewText.Settings_Audit),
        (SettingsPart.DisplayColumns, SettingsViewText.Settings_DisplayColumns),
        (SettingsPart.Scripts, SettingsViewText.Settings_Scripts),
        (SettingsPart.Agents, SettingsViewText.Settings_Agents),
        (SettingsPart.Updates, SettingsViewText.Settings_Updates),
        (SettingsPart.Diagnostics, SettingsViewText.Settings_Diagnostics),
        (SettingsPart.Shortcuts, SettingsViewText.Settings_Shortcuts),
    ];

    public static string LabelOf(SettingsPart part) => Parts.First(p => p.Part == part).Label;

    public static string IdOf(SettingKey key) => "setting:" + key;

    public static string IdOf(ShortcutAction action) => "shortcut:" + action;

    public static string IdOf(FixedShortcut fixedKey) => "fixed:" + fixedKey.Group + "/" + fixedKey.Label;

    /// <summary>The row of a connection's key (WP-66).</summary>
    public static string IdOf(Guid connectionId) => "connection-key:" + connectionId;

    /// <summary>The connections that have a key, in list order, with it (WP-66: the shortcuts page lists them).</summary>
    public static IReadOnlyList<(ConnectionProfile Profile, KeyChord Key)> ConnectionKeys(
        ShortcutMap shortcuts, IEnumerable<ConnectionProfile> connections, IReadOnlyList<string>? order = null,
        ConnectionEnvironments? environments = null) =>
        [.. ConnectionSearch.InListOrder(connections, order, environments).Select(p => (Profile: p, Key: shortcuts.ConnectionChord(p.Id))).Where(c => c.Key is not null).Select(c => (c.Profile, c.Key!))];

    /// <summary>
    /// The rows of the page as it shows them now: "Check at start" only for an installed FerretSharp, the keys of
    /// <paramref name="connections"/> that have one (WP-66).
    /// </summary>
    public static IReadOnlyList<SettingsEntry> Entries(
        ShortcutMap shortcuts, bool installed, IEnumerable<ConnectionProfile>? connections = null, IReadOnlyList<string>? order = null)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        var entries = Settings(installed);
        entries.AddRange(ShortcutMap.Definitions.Select(d => new SettingsEntry(
            IdOf(d.Action), SettingsPart.Shortcuts, d.Label, d.Hint, d.Group, shortcuts.Chord(d.Action) is { } chord ? [chord.Label] : [])));
        entries.AddRange(ShortcutMap.Fixed.Select(f => new SettingsEntry(IdOf(f), SettingsPart.Shortcuts, f.Label, f.Hint, f.Group, [f.Keys])));
        entries.AddRange(ConnectionKeys(shortcuts, connections ?? [], order).Select(c => new SettingsEntry(
            IdOf(c.Profile.Id), SettingsPart.Shortcuts, c.Profile.Name, null, SettingsViewText.Shortcuts_ConnectionsGroup,
            [c.Key.Label, .. c.Profile.Group is { } group ? [group] : Array.Empty<string>()])));
        return entries;
    }

    /// <summary>
    /// The row of a setting with its label and hint (review 3.76.0 structure, A19: the page shows them from here, so they
    /// cannot differ from what the search finds). The hint of the version is the one of an installed FerretSharp.
    /// </summary>
    public static SettingsEntry Of(SettingKey key) => Settings(installed: true).Single(e => e.Id == IdOf(key));

    private static List<SettingsEntry> Settings(bool installed)
    {
        List<SettingsEntry> entries =
        [
            Setting(SettingKey.Language, SettingsPart.Appearance, SettingsViewText.Settings_Language, SettingsViewText.Settings_LanguageHint),
            Setting(SettingKey.ColorScheme, SettingsPart.Appearance, SettingsViewText.Settings_ColorScheme, SettingsViewText.Settings_ColorSchemeHint),
            Setting(SettingKey.ConnectionGroup, SettingsPart.Appearance, SettingsViewText.Settings_ConnectionGroup,
                TextFormat.Format(SettingsViewText.Settings_ConnectionGroupHint, ConnectionGroupExample)),
            Setting(SettingKey.ConnectionsInBar, SettingsPart.Appearance, SettingsViewText.Settings_ConnectionsInBar, SettingsViewText.Settings_ConnectionsInBarHint),
            Setting(SettingKey.ExplorerViews, SettingsPart.Appearance, SettingsViewText.Settings_ExplorerViews, SettingsViewText.Settings_ExplorerViewsHint),
            Setting(SettingKey.TabBar, SettingsPart.Appearance, SettingsViewText.Settings_TabBar, SettingsViewText.Settings_TabBarHint),
            Setting(SettingKey.OpenView, SettingsPart.DataView, SettingsViewText.Settings_OpenView, SettingsViewText.Settings_OpenViewHint),
            Setting(SettingKey.LoadRows, SettingsPart.DataView, SettingsViewText.Settings_LoadRows, SettingsViewText.Settings_LoadRowsHint),
            Setting(SettingKey.PreviewTabs, SettingsPart.DataView, SettingsViewText.Settings_PreviewTabs, SettingsViewText.Settings_PreviewTabsHint),
            Setting(SettingKey.LinkOpens, SettingsPart.DataView, SettingsViewText.Settings_LinkOpens, SettingsViewText.Settings_LinkOpensHint),
            Setting(SettingKey.FilterStart, SettingsPart.DataView, SettingsViewText.Settings_FilterStart, SettingsViewText.Settings_FilterStartHint),
            Setting(SettingKey.HeaderTypes, SettingsPart.DataView, SettingsViewText.Settings_HeaderTypes,
                TextFormat.Format(SettingsViewText.Settings_HeaderTypesHint, HeaderTypeExample)),
            Setting(SettingKey.HeaderNotNull, SettingsPart.DataView, TextFormat.Format(SettingsViewText.Settings_HeaderNotNull, NotNull),
                SettingsViewText.Settings_HeaderNotNullHint),
            Setting(SettingKey.FilterSql, SettingsPart.DataView, SettingsViewText.Settings_FilterSql,
                TextFormat.Format(SettingsViewText.Settings_FilterSqlHint, FilterSqlStar)),
            Setting(SettingKey.DdlWithoutOwner, SettingsPart.DataView, SettingsViewText.Settings_DdlWithoutOwner,
                TextFormat.Format(SettingsViewText.Settings_DdlWithoutOwnerHint, DdlOwnerExample)),
            Setting(SettingKey.CompletionLowercase, SettingsPart.DataView, SettingsViewText.Settings_CompletionLowercase,
                SettingsViewText.Settings_CompletionLowercaseHint),
            Setting(SettingKey.SqlFormatKeywordCase, SettingsPart.DataView, SettingsViewText.Settings_SqlFormatKeywordCase,
                SettingsViewText.Settings_SqlFormatKeywordCaseHint),
            Setting(SettingKey.SqlFormatIndent, SettingsPart.DataView, SettingsViewText.Settings_SqlFormatIndent, SettingsViewText.Settings_SqlFormatIndentHint),
            Setting(SettingKey.SqlEnumHints, SettingsPart.DataView, SettingsViewText.Settings_SqlEnumHints, SettingsViewText.Settings_SqlEnumHintsHint),
            Setting(SettingKey.SqlNameMarkers, SettingsPart.DataView, SettingsViewText.Settings_SqlNameMarkers, SettingsViewText.Settings_SqlNameMarkersHint),
            Setting(SettingKey.ClrNames, SettingsPart.ClrModel, SettingsViewText.Settings_ClrNames, SettingsViewText.Settings_ClrNamesHint),
            Setting(SettingKey.CodeEditor, SettingsPart.ClrModel, SettingsViewText.Settings_CodeEditor, SettingsViewText.Settings_CodeEditorHint),
            Setting(SettingKey.ReportExceptionsFile, SettingsPart.ClrModel, SettingsViewText.Settings_ReportExceptionsFile, SettingsViewText.Settings_ReportExceptionsFileHint),
            Setting(SettingKey.ReportExceptionsGroups, SettingsPart.ClrModel, SettingsViewText.Settings_ReportExceptionsGroups, SettingsViewText.Settings_ReportExceptionsGroupsHint),
            Setting(SettingKey.KeepAlive, SettingsPart.Connection, SettingsViewText.Settings_KeepAlive,
                TextFormat.Format(SettingsViewText.Settings_KeepAliveHint, KeepAliveQuery, KeepAliveProfileLimit)),
            Setting(SettingKey.AutoReconnect, SettingsPart.Connection, SettingsViewText.Settings_AutoReconnect,
                TextFormat.Format(SettingsViewText.Settings_AutoReconnectHint, (int)ReconnectPolicy.GiveUpAfter.TotalMinutes)),
            Setting(SettingKey.SchemaFromCache, SettingsPart.Connection, SettingsViewText.Settings_SchemaFromCache, SettingsViewText.Settings_SchemaFromCacheHint),
            Setting(SettingKey.SinceLastVisit, SettingsPart.Connection, SettingsViewText.Settings_SinceLastVisit, SettingsViewText.Settings_SinceLastVisitHint),
            Setting(SettingKey.WatchSchema, SettingsPart.Connection, SettingsViewText.Settings_WatchSchema,
                TextFormat.Format(SettingsViewText.Settings_WatchSchemaHint, (int)SchemaWatch.Every.TotalMinutes, (int)SinceLastVisitService.BetweenReads.TotalMinutes)),
            Setting(SettingKey.LockWait, SettingsPart.Connection, SettingsViewText.Settings_LockWait, TextFormat.Format(SettingsViewText.Settings_LockWaitHint, LockWaitClause)),
            Setting(SettingKey.FkCounts, SettingsPart.Connection, SettingsViewText.Settings_FkCounts, SettingsViewText.Settings_FkCountsHint),
            Setting(SettingKey.LinkProtocol, SettingsPart.Connection, SettingsViewText.Settings_LinkProtocol, SettingsViewText.Settings_LinkProtocolHint),
            Setting(SettingKey.AuditSyncInDesigner, SettingsPart.Audit, SettingsViewText.Settings_AuditSyncInDesigner, SettingsViewText.Settings_AuditSyncInDesignerHint),
            Setting(SettingKey.AuditCreateTables, SettingsPart.Audit, SettingsViewText.Settings_AuditCreateTables, SettingsViewText.Settings_AuditCreateTablesHint),
            Setting(SettingKey.AuditHighlightChanges, SettingsPart.Audit, SettingsViewText.Settings_AuditHighlightChanges, SettingsViewText.Settings_AuditHighlightChangesHint),
            Setting(SettingKey.AuditTemplate, SettingsPart.Audit, SettingsViewText.Settings_AuditTemplate, SettingsViewText.Settings_AuditTemplateHint),
            Setting(SettingKey.AuditTemplateGroups, SettingsPart.Audit, SettingsViewText.Settings_AuditTemplateGroups, SettingsViewText.Settings_AuditTemplateGroupsHint),
            Setting(SettingKey.AuditTemplateConnections, SettingsPart.Audit, SettingsViewText.Settings_AuditTemplateConnections, SettingsViewText.Settings_AuditTemplateConnectionsHint),
            Setting(SettingKey.ShowDisplayNames, SettingsPart.DisplayColumns, SettingsViewText.Settings_ShowDisplayNames,
                TextFormat.Format(SettingsViewText.Settings_ShowDisplayNamesHint, DisplayNameExample)),
            Setting(SettingKey.DisplayColumnsFile, SettingsPart.DisplayColumns, SettingsViewText.Settings_DisplayColumnsFile, SettingsViewText.Settings_DisplayColumnsFileHint),
            Setting(SettingKey.ScriptsPersonal, SettingsPart.Scripts, SettingsViewText.Settings_ScriptsPersonal, SettingsViewText.Settings_ScriptsPersonalHint),
            Setting(SettingKey.ScriptsGeneral, SettingsPart.Scripts, SettingsViewText.Settings_ScriptsGeneral, SettingsViewText.Settings_ScriptsGeneralHint),
            Setting(SettingKey.ScriptsGroups, SettingsPart.Scripts, SettingsViewText.Settings_ScriptsGroups, SettingsViewText.Settings_ScriptsGroupsHint),
            Setting(SettingKey.AgentServer, SettingsPart.Agents, SettingsViewText.Settings_AgentServer, SettingsViewText.Settings_AgentServerHint),
            Setting(SettingKey.AgentAppStatements, SettingsPart.Agents, SettingsViewText.Settings_AgentAppStatements, SettingsViewText.Settings_AgentAppStatementsHint),
            Setting(SettingKey.AgentSetup, SettingsPart.Agents, SettingsViewText.Settings_AgentSetup, SettingsViewText.Settings_AgentSetupHint),
            Setting(SettingKey.Version, SettingsPart.Updates, SettingsViewText.Settings_Version,
                installed ? SettingsViewText.Settings_VersionInstalled : SettingsViewText.Settings_VersionNotInstalled),
            Setting(SettingKey.DiagnoseUiStalls, SettingsPart.Diagnostics, SettingsViewText.Settings_DiagnoseUiStalls,
                TextFormat.Format(SettingsViewText.Settings_DiagnoseUiStallsHint, StallTool, StallFiles)),
        ];
        if (installed)
        {
            entries.InsertRange(entries.FindIndex(e => e.Id == IdOf(SettingKey.Version)) + 1,
            [
                Setting(SettingKey.CheckForUpdates, SettingsPart.Updates, SettingsViewText.Settings_CheckForUpdates, SettingsViewText.Settings_CheckForUpdatesHint),
                Setting(SettingKey.UpdateCheckInterval, SettingsPart.Updates, SettingsViewText.Settings_UpdateCheckInterval, SettingsViewText.Settings_UpdateCheckIntervalHint),
            ]);
        }

        return entries;
    }

    private static SettingsEntry Setting(SettingKey key, SettingsPart part, string label, string hint) => new(IdOf(key), part, label, hint, null, ChoicesOf(key));

    /// <summary>The labels on the buttons of a choice: "dark" found nothing, the word stands only there (deep review 3.84.0 settings-keys, SK8).</summary>
    internal static IReadOnlyList<string> ChoicesOf(SettingKey key) => key switch
    {
        SettingKey.Language => Labels(SettingsOptions.Languages),
        SettingKey.ColorScheme => Labels(SettingsOptions.Themes),
        SettingKey.TabBar => Labels(SettingsOptions.TabBars),
        SettingKey.OpenView => Labels(SettingsOptions.OpenViews),
        SettingKey.LoadRows => Labels(SettingsOptions.LoadRows),
        SettingKey.LinkOpens => Labels(SettingsOptions.LinkTargets),
        SettingKey.FilterStart => Labels(SettingsOptions.FilterStarts),
        SettingKey.FilterSql => Labels(SettingsOptions.FilterSql),
        SettingKey.SqlFormatKeywordCase => Labels(SettingsOptions.SqlKeywordCases),
        SettingKey.SqlFormatIndent => Labels(SettingsOptions.SqlIndents),
        SettingKey.ClrNames => Labels(SettingsOptions.ClrNames),
        SettingKey.CodeEditor => Labels(SettingsOptions.CodeEditors),
        SettingKey.LockWait => Labels(SettingsOptions.LockWaits),
        SettingKey.FkCounts => Labels(SettingsOptions.FkCounts),
        SettingKey.UpdateCheckInterval => Labels(SettingsOptions.UpdateIntervals),
        _ => [], // on or off, a file or a button of its own
    };

    private static IReadOnlyList<string> Labels<T>(IReadOnlyList<(T Value, string Label)> options) => [.. options.Select(o => o.Label)];
}

/// <summary>
/// What the settings page shows for a search (WP-34), worked out once per query: without a query the selected section with
/// all its rows; with one every section with a matching row, only those rows, and the shortcut groups that have one.
/// </summary>
public sealed class SettingsFilter
{
    private readonly HashSet<string> _matching = [];
    private readonly HashSet<SettingsPart> _parts = [];
    private readonly HashSet<string> _groups = [];

    public SettingsFilter(SettingsSearch search, IReadOnlyList<SettingsEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(entries);
        Search = search;
        foreach (var entry in entries.Where(e => search.Matches([e.Label, e.Hint, e.Group, SettingsCatalog.LabelOf(e.Part), .. e.Words])))
        {
            _matching.Add(entry.Id);
            _parts.Add(entry.Part);
            if (entry.Group is { } group)
            {
                _groups.Add(group);
            }
        }
    }

    public SettingsSearch Search { get; }

    public bool IsActive => Search.IsActive;

    /// <summary>A search that matches nothing at all.</summary>
    public bool IsEmpty => IsActive && _parts.Count == 0;

    /// <summary>Whether the section shows: the selected one without a search, else one with a matching row.</summary>
    public bool ShowsSection(SettingsPart part, SettingsPart selected) => IsActive ? _parts.Contains(part) : part == selected;

    /// <summary>A row (<see cref="SettingsCatalog.IdOf(SettingKey)"/> …) shows: always without a search, else if it matches.</summary>
    public bool Shows(string id) => !IsActive || _matching.Contains(id);

    public bool Shows(SettingKey key) => Shows(SettingsCatalog.IdOf(key));

    /// <summary>The class that hides a row and its notes that do not match the search (<c>class="settings-row @…"</c>).</summary>
    public string HideClass(SettingKey key) => Shows(key) ? "" : "no-match";

    /// <summary>A group of shortcuts shows: always without a search, else if one of its shortcuts matches.</summary>
    public bool ShowsGroup(string group) => !IsActive || _groups.Contains(group);
}
