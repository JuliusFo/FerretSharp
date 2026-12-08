using FerretSharp.Core.Settings;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.Components.Pages;

/// <summary>
/// The base of a section of the settings page (review 3.76.0 structure, A19): the page's filter, the shell for the notice
/// when a setting could not be saved, and one way to change a setting – before, every section had its own copy.
/// </summary>
public abstract class SettingsSection : ComponentBase
{
    [CascadingParameter]
    public ShellState Shell { get; set; } = null!;

    [Parameter, EditorRequired]
    public SettingsFilter Filter { get; set; } = null!;

    [Inject]
    protected AppSettingsService Settings { get; set; } = null!;

    /// <inheritdoc cref="SettingsSaving.UpdateSettingsAsync"/>
    protected Task UpdateAsync(Func<AppSettings, AppSettings> change) => Shell.UpdateSettingsAsync(Settings, change);
}
