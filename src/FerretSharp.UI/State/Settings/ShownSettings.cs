using FerretSharp.Core.Settings;

namespace FerretSharp.UI.State;

/// <summary>
/// The settings views read from the markup without following <see cref="AppSettingsService.Changed"/>: a window renders when one of them
/// changes (deep review 3.84.0 settings-keys, SK6). A new setting read that way goes in here.
/// </summary>
public sealed record ShownSettings(
    bool ConnectionGroup, bool ConnectionsInBar, bool DdlWithoutOwner, bool CreateAuditTables, string? AuditTemplate, SettingsMap AuditTemplateGroups,
    LinkTarget LinkOpens)
{
    public static ShownSettings Of(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new ShownSettings(settings.ShowConnectionGroup, settings.ConnectionsInBar, settings.DdlWithoutOwner, settings.CreateAuditTables,
            settings.AuditTemplatePath, settings.AuditTemplateGroups, settings.LinkOpens);
    }
}
