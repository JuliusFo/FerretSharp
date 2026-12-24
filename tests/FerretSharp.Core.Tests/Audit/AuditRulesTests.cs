using FerretSharp.Core.Audit;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Tests.Audit;

/// <summary>
/// When an audit is right (review 3.83.0 schema-compare-audit): "up to date" never with a trigger that makes DML fail or cuts
/// values, a plan that keeps the history, a trigger that is one statement of the template. Measured against Oracle 23.
/// </summary>
public sealed class AuditRulesTests
{
    private static readonly TableRef Kunde = new("APP", "KUNDE");
    private static readonly AuditTemplate Company = AuditTemplates.Parse(AuditTemplateTests.CompanyTemplate);

    private static ColumnInfo Column(string name, string type = "NUMBER", int? length = null, bool nullable = true, int position = 1, int? scale = null, bool isVirtual = false) =>
        new(name, type, length, false, null, scale, nullable, IsIdentity: false, Default: isVirtual ? "1" : null, Position: position, Comment: null, IsVirtual: isVirtual);

    private static TableDetails Table(string name, IReadOnlyList<ColumnInfo> columns) => new(new TableSummary("APP", name, TableKind.Table), columns, [], [], false);

    private static AuditState StateOf(AuditTemplate template, TableRef table, IReadOnlyList<ColumnInfo> columns, Func<ColumnInfo, ColumnInfo>? change = null)
    {
        var shape = template.TableFor(table, columns);
        return new(Table(shape.Table.Name, shape.Columns.Select(change ?? (c => c)).ToList()), new AuditTriggerState(table, true, true, template.TriggerFor(table, columns).Columns), shape.Comment);
    }

    [Fact]
    public void Two_columns_of_one_name_while_typing_are_a_problem_not_an_exception()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false), Column("STATUS", position: 2)];
        var plan = AuditPlanner.Plan(Company, Kunde, [.. columns, Column("STATUS", position: 3)], StateOf(Company, Kunde, columns), DataFacts.None);
        Assert.NotEmpty(plan.Problems);
    }

    [Fact]
    public void The_status_of_a_table_with_a_column_of_the_template_does_not_throw()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false)];
        var status = AuditStatus.Of(Company, Kunde, [.. columns, Column("AUDIT_USER", "VARCHAR2", 30, position: 2)], StateOf(Company, Kunde, columns));
        Assert.Equal(AuditHealth.Outdated, status.Health);
    }

    [Fact]
    public void A_mandatory_audit_column_nobody_fills_is_not_up_to_date()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false)];
        var state = StateOf(AuditTemplates.Default, Kunde, columns, c => c.Name == "AUDIT_ID" ? c with { IsIdentity = false, Nullable = false } : c);
        Assert.Equal(AuditHealth.Outdated, AuditStatus.Of(AuditTemplates.Default, Kunde, columns, state).Health);
    }

    [Fact]
    public void A_rename_in_the_table_never_renames_a_column_of_the_template()
    {
        IReadOnlyList<ColumnInfo> before = [Column("ID", nullable: false)];
        var plan = AuditPlanner.Plan(Company, Kunde, [.. before, Column("BENUTZER", "VARCHAR2", 30, position: 2)], StateOf(Company, Kunde, before), DataFacts.None,
            new Dictionary<string, string> { ["AUDIT_USER"] = "BENUTZER" });
        Assert.DoesNotContain(plan.Steps, s => s.Kind == DdlStepKind.RenameColumn);
    }

    [Fact]
    public void Values_cut_off_are_said_by_the_status()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false), Column("W", "TIMESTAMP(6) WITH TIME ZONE", position: 2, scale: 6)];
        var status = AuditStatus.Of(Company, Kunde, columns, StateOf(Company, Kunde, columns, c => c.Name == "W" ? c with { DataType = "DATE", Scale = null } : c));
        Assert.Equal(("W", AuditHealth.UpToDate), (Assert.Single(status.Losses).Column, status.Health));
    }

    [Theory]
    [InlineData("ADRESSE")]
    [InlineData("KUNDE")]
    public void The_audit_table_grows_before_its_table(string name)
    {
        var table = new TableRef("APP", name);
        IReadOnlyList<ColumnInfo> before = [Column("ID", nullable: false), Column("NAME", "VARCHAR2", 80, position: 2)];
        IReadOnlyList<ColumnInfo> after = [before[0], before[1] with { Length = 200 }];
        var draft = new TableDraft([new ColumnDraft("ID", after[0]), new ColumnDraft("NAME", after[1])]);
        var plan = AuditPlanner.Combine(TableDesign.Plan(DesignContext.Of(Table(name, before)), draft, DataFacts.None),
            AuditPlanner.Plan(Company, table, after, StateOf(Company, table, before), DataFacts.None));
        Assert.Equal(["AUDIT_" + name, name], plan.Steps.Where(s => s.Kind == DdlStepKind.ModifyType).Select(s => s.Object));
    }

    [Fact]
    public void A_template_with_referencing_can_be_up_to_date()
    {
        var text = AuditTemplates.DefaultText.Replace("FOR EACH ROW", "REFERENCING NEW AS n OLD AS o FOR EACH ROW", StringComparison.Ordinal)
            .Replace(":new.", ":n.", StringComparison.Ordinal).Replace(":old.", ":o.", StringComparison.Ordinal);
        Assert.Equal(["ID", "NAME"], AuditTemplates.Parse(text).TriggerFor(Kunde, [Column("ID"), Column("NAME", "VARCHAR2", 80, position: 2)]).Columns);

        // The mark in the separator, a column in UPDATE OF, one the template names itself; not one only in a list.
        const string sql = "CREATE TRIGGER A.T AFTER UPDATE OF ID, \"Name\" OR INSERT ON A.X FOR EACH ROW WHEN (new.W > 0) BEGIN f(:new.A, :old.B); INSERT INTO y (C) VALUES (':new.D'); END;";
        Assert.Equal(["A", "B", "ID", "Name"], TriggerDdl.ColumnsOf(sql).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_virtual_audit_column_the_trigger_writes_is_a_problem()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false), Column("V", position: 2)];
        var status = AuditStatus.Of(Company, Kunde, columns, StateOf(Company, Kunde, columns, c => c.Name == "V" ? c with { IsVirtual = true, Default = "1" } : c));
        Assert.Equal(AuditHealth.Outdated, status.Health);
    }

    [Fact]
    public void A_table_name_with_a_line_break_or_quote_is_a_problem_of_the_trigger()
    {
        var template = AuditTemplates.Parse(AuditTemplates.DefaultText.Replace("BEGIN", "BEGIN\n  -- writes for {table}", StringComparison.Ordinal));
        Assert.NotEmpty(template.TriggerFor(new TableRef("APP", "X\nDELETE FROM Y; --"), [Column("ID")]).Problems);
    }

    [Fact]
    public void A_table_named_enable_still_gets_its_trigger_disabled_first() =>
        Assert.NotNull(TriggerDdl.WithDisable(AuditTemplates.Default.TriggerFor(new TableRef("APP", "ENABLE"), [Column("ID")]).Sql));

    [Theory]
    [InlineData("CREATE TRIGGER t AFTER UPDATE OF enable, disable ON x FOR EACH ROW BEGIN NULL; END;", "CREATE TRIGGER t AFTER UPDATE OF enable, disable ON x FOR EACH ROW DISABLE BEGIN NULL; END;")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON call REFERENCING NEW AS begin FOLLOWS declare BEGIN NULL; END;", "CREATE TRIGGER t AFTER INSERT ON call REFERENCING NEW AS begin FOLLOWS declare DISABLE BEGIN NULL; END;")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON x ENABLE BEGIN NULL; END;", null)]
    public void Names_in_the_head_of_a_trigger_are_not_its_words(string sql, string? disabled) => Assert.Equal(disabled, TriggerDdl.WithDisable(sql));

    /// <summary>A2: a default of the template the existing column lacks can be given to it; the trigger leaves the column out.</summary>
    [Fact]
    public void A_missing_default_of_the_template_is_added()
    {
        var template = AuditTemplates.Parse(AuditTemplates.DefaultText.Replace("AUDIT_SID   NUMBER        NOT NULL", "AUDIT_SID   NUMBER        NOT NULL -- Session\nHOST VARCHAR2(30) DEFAULT 'x' NOT NULL", StringComparison.Ordinal));
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false)];
        var state = StateOf(template, Kunde, columns, c => c.Name == "HOST" ? c with { Default = null } : c);

        var plan = AuditPlanner.Plan(template, Kunde, columns, state, DataFacts.None);

        Assert.Empty(plan.Problems);
        Assert.Equal("ALTER TABLE \"APP\".\"AUDIT_KUNDE\" MODIFY (\"HOST\" DEFAULT 'x')", plan.Steps[0].Sql);
        Assert.Equal(AuditChangeKind.Default, Assert.Single(AuditStatus.Of(template, Kunde, columns, state).Changes).Kind);
    }

    /// <summary>C5: only the template got a column; the trigger must fill it.</summary>
    [Fact]
    public void A_new_column_of_the_template_rewrites_the_trigger()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false)];
        var state = StateOf(Company, Kunde, columns);
        var without = state with { AuditTable = Table("AUDIT_KUNDE", state.AuditTable!.Columns.Where(c => c.Name != "AUDIT_SID").ToList()) };

        Assert.Equal([DdlStepKind.AddColumn, DdlStepKind.Comment, DdlStepKind.PlSqlObject], AuditPlanner.Plan(Company, Kunde, columns, without, DataFacts.None).Steps.Select(s => s.Kind));
    }

    /// <summary>C4: the status, not only the plan, knows a trigger that does not fire, one on another table, one not visible.</summary>
    [Fact]
    public void The_status_says_what_keeps_the_trigger_from_auditing()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false)];
        var good = StateOf(Company, Kunde, columns);
        AuditStatus Of(AuditTriggerState trigger) => AuditStatus.Of(Company, Kunde, columns, good with { Trigger = trigger });

        Assert.Equal((AuditHealth.Outdated, "Trigger KUNDE_AUDIT ist ausgeschaltet"), (Of(good.Trigger! with { Enabled = false }).Health, Of(good.Trigger! with { Enabled = false }).Reasons[0]));
        Assert.Contains("APP.ORT", Of(good.Trigger! with { Table = new TableRef("APP", "ORT") }).Reasons[0], StringComparison.Ordinal);
        Assert.Equal(AuditHealth.Unknown, Of(new AuditTriggerState(Kunde, true, true, []) { StateHidden = true }).Health); // not "missing", not "up to date" (A30)
        Assert.Equal(AuditHealth.Outdated, Of(new AuditTriggerState(Kunde, true, false, []) { StateHidden = true }).Health); // that it is off can be seen
    }

    /// <summary>A48: a key of the audit table on the base key kept everything else from being brought up to date (ORA-01451).</summary>
    [Fact]
    public void Not_null_of_a_mandatory_column_stays_so_a_key_of_the_audit_table_does_not_block_the_plan()
    {
        IReadOnlyList<ColumnInfo> before = [Column("ID", nullable: false)];
        var state = StateOf(AuditTemplates.Default, Kunde, before, c => c.Name == "ID" ? c with { Nullable = false } : c);
        state = state with { AuditTable = state.AuditTable! with { PrimaryKey = ["ID", "AUDIT_ID"] } };

        var plan = AuditPlanner.Plan(AuditTemplates.Default, Kunde, [.. before, Column("FAX", "VARCHAR2", 30, position: 2)], state, DataFacts.None);

        Assert.Empty(plan.Problems);
        Assert.Equal([DdlStepKind.AddColumn, DdlStepKind.PlSqlObject], plan.Steps.Select(s => s.Kind));
    }

    /// <summary>
    /// Code review of R19, 3: NOT NULL stayed on every column mandatory in the table, and the line said "up to date" – a trigger that
    /// writes only the key for a delete then made every DELETE fail (ORA-01400, measured).
    /// </summary>
    [Fact]
    public void Not_null_goes_from_a_column_that_is_no_key_of_the_audit_table()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", nullable: false), Column("NAME", "VARCHAR2", 80, nullable: false, position: 2)];
        var state = StateOf(AuditTemplates.Default, Kunde, columns, c => c.Name is "ID" or "NAME" ? c with { Nullable = false } : c);
        state = state with { AuditTable = state.AuditTable! with { PrimaryKey = ["ID", "AUDIT_ID"] } };

        Assert.Equal(AuditHealth.Outdated, AuditStatus.Of(AuditTemplates.Default, Kunde, columns, state).Health);
        var step = Assert.Single(AuditPlanner.Plan(AuditTemplates.Default, Kunde, columns, state, DataFacts.None).Steps);
        Assert.Equal((DdlStepKind.ModifyNull, true), (step.Kind, step.Sql.Contains("\"NAME\" NULL", StringComparison.Ordinal)));
    }

    /// <summary>A29: equal to &lt;&gt;, but another value: two zones of an instant, letters under NLS_COMP=LINGUISTIC.</summary>
    [Fact]
    public void The_built_in_trigger_looks_at_zones_and_letters_apart()
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID"), Column("W", "TIMESTAMP(6) WITH TIME ZONE", position: 2), Column("N", "VARCHAR2", 20, position: 3), Column("L", "VARCHAR2", 32767, position: 4)];
        var trigger = AuditTemplates.Default.TriggerFor(Kunde, columns);

        Assert.Contains("OR UPDATING('W')", trigger.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(":new.W <> :old.W", trigger.Sql, StringComparison.Ordinal);
        Assert.Contains("OR NLSSORT(:new.N, 'NLS_SORT=BINARY') <> NLSSORT(:old.N, 'NLS_SORT=BINARY')", trigger.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NLSSORT(:new.L", trigger.Sql, StringComparison.Ordinal); // beyond what NLSSORT returns
        Assert.Contains(":new.W <> :old.W", Company.TriggerFor(Kunde, columns).Sql, StringComparison.Ordinal); // no other loop there would see it
        Assert.Empty(trigger.Problems);
    }

    /// <summary>A32, C10: a name in a literal of the template.</summary>
    [Fact]
    public void A_quote_in_a_name_never_ends_a_literal_of_the_template()
    {
        var table = new TableRef("APP", "O'NEIL");
        AuditTemplate With(string literal) => AuditTemplates.Parse(AuditTemplates.DefaultText.Replace("BEGIN", $"BEGIN\n  log('{literal}');", StringComparison.Ordinal));

        Assert.Contains("{table_name}", Assert.Single(With("{table}").TriggerFor(table, [Column("ID")]).Problems), StringComparison.Ordinal);
        Assert.Empty(With("{table}").TriggerFor(Kunde, [Column("ID")]).Problems);
        var fine = With("{table_name}").TriggerFor(table, [Column("ID"), Column("D'OR", "CLOB", position: 2)]);
        Assert.Empty(fine.Problems);
        Assert.Contains("log('O''NEIL')", fine.Sql, StringComparison.Ordinal);
        Assert.Contains("UPDATING('D''OR')", fine.Sql, StringComparison.Ordinal);
    }

    /// <summary>A45: decided by the user – such a template is refused as a whole.</summary>
    [Theory]
    [InlineData("FOR EACH ROW", "FOR EACH ROW\nENABLE", "ENABLE")]
    [InlineData("ON {table}", "ON KUNDEN", "KUNDEN")]
    public void A_template_that_switches_its_trigger_on_or_names_a_table_is_refused(string from, string to, string named)
    {
        var error = Assert.Throws<AuditTemplateException>(() => AuditTemplates.Parse(AuditTemplates.DefaultText.Replace(from, to, StringComparison.Ordinal)));
        Assert.Contains(named, Assert.Single(error.Errors).ToString(), StringComparison.Ordinal);
    }

    /// <summary>A46: an SQL dump chosen by mistake: an error for each line, and minutes for its placeholders.</summary>
    [Fact]
    public void A_wrong_file_gives_a_few_errors_at_once()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var error = Assert.Throws<AuditTemplateException>(() => AuditTemplates.Parse(string.Join("\n", Enumerable.Repeat("INSERT INTO T VALUES (1);", 50_000))));
        Assert.Equal(50, error.Errors.Count);
        AuditTemplates.Parse(AuditTemplates.DefaultText.Replace("BEGIN", "BEGIN\n" + string.Concat(Enumerable.Repeat("  f({table});\n", 10_000)), StringComparison.Ordinal));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Fact]
    public void An_object_type_named_like_a_timestamp_is_not_compared() =>
        Assert.Equal([false, true, true, false], new[] { "TIMESTAMP_T", "TIMESTAMP(6)", "INTERVAL DAY(2) TO SECOND(6)", "INTERVALL" }.Select(OracleTypes.IsComparable));

    /// <summary>A50: the row holds seven digits; its key found no version, and nothing was marked without a word.</summary>
    [Theory]
    [InlineData("TIMESTAMP(9)", false)]
    [InlineData("TIMESTAMP(6)", true)]
    public void A_base_key_with_nanoseconds_is_not_compared(string type, bool compares)
    {
        IReadOnlyList<ColumnInfo> columns = [Column("ID", type, nullable: false), Column("N", position: 2)];
        var audit = StateOf(AuditTemplates.Default, Kunde, columns).AuditTable!;
        Assert.Equal(compares, AuditView.Of(audit, Kunde, ["ID"], AuditTemplates.Default)!.Versions is not null);
    }
}
