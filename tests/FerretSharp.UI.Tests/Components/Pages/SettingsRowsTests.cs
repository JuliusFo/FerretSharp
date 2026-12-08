using Bunit;
using FerretSharp.Core;
using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Display;
using FerretSharp.Core.Scripts;
using FerretSharp.Core.Settings;
using FerretSharp.Testing;
using FerretSharp.UI.Components.Pages;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Pages;

/// <summary>
/// Review 3.76.0 structure, A19: the rows of the settings page take label and hint from the catalog the search reads. Each
/// setting shows in its section once – a row the catalog lists but the page lost, or one shown twice, fails here.
/// </summary>
public sealed class SettingsRowsTests : ComponentTest
{
    private readonly TestFolder _folder = new();

    public SettingsRowsTests()
    {
        var updater = Substitute.For<IAppUpdater>();
        updater.IsInstalled.Returns(true); // "Check at start" and its interval show only for an installed FerretSharp
        Services.AddSingleton(new UpdateState(updater, App.Settings, new ExitGuard(), NullLogger<UpdateState>.Instance));
        Services.AddSingleton(Substitute.For<IThemeService>());
        var protocol = Substitute.For<IProtocolRegistration>();
        protocol.OwnProgram.Returns(Path.Combine(_folder.Combine("app"), "FerretSharp.exe"));
        protocol.RegisteredProgram.Returns((string?)null);
        Services.AddSingleton(protocol);
        Services.AddSingleton(Substitute.For<IFileOpenService>());
        Services.AddSingleton(new AppPaths(_folder.Combine("data")));
        Services.AddSingleton(new ScriptLibrary(App.Settings, _folder.Combine("scripts"), watch: false));
        Services.AddSingleton(new ReportExceptionSource(App.Settings, _folder.Combine("report-exceptions.json")));
        Services.AddSingleton(new DisplayColumnSource(App.Settings, _folder.Combine("display-columns.json"), watch: false));
    }

    /// <summary>
    /// Each section by a click in the list: the page keeps the section it shows for the next visit in a static field, which
    /// other tests of the page set at the same time (<c>SettingsPageTests</c>).
    /// </summary>
    [Fact]
    public async Task Every_setting_shows_once_with_the_catalogs_label()
    {
        var page = Render<SettingsPage>(p => p.AddCascadingValue(App.Shell));
        var shown = new List<string>();
        foreach (var (_, label) in SettingsCatalog.Parts.Where(p => p.Part != SettingsPart.Shortcuts))
        {
            await page.FindAll(".settings-nav-item").Single(b => b.TextContent.Trim() == label).ClickAsync(new());
            foreach (var row in page.FindAll(".settings-row[data-key]"))
            {
                var key = Enum.Parse<SettingKey>(row.GetAttribute("data-key")!);
                Assert.Equal(SettingsCatalog.Of(key).Label, row.QuerySelector(".settings-label > span")!.TextContent);
                shown.Add(key.ToString());
            }
        }

        Assert.Equal(Enum.GetNames<SettingKey>().Order(StringComparer.Ordinal), shown.Order(StringComparer.Ordinal));
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            _folder.Dispose();
        }
    }
}
