using Bunit;
using FerretSharp.Core.Audit;
using FerretSharp.Core.Connections;
using FerretSharp.Core.Schema;
using FerretSharp.UI.Components.Schema;
using FerretSharp.UI.State;
using Microsoft.Extensions.DependencyInjection;

namespace FerretSharp.UI.Tests.Components.Schema;

/// <summary>The audit line above the columns (review 3.83.0 schema-compare-audit): it follows what changes, and what it could not read it says.</summary>
public sealed class AuditStatusLineTests : ComponentTest
{
    private static readonly TableSummary Audit = new("APP_USER", "AUDIT_KUNDEN", TableKind.Table);
    private static readonly PlSqlObjectSummary Trigger = new("APP_USER", "KUNDEN_AUDIT", PlSqlKind.Trigger, "VALID");

    private bool _enabled = true;

    /// <summary>KUNDEN with an audit table and trigger as <paramref name="template"/> makes them.</summary>
    private void Audited(AuditTemplate template)
    {
        var shape = template.TableFor(TestApp.Kunden.Ref, App.KundenDetails.Columns);
        App.Tables = [TestApp.Kunden, new TableSummary("APP_USER", shape.Table.Name, TableKind.Table)];
        App.PlSqlObjects = [Trigger];
        App.TableComment = shape.Comment;
        App.OtherDetails[shape.Table.Name] = new TableDetails(new TableSummary("APP_USER", shape.Table.Name, TableKind.Table), shape.Columns, [], [], false);
        App.TriggerColumns = template.TriggerFor(TestApp.Kunden.Ref, App.KundenDetails.Columns).Columns;
        App.PlSqlInfo = unit => new PlSqlObjectInfo(unit.Status, null, null, null, null, null, new TriggerInfo("AFTER EACH ROW", "INSERT", TestApp.Kunden.Ref, "TABLE", null, _enabled));
    }

    private async Task<(IRenderedComponent<AuditStatusLine> Line, ConnectionScope Scope)> RenderAsync(ConnectionProfile? profile = null)
    {
        var scope = await App.OpenAsync(profile ?? TestApp.Profile("Test"));
        return (Render<AuditStatusLine>(p => p.AddCascadingValue(scope.Active).AddCascadingValue(scope.Workspaces).AddCascadingValue(App.Shell).Add(c => c.Details, App.KundenDetails)), scope);
    }

    /// <summary>A33: the line kept what it had read first, whatever happened to the trigger.</summary>
    [Fact]
    public async Task It_reads_again_with_f5_and_with_a_schema_read_again()
    {
        Audited(AuditTemplates.Default);
        var (line, scope) = await RenderAsync();
        await line.WaitForAssertionAsync(() => Assert.Contains("KUNDEN_AUDIT", line.Markup));
        Assert.DoesNotContain("ausgeschaltet", line.Markup, StringComparison.Ordinal);

        _enabled = false;
        line.Render(p => p.Add(c => c.Version, 1));
        await line.WaitForAssertionAsync(() => Assert.Contains("ist ausgeschaltet", line.Markup));

        _enabled = true;
        await scope.Active.Schema!.LoadAsync(Ct);
        line.Render(p => p.Add(c => c.Version, 1)); // the shell renders after the reload, nothing else changed
        await line.WaitForAssertionAsync(() => Assert.DoesNotContain("ausgeschaltet", line.Markup));
    }

    /// <summary>A34: the line vanished, as for a table without audit.</summary>
    [Fact]
    public async Task A_read_that_failed_is_said_and_can_be_tried_again()
    {
        Audited(AuditTemplates.Default);
        var works = App.PlSqlInfo;
        App.PlSqlInfo = _ => throw new DatabaseException("ORA-01013: user requested cancel", "ORA-01013");
        var (line, _) = await RenderAsync();
        await line.WaitForAssertionAsync(() => Assert.Contains("konnten nicht gelesen werden", line.Markup));
        Assert.DoesNotContain("Audit anlegen", line.Markup, StringComparison.Ordinal);

        App.PlSqlInfo = works;
        await line.InvokeAsync(() => line.FindAll("button").Single(b => b.TextContent.Trim() == "Neu laden").ClickAsync());

        await line.WaitForAssertionAsync(() => Assert.Contains("KUNDEN_AUDIT", line.Markup));
        Assert.DoesNotContain("konnten nicht", line.Markup, StringComparison.Ordinal);
    }

    /// <summary>C3, A34: the connection's own template, and a broken one is named – never the next one down.</summary>
    [Fact]
    public async Task It_asks_for_the_template_of_its_connection()
    {
        using var folder = new FerretSharp.Testing.TestFolder();
        var file = folder.Combine("eigene.sql");
        await File.WriteAllTextAsync(file, AuditTemplates.DefaultText.Replace("AUDIT_{table}", "HISTO_{table}", StringComparison.Ordinal), Ct);
        Audited(AuditTemplates.Parse(await File.ReadAllTextAsync(file, Ct)));
        var (line, _) = await RenderAsync(TestApp.Profile("Eigene") with { AuditTemplatePath = file });
        await line.WaitForAssertionAsync(() => Assert.Contains("HISTO_KUNDEN", line.Markup));

        var (broken, _) = await RenderAsync(TestApp.Profile("Kaputt") with { AuditTemplatePath = folder.Combine("fehlt.sql") });
        await broken.WaitForAssertionAsync(() => Assert.Contains("fehlt.sql", broken.Markup));
    }

    /// <summary>Code review of R19, 6: a file on a share answered late, and the line stood until something else drew it.</summary>
    [Fact]
    public async Task It_shows_a_template_that_answers_late()
    {
        using var folder = new FerretSharp.Testing.TestFolder();
        var file = folder.Combine("spaet.sql");
        await File.WriteAllTextAsync(file, AuditTemplates.DefaultText.Replace("AUDIT_{table}", "HISTO_{table}", StringComparison.Ordinal), Ct);
        Audited(AuditTemplates.Parse(await File.ReadAllTextAsync(file, Ct)));
        var (line, _) = await RenderAsync();
        await line.WaitForAssertionAsync(() => Assert.DoesNotContain("HISTO_KUNDEN", line.Markup));

        await App.Settings.UpdateAsync(s => s with { AuditTemplatePath = file }, Ct); // what the source says now, without a render
        Services.GetRequiredService<AuditTemplateSource>().Answered();

        await line.WaitForAssertionAsync(() => Assert.Contains("HISTO_KUNDEN", line.Markup));
    }

    /// <summary>A26, A30.</summary>
    [Fact]
    public async Task It_names_values_that_arrive_cut_and_a_state_it_may_not_see()
    {
        var zone = new ColumnInfo("ZEIT", "TIMESTAMP(6) WITH TIME ZONE", null, false, null, 6, true, false, null, 9);
        App.KundenDetails = App.KundenDetails with { Columns = [.. App.KundenDetails.Columns, zone] };
        Audited(AuditTemplates.Default);
        var audit = App.OtherDetails[Audit.Name];
        App.OtherDetails[Audit.Name] = audit with { Columns = [.. audit.Columns.Select(c => c.Name == "ZEIT" ? c with { DataType = "DATE", Scale = null } : c)] };
        App.PlSqlObjects = []; // ALL_OBJECTS hides it
        var info = App.PlSqlInfo;
        App.PlSqlInfo = unit => info(unit) with { Status = "N/A" };

        var (line, _) = await RenderAsync();

        await line.WaitForAssertionAsync(() => Assert.Contains("Zustand nicht sichtbar", line.Markup));
        Assert.Contains("ZEIT kommt gekürzt an", line.Markup, StringComparison.Ordinal);
    }
}
