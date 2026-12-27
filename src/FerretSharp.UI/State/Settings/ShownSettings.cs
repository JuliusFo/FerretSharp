using FerretSharp.Core.Settings;

namespace FerretSharp.UI.State;

/// <summary>
/// The settings views read from the markup without following <see cref="AppSettingsService.Changed"/>: a window renders when one of them
/// changes (deep review 3.84.0 settings-keys, SK6). A new setting read that way goes in here.
/// </summary>
public sealed record ShownSettings(bool ConnectionGroup, bool DdlWithoutOwner, bool SyncAudit, bool CreateAuditTables)
{
    public static ShownSettings Of(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new ShownSettings(settings.ShowConnectionGroup, settings.DdlWithoutOwner, settings.SyncAuditInDesigner, settings.CreateAuditTables);
    }
}
