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
}
