using Bunit;
using FerretSharp.Core.Ddl;
using FerretSharp.UI.Components.Ddl;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace FerretSharp.UI.Tests.Components.Ddl;

/// <summary>
/// "Without owner" above the table designer's script (small-designer-script-without-owner): it takes the table's schema out
/// of what is shown, copied and saved – never out of what opens in the SQL editor, which runs on this connection – and says
/// when the script still names it without quotes (an audit trigger from its template).
/// </summary>
public sealed class DdlDraftPanelTests : ComponentTest
{
    private readonly IFileSaveService _files = Substitute.For<IFileSaveService>();

    public DdlDraftPanelTests() => Services.AddSingleton(_files);

    private static readonly DdlStep AddColumn = new("KUNDEN", DdlStepKind.AddColumn, """ALTER TABLE "APP"."KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE))""");

    private static readonly DdlStep AuditTrigger = new("KUNDEN_AUDIT", DdlStepKind.PlSqlObject,
        "CREATE OR REPLACE TRIGGER APP.KUNDEN_AUDIT AFTER INSERT ON APP.KUNDEN FOR EACH ROW\nBEGIN\n  NULL;\nEND;");

    private async Task<IRenderedComponent<DdlDraftPanel>> RenderAsync(params DdlStep[] steps)
    {
        var scope = await App.OpenAsync(TestApp.Profile("Test"));
        return Render<DdlDraftPanel>(p => p
            .AddCascadingValue(scope.Active)
            .AddCascadingValue(scope.Workspaces)
            .AddCascadingValue(App.Shell)
            .AddCascadingValue(App.Lifecycle)
            .Add(c => c.WorkspaceId, scope.Workspaces.Active!.Id)
            .Add(c => c.Steps, steps)
            .Add(c => c.Owner, "APP")
            .Add(c => c.FileName, "KUNDEN.sql"));
    }

    private static Task ClickAsync(IRenderedComponent<DdlDraftPanel> panel, string text) =>
        panel.FindAll("button").Single(b => b.TextContent.Trim() == text).ClickAsync();

    [Fact]
    public async Task The_switch_leaves_the_owner_out_of_the_script_and_the_file_but_not_out_of_the_sql_editor()
    {
        var panel = await RenderAsync(AddColumn);
        Assert.Contains("\"APP\".\"KUNDEN\"", panel.Find("pre.ddl-script").TextContent);

        await ClickAsync(panel, "Ohne Owner");

        Assert.True(App.Settings.Current.DdlWithoutOwner);
        panel.WaitForAssertion(() => Assert.Equal("""ALTER TABLE "KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE));""", panel.Find("pre.ddl-script").TextContent));
        Assert.Equal("true", panel.Find(".ddl-script-head button").GetAttribute("aria-pressed"));

        await ClickAsync(panel, "Speichern …");
        await _files.Received(1).SaveTextAsync("KUNDEN.sql", Arg.Any<string>(), "ALTER TABLE \"KUNDEN\" ADD (\"NOTIZ\" VARCHAR2(200 BYTE));\n", false, Arg.Any<string?>());

        await ClickAsync(panel, "Im SQL-Editor öffnen");
        Assert.Equal("""ALTER TABLE "APP"."KUNDEN" ADD ("NOTIZ" VARCHAR2(200 BYTE));""", Assert.IsType<SqlTab>(App.Shell.ActiveTab).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_owner_left_unquoted_is_pointed_out_only_without_owner(bool without)
    {
        await App.Settings.UpdateAsync(s => s with { DdlWithoutOwner = without }, Ct);

        var panel = await RenderAsync(AddColumn, AuditTrigger);

        Assert.Equal(without ? 1 : 0, panel.FindAll(".ddl-owner-remains").Count);
    }
}
