using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;
using NSubstitute;

namespace FerretSharp.UI.Tests.State;

/// <summary>WP-41: a designer change into the work clone – only one that holds the linked project, written once.</summary>
public sealed class ProjectCodeChangeTests : IDisposable
{
    private const string Owner = "APP";

    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static readonly TableDetails Kunden = new(new TableSummary(Owner, "KUNDEN", TableKind.Table),
        [
            new("KUNDE_ID", "NUMBER", null, false, 10, 0, false, false, null, 1),
            new("EMAIL", "VARCHAR2", 200, true, null, null, true, false, null, 2),
        ],
        ["KUNDE_ID"], [], false);

    private static readonly ModelExport Model = new(ModelExport.CurrentFormatVersion, "8.0.0", "Shop.Ctx", "options", null,
    [
        new EntityExport("Kunde", "Shop.Kunde", false, null, "KUNDEN", null, null, null,
            [new("KundeId", "int", false, false, "KUNDE_ID", null, null, null, false, null), new("Email", "string", true, false, "EMAIL", null, null, null, false, null)],
            ["KundeId"], [], "Kunden"),
    ]);

    private static async Task<ClrModelMapping> MappingAsync()
    {
        var reader = Substitute.For<ISchemaReader>();
        reader.GetTablesAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyList<TableSummary>)[Kunden.Table]);
        reader.GetSynonymTargetsAsync(Owner, Arg.Any<CancellationToken>()).Returns(SynonymTargets.None);
        reader.GetForeignKeysAsync(Arg.Is<IReadOnlyList<string>>(o => o.Contains(Owner)), Arg.Any<CancellationToken>()).Returns((IReadOnlyList<ForeignKeyInfo>)[]);
        reader.GetColumnsAsync(Owner, Arg.Any<CancellationToken>()).Returns((IReadOnlyDictionary<string, IReadOnlyList<ColumnInfo>>)
            new Dictionary<string, IReadOnlyList<ColumnInfo>> { ["KUNDEN"] = Kunden.Columns });
        var schema = new SchemaCache(reader, Owner);
        await schema.LoadAsync(TestContext.Current.CancellationToken);
        return await ClrModelMapping.BuildAsync(Model, schema, TestContext.Current.CancellationToken);
    }

    /// <summary>A clone with a Git HEAD and the project at src/Shop.Data, its entity class beside it.</summary>
    private string Clone(string name, bool withProject = true)
    {
        var root = Directory.CreateDirectory(_folder.Combine(name)).FullName;
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/feature/x");
        if (withProject)
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "Shop.Data"));
            File.WriteAllText(Path.Combine(root, "src", "Shop.Data", "Shop.Data.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(root, "src", "Shop.Data", "Kunde.cs"),
                "namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n    public string? Email { get; set; }\n}\n");
        }

        return root;
    }

    private static CodeChangeRequest DropEmail()
    {
        var draft = TableDraft.Of(Kunden);
        return CodeChangeRequest.ForTable.OfDraft(Kunden, draft with { Columns = [.. draft.Columns.Select(c => c.Original == "EMAIL" ? c with { Dropped = true } : c)] });
    }

    [Fact]
    public async Task Without_a_work_clone_or_with_one_that_lacks_the_linked_project_nothing_is_planned()
    {
        var mapping = await MappingAsync();
        var link = new ClrProjectLink(Path.Combine(Clone("linked"), "src", "Shop.Data", "Shop.Data.csproj"));

        var none = new ProjectCodeChange(mapping, link, null, [], DropEmail());
        await none.PlanAsync(TestContext.Current.CancellationToken);
        var other = new ProjectCodeChange(mapping, link, Clone("other", withProject: false), [], DropEmail());
        await other.PlanAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CodeChangeStage.NoWorkClone, none.Stage);
        Assert.Equal((CodeChangeStage.WorkCloneDoesNotFit, WorkCloneFit.ProjectMissing), (other.Stage, other.Fit));
        Assert.Null(other.Plan);
        Assert.False(other.CanWrite);
    }

    /// <summary>
    /// Review WP-41, M6: after a run that stopped halfway the tab kept nothing, a second run dropped the first one not written.
    /// Now the table before the first run not written, compared with the database's columns when shown; renames chained.
    /// </summary>
    [Fact]
    public void Runs_before_writing_come_together_against_the_tables_columns_and_a_written_one_starts_anew()
    {
        var first = TableDraft.Of(Kunden) with
        {
            Columns = [.. TableDraft.Of(Kunden).Columns.Select(c => c.Original == "EMAIL" ? c with { Column = c.Column with { Name = "MAIL" } } : c),
                new ColumnDraft(null, new ColumnInfo("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 3))],
        };
        var afterFirst = Kunden with
        {
            Columns = [Kunden.Columns[0], Kunden.Columns[1] with { Name = "MAIL" }, new ColumnInfo("RABATT", "NUMBER", null, false, 5, 2, true, false, null, 3)],
        };
        var second = TableDraft.Of(afterFirst) with
        {
            Columns = [.. TableDraft.Of(afterFirst).Columns.Select(c => c.Original == "MAIL" ? c with { Column = c.Column with { Name = "E_MAIL", Length = 300 } } : c)],
        };
        // The second run stopped after the rename: the length did not change.
        IReadOnlyList<ColumnInfo> database = [afterFirst.Columns[0], afterFirst.Columns[1] with { Name = "E_MAIL" }, afterFirst.Columns[2]];

        var kept = CodeChangeRequest.ForTable.AfterRun(CodeChangeRequest.ForTable.AfterRun(null, Kunden, first), afterFirst, second);
        var changes = (kept with { After = database }).Changes;

        Assert.Same(Kunden, kept.Before);
        Assert.Equal([(ColumnChangeKind.Renamed, "EMAIL", "E_MAIL"), (ColumnChangeKind.Added, "RABATT", "RABATT")], changes.Select(c => (c.Kind, c.Column, c.After!.Name)));
        Assert.Same(afterFirst, CodeChangeRequest.ForTable.AfterRun(kept with { Written = true }, afterFirst, second).Before);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GW-8: EMAIL → MAIL with a new EMAIL, then that one renamed: the second rename replaced the
    /// first, the property read the wrong column. If the first rename never ran, the second one is EMAIL's.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_column_that_took_a_renamed_ones_name_keeps_its_own_rename(bool ran)
    {
        static TableDraft Renamed(TableDetails table, string from, string to) => TableDraft.Of(table) with
        {
            Columns = [.. TableDraft.Of(table).Columns.Select(c => c.Original == from ? c with { Column = c.Column with { Name = to } } : c)],
        };
        var email = Kunden.Columns[1];
        var afterFirst = Kunden with { Columns = ran ? [Kunden.Columns[0], email with { Name = "MAIL" }, email with { Length = 20, Position = 3 }] : Kunden.Columns };
        IReadOnlyList<ColumnInfo> database = [.. afterFirst.Columns.Select(c => c.Name == "EMAIL" ? c with { Name = "KONTAKT" } : c)];

        var kept = CodeChangeRequest.ForTable.AfterRun(CodeChangeRequest.ForTable.AfterRun(null, Kunden, Renamed(Kunden, "EMAIL", "MAIL")), afterFirst, Renamed(afterFirst, "EMAIL", "KONTAKT"));
        var changes = (kept with { After = database }).Changes;

        Assert.Equal(ran ? [(ColumnChangeKind.Renamed, "EMAIL", "MAIL"), (ColumnChangeKind.Added, "KONTAKT", "KONTAKT")] : [(ColumnChangeKind.Renamed, "EMAIL", "KONTAKT")],
            changes.Select(c => (c.Kind, c.Column, c.After!.Name)));
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GW-9: the target was checked only when planning. The work clone switched to another branch, or
    /// linked by a connection meanwhile, got the change of a preview that said otherwise.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_work_clone_that_changed_since_the_preview_is_not_written_but_shown_anew(bool linkedNow)
    {
        var mapping = await MappingAsync();
        var link = new ClrProjectLink(Path.Combine(Clone("linked"), "src", "Shop.Data", "Shop.Data.csproj"));
        var work = Clone("work");
        var file = Path.Combine(work, "src", "Shop.Data", "Kunde.cs");
        var change = new ProjectCodeChange(mapping, link, work, [link.ProjectFile], DropEmail());
        await change.PlanAsync(TestContext.Current.CancellationToken);
        if (!linkedNow)
        {
            File.WriteAllText(Path.Combine(work, ".git", "HEAD"), "ref: refs/heads/dev");
        }

        IReadOnlyList<string> linked = [link.ProjectFile, .. linkedNow ? [Path.Combine(work, "src", "Shop.Data", "Shop.Data.csproj")] : Array.Empty<string>()];
        await change.WriteAsync(TestContext.Current.CancellationToken, linked);

        Assert.True(change.TargetChanged);
        Assert.Null(change.Results);
        Assert.Contains("Email", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Equal((linkedNow ? CodeChangeStage.WorkCloneIsLinked : CodeChangeStage.Planned, linkedNow ? null : "dev"), (change.Stage, change.Target?.Branch));

        await change.WriteAsync(TestContext.Current.CancellationToken, linked); // looked at again: written, unless it is linked

        Assert.Equal(linkedNow, File.ReadAllText(file).Contains("Email", StringComparison.Ordinal));
        Assert.Equal(linkedNow, change.TargetChanged);
    }

    /// <summary>
    /// WP-119: a new INVISIBLE column the application need not know is nothing to write – neither the preview nor the bar after the
    /// run shows for it, and it does not hide the drift's.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_new_invisible_column_concerns_the_project_only_if_an_insert_needs_it(bool nullable, bool concerns)
    {
        var added = new ColumnInfo("INTERN", "NUMBER", null, false, 5, 0, nullable, false, null, 3, IsInvisible: true);

        var preview = CodeChangeRequest.ForTable.OfDraft(Kunden, TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, added)] });

        Assert.Equal(concerns, preview.HasChanges);
        Assert.Equal(concerns, preview.ChangesColumns([.. Kunden.Columns, added]));
    }

    /// <summary>Review WP-41, M1: the linked clone chosen as work clone was written into – it fits its own project.</summary>
    [Fact]
    public async Task The_linked_clone_of_a_connection_as_work_clone_is_refused_also_when_another_connection_links_it()
    {
        var mapping = await MappingAsync();
        var linked = Clone("linked");
        var otherConnection = Path.Combine(linked, "src", "Shop.Data", "Shop.Data.csproj");
        var link = new ClrProjectLink(Path.Combine(Clone("own"), "src", "Shop.Data", "Shop.Data.csproj"));

        var itself = new ProjectCodeChange(mapping, new ClrProjectLink(otherConnection), linked, [], DropEmail());
        await itself.PlanAsync(TestContext.Current.CancellationToken);
        var ofAnother = new ProjectCodeChange(mapping, link, linked, [otherConnection], DropEmail());
        await ofAnother.PlanAsync(TestContext.Current.CancellationToken);

        Assert.Equal((CodeChangeStage.WorkCloneIsLinked, CodeChangeStage.WorkCloneIsLinked), (itself.Stage, ofAnother.Stage));
        Assert.False(itself.CanWrite || ofAnother.CanWrite);
        Assert.Contains("Email", File.ReadAllText(Path.Combine(linked, "src", "Shop.Data", "Kunde.cs")), StringComparison.Ordinal);
    }

    /// <summary>Deep review 3.84.0 code-write, GG5: under another name (a junction) the linked clone was no linked clone.</summary>
    [Fact]
    public void The_linked_clone_is_recognized_through_a_junction()
    {
        var linked = Clone("linked");
        Directory.CreateDirectory(_folder.Combine("elsewhere"));
        TestFolder.Junction(_folder.Combine("elsewhere", "joined"), _folder.Path);

        Assert.True(ProjectCodeChange.IsLinkedClone(_folder.Combine("elsewhere", "joined", "linked"), [Path.Combine(linked, "src", "Shop.Data", "Shop.Data.csproj")]));
        Assert.False(ProjectCodeChange.IsLinkedClone(Clone("work"), [Path.Combine(linked, "src", "Shop.Data", "Shop.Data.csproj")]));
    }

    [Fact]
    public async Task A_planned_change_is_written_into_the_work_clone_once_never_into_the_linked_clone()
    {
        var mapping = await MappingAsync();
        var linked = Clone("linked");
        var link = new ClrProjectLink(Path.Combine(linked, "src", "Shop.Data", "Shop.Data.csproj"));
        var work = Clone("work");
        var change = new ProjectCodeChange(mapping, link, work, [link.ProjectFile], DropEmail());

        await change.PlanAsync(TestContext.Current.CancellationToken);
        Assert.True(change.CanWrite, string.Join("\n", change.Plan?.Problems ?? []));
        await change.WriteAsync(TestContext.Current.CancellationToken);
        await change.WriteAsync(TestContext.Current.CancellationToken); // a second click does nothing

        Assert.Equal(CodeChangeStage.Written, change.Stage);
        Assert.Equal([FileWriteOutcome.Written], change.Results!.Select(r => r.Outcome));
        Assert.Equal("namespace Shop;\n\npublic class Kunde\n{\n    public int KundeId { get; set; }\n}\n", File.ReadAllText(Path.Combine(work, "src", "Shop.Data", "Kunde.cs")));
        Assert.Contains("Email", File.ReadAllText(Path.Combine(linked, "src", "Shop.Data", "Kunde.cs")), StringComparison.Ordinal);
        Assert.False(change.CanWrite);
    }

    /// <summary>
    /// GD9: before the run the foreign key of a new column is the draft's, after it the schema's – either gives the property the type
    /// of the key.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_foreign_key_of_a_new_column_reaches_the_plan_before_and_after_the_run(bool drafted)
    {
        var column = new ColumnInfo("WERBER_ID", "NUMBER", null, false, 10, 0, true, false, null, 3);
        var key = new ConstraintDraft("FK_WERBER", ConstraintType.ForeignKey, ["WERBER_ID"], References: Kunden.Table.Ref, ReferencedColumns: ["KUNDE_ID"]);
        var draft = TableDraft.Of(Kunden) with { Columns = [.. TableDraft.Of(Kunden).Columns, new ColumnDraft(null, column)], AddedConstraints = [key] };
        var request = drafted ? CodeChangeRequest.ForTable.OfDraft(Kunden, draft) : CodeChangeRequest.ForTable.AfterRun(null, Kunden, draft) with { After = [.. Kunden.Columns, column] };
        var link = new ClrProjectLink(Path.Combine(Clone("linked"), "src", "Shop.Data", "Shop.Data.csproj"));
        var change = new ProjectCodeChange(await MappingAsync(), link, Clone("work"), [link.ProjectFile], request)
        {
            Outgoing = drafted ? [] : [new ForeignKeyInfo("FK_WERBER", Kunden.Table.Ref, ["WERBER_ID"], Kunden.Table.Ref, ["KUNDE_ID"], FkSource.Declared)],
        };

        await change.PlanAsync(TestContext.Current.CancellationToken);

        Assert.Contains("public int? WerberId { get; set; }", Assert.Single(change.Plan!.Files).NewText, StringComparison.Ordinal);
    }
}
