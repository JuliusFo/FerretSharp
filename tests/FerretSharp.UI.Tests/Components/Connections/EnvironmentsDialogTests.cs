using Bunit;
using FerretSharp.Core.Connections;
using FerretSharp.UI.Components.Connections;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FerretSharp.UI.Tests.Components.Connections;

/// <summary>
/// The environments dialog (WP-103): the built-in flags cannot be changed, and taking the flag of an own environment away
/// names the connections that lose their protection before it saves.
/// </summary>
public sealed class EnvironmentsDialogTests : ComponentTest
{
    private static readonly ConnectionEnvironment Staging = new(ConnectionKind.FromId("env-staging"), "Staging", "STG", 3, IsProduction: true);

    [Fact]
    public async Task Taking_the_flag_away_names_the_connections_and_saves_only_on_purpose()
    {
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, Staging], Ct);
        await App.Connections.SaveAsync(TestApp.Profile("ERP Staging", Staging.Kind), null, Ct);
        var closed = 0;
        var dialog = Render<EnvironmentsDialog>(p => p.Add(d => d.OnClose, () => closed++));
        var rows = dialog.FindAll("tbody tr");
        var flag = (int row) => dialog.FindAll("tbody tr")[row].QuerySelector("input[type=checkbox]")!;

        Assert.True(flag(2).HasAttribute("disabled")); // Prod: built in, fixed
        Assert.True(rows[2].ClassList.Contains("env-prod"));
        Assert.True(rows[4].ClassList.Contains("env-prod")); // own production environment: red as well
        Assert.True(dialog.Find("footer button:last-child").HasAttribute("disabled")); // nothing changed yet

        await flag(4).ChangeAsync(new ChangeEventArgs { Value = false });

        Assert.Contains("ERP Staging", dialog.Find(".settings-note.warn").TextContent, StringComparison.Ordinal);
        Assert.True(dialog.FindAll("tbody tr")[4].ClassList.Contains("env-c3"));
        var save = dialog.Find("footer button:last-child");
        Assert.Equal("Trotzdem speichern", save.TextContent.Trim());
        Assert.True(App.Connections.Profiles.Single().IsProduction); // not before the click

        await save.ClickAsync(new MouseEventArgs());

        Assert.Equal(1, closed);
        Assert.False(App.Connections.Profiles.Single().IsProduction);
    }

    /// <summary>The whole list is written: a flag set in another window meanwhile went with the next color.</summary>
    [Fact]
    public async Task A_list_another_window_changed_is_shown_again_instead_of_written_over()
    {
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, Staging with { IsProduction = false }], Ct);
        var dialog = Render<EnvironmentsDialog>();
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, Staging], Ct);
        await dialog.FindAll("tbody tr")[4].QuerySelectorAll("button.env-swatch").First(b => !b.ClassList.Contains("active")).ClickAsync(new MouseEventArgs());

        await dialog.Find("footer button:last-child").ClickAsync(new MouseEventArgs());

        Assert.True(App.Connections.Environments.All[^1].IsProduction);
        Assert.Contains("Ein anderes Fenster", dialog.Find(".settings-note.error").TextContent, StringComparison.Ordinal);
        Assert.True(dialog.FindAll("tbody tr")[4].QuerySelector("input[type=checkbox]")!.HasAttribute("checked"));

        await dialog.FindAll("tbody tr")[4].QuerySelector("input.field")!.InputAsync(new ChangeEventArgs { Value = "Abnahme" });
        await dialog.Find("footer button:last-child").ClickAsync(new MouseEventArgs()); // on the list shown now
        Assert.Equal(("Abnahme", true), (App.Connections.Environments.All[^1].Name, App.Connections.Environments.All[^1].IsProduction));
    }

    /// <summary>The connections were counted when the dialog opened: one moved there since lost its protection without being named.</summary>
    [Fact]
    public async Task A_connection_moved_to_the_environment_meanwhile_is_named_before_it_loses_its_protection()
    {
        await App.Connections.SaveEnvironmentsAsync([.. ConnectionEnvironments.Default.All, Staging], Ct);
        var dialog = Render<EnvironmentsDialog>();
        await dialog.FindAll("tbody tr")[4].QuerySelector("input[type=checkbox]")!.ChangeAsync(new ChangeEventArgs { Value = false });
        await App.Connections.SaveAsync(TestApp.Profile("ERP Staging", Staging.Kind), null, Ct);

        await dialog.Find("footer button:last-child").ClickAsync(new MouseEventArgs());

        Assert.Contains("ERP Staging", dialog.Find(".settings-note.warn").TextContent, StringComparison.Ordinal);
        Assert.True(App.Connections.Profiles.Single().IsProduction);
        await dialog.Find("footer button:last-child").ClickAsync(new MouseEventArgs()); // named: on purpose now
        Assert.False(App.Connections.Profiles.Single().IsProduction);
    }
}
