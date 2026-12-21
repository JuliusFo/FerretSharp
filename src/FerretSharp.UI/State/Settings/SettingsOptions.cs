using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using FerretSharp.Core.Workspaces;
using FerretSharp.UI.Resources;

namespace FerretSharp.UI.State;

/// <summary>The values to choose from on the settings page, with their labels (R6b, B9: out of the page's code).</summary>
public static class SettingsOptions
{
    public static IReadOnlyList<(bool On, string Label)> OnOff => [(true, CommonText.On), (false, CommonText.Off)];

    /// <summary>Each language under its own name, in every UI language.</summary>
    public static readonly IReadOnlyList<(UiLanguage Language, string Label)> Languages = [(UiLanguage.English, "English"), (UiLanguage.German, "Deutsch")];

    public static IReadOnlyList<(ThemeMode Mode, string Label)> Themes =>
        [(ThemeMode.System, SettingsViewText.Settings_ThemeSystem), (ThemeMode.Light, SettingsViewText.Settings_ThemeLight), (ThemeMode.Dark, SettingsViewText.Settings_ThemeDark)];

    public static IReadOnlyList<(ClrNameDisplay Mode, string Label)> ClrNames =>
        [(ClrNameDisplay.Off, CommonText.Off), (ClrNameDisplay.Beside, SettingsViewText.Settings_ClrNamesBeside), (ClrNameDisplay.Front, SettingsViewText.Settings_ClrNamesFront)];

    public static IReadOnlyList<(CodeEditor Editor, string Label)> CodeEditors =>
        [(CodeEditor.VisualStudio, SettingsViewText.Settings_CodeEditorVisualStudio), (CodeEditor.VsCode, SettingsViewText.Settings_CodeEditorVsCode),
            (CodeEditor.System, SettingsViewText.Settings_CodeEditorSystem)];

    public static IReadOnlyList<(TabBarLayout Layout, string Label)> TabBars =>
        [(TabBarLayout.SingleRow, SettingsViewText.Settings_TabBarSingleRow), (TabBarLayout.MultiRow, SettingsViewText.Settings_TabBarMultiRow)];

    public static IReadOnlyList<(int Seconds, string Label)> LockWaits => [.. new[] { 1, 3, 5, 10, 30 }.Select(s => (s, $"{s} s"))];

    public static IReadOnlyList<(FkCountMode Mode, string Label)> FkCounts =>
        [(FkCountMode.Immediately, SettingsViewText.Settings_FkCountsImmediately), (FkCountMode.OnHover, SettingsViewText.Settings_FkCountsOnHover)];

    public static IReadOnlyList<(FilterSqlColumns Columns, string Label)> FilterSql =>
        [(FilterSqlColumns.Listed, SettingsViewText.Settings_FilterSqlListed), (FilterSqlColumns.Star, SettingsCatalog.FilterSqlStar)];

    /// <summary>Every view of a table tab, as its view switch shows them ("Usage" falls back to the data without a C# project).</summary>
    public static IReadOnlyList<(TabMode Mode, string Label)> OpenViews => TabModeLabels.All;

    /// <summary>Where "Open linked" opens a relationship (WP-114).</summary>
    public static IReadOnlyList<(LinkTarget Target, string Label)> LinkTargets =>
        [(LinkTarget.DetailPane, SettingsViewText.Settings_LinkOpensDetail), (LinkTarget.Tab, SettingsViewText.Settings_LinkOpensTab)];

    public static IReadOnlyList<(RowLoadMode Mode, string Label)> LoadRows =>
        [(RowLoadMode.Immediately, SettingsViewText.Settings_LoadRowsImmediately), (RowLoadMode.OnRequest, SettingsViewText.Settings_LoadRowsOnRequest)];

    /// <summary>"Filter starts with" (WP-79).</summary>
    public static IReadOnlyList<(FilterStart Start, string Label)> FilterStarts =>
        [(FilterStart.FilterBar, SettingsViewText.Settings_FilterStartBar), (FilterStart.SqlCondition, SettingsViewText.Settings_FilterStartCondition)];

    /// <summary>How formatted SQL writes keywords (WP-111).</summary>
    public static IReadOnlyList<(SqlKeywordCase Case, string Label)> SqlKeywordCases =>
    [
        (SqlKeywordCase.Upper, SettingsViewText.Settings_SqlFormatUpper), (SqlKeywordCase.Lower, SettingsViewText.Settings_SqlFormatLower),
        (SqlKeywordCase.AsWritten, SettingsViewText.Settings_SqlFormatAsWritten),
    ];

    /// <summary>Blanks per level of formatted SQL (WP-111).</summary>
    public static IReadOnlyList<(int Blanks, string Label)> SqlIndents =>
        [.. new[] { 2, 4 }.Select(n => (n, TextFormat.Format(SettingsViewText.Settings_SqlFormatIndentBlanks, n)))];

    public static IReadOnlyList<(int Hours, string Label)> UpdateIntervals =>
    [
        (0, SettingsViewText.Settings_UpdateCheckNever), (1, SettingsViewText.Settings_UpdateCheckHourly),
        (4, SettingsViewText.Settings_UpdateCheckEvery4Hours), (24, SettingsViewText.Settings_UpdateCheckDaily),
    ];
}
