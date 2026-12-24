using System.Text.RegularExpressions;
using FerretSharp.Core.Ddl;
using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;

namespace FerretSharp.Testing;

/// <summary>
/// A table that follows the steps of a design plan as Oracle would (review 3.83.0 table-design, A1/A3): what a run that stops
/// after any step leaves behind, as the dictionary shows it – so the rest of a draft can be checked at every stop. It refuses
/// what a wrong order runs into: a name taken, a column or constraint that is not there.
/// </summary>
internal sealed partial class SimulatedTable(TableDetails table, IReadOnlyList<ConstraintInfo> constraints, IReadOnlyList<IndexInfo> indexes)
{
    private int _generated = 100;

    public TableDetails Table { get; private set; } = table;

    public List<ConstraintInfo> Constraints { get; private set; } = [.. constraints];

    public List<IndexInfo> Indexes { get; } = [.. indexes];

    public DesignContext Context => new(Table, [.. Constraints], [.. Indexes], []);

    /// <param name="draft">The draft the plan came from: what a MODIFY or ADD sets.</param>
    public void Run(DdlStep step, TableDraft draft)
    {
        var target = step.Target;
        switch (step.Kind)
        {
            case DdlStepKind.CreateTable:
                Table = Table with { Columns = [.. draft.Columns.Where(c => !c.Dropped).Select(c => AsStored(c.Column))] };
                break;
            case DdlStepKind.AddColumn:
                Free(target!.Name);
                Table = Table with { Columns = [.. Table.Columns, AsStored(Drafted(draft, target.Name)) with { Comment = null }] };
                break;
            case DdlStepKind.DropColumn:
                At(target!.Name);
                Table = Table with { Columns = [.. Table.Columns.Where(c => c.Name != target.Name)] };
                Constraints = [.. Constraints.Where(c => !c.Columns.SequenceEqual([target.Name]))];
                Indexes.RemoveAll(i => i.Columns.Any(c => c.Name == target.Name));
                break;
            case DdlStepKind.RenameColumn:
                Free(target!.To!);
                Change(target.Name, c => c with { Name = target.To! });
                Constraints = [.. Constraints.Select(c => c with { Columns = [.. c.Columns.Select(n => n == target.Name ? target.To! : n)], Condition = Rewritten(c, target) })];
                break;
            case DdlStepKind.ModifyType or DdlStepKind.ModifyDefault or DdlStepKind.ModifyNull or DdlStepKind.Comment when ColumnOf().Match(step.Sql) is { Success: true } match:
                var name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                var wanted = Drafted(draft, name);
                Change(name, c => step.Kind switch
                {
                    DdlStepKind.ModifyType => c with { DataType = wanted.DataType, Length = wanted.Length, CharSemantics = wanted.CharSemantics, Precision = wanted.Precision, Scale = wanted.Scale },
                    // Taking ON NULL away takes NOT NULL with it, also one written out (measured against Oracle 23).
                    DdlStepKind.ModifyDefault => c with { Default = wanted.Default ?? "NULL", DefaultOnNull = wanted.DefaultOnNull, Nullable = c.DefaultOnNull && !wanted.DefaultOnNull || c.Nullable },
                    DdlStepKind.ModifyNull => c with { Nullable = wanted.Nullable },
                    _ => c with { Comment = wanted.Comment },
                });
                break;
            case DdlStepKind.DropConstraint or DdlStepKind.ReplaceConstraint when target!.To is null:
                var gone = Named(target.Name);
                Constraints.Remove(gone);
                if (gone.Type == ConstraintType.PrimaryKey)
                {
                    Table = Table with
                    {
                        PrimaryKey = [],
                        Columns = [.. Table.Columns.Select(c => gone.Columns.Contains(c.Name) && !Constraints.Any(o => o.NotNullColumn == c.Name) ? c with { Nullable = true } : c)],
                    };
                }

                break;
            case DdlStepKind.RenameConstraint or DdlStepKind.ReplaceConstraint:
                Constraints[Constraints.IndexOf(Named(target!.Name))] = Named(target.Name) with { Name = target.To!, GeneratedName = false };
                break;
            case DdlStepKind.AddKey or DdlStepKind.AddCheck or DdlStepKind.AddForeignKey:
                Assert.DoesNotContain(Constraints, c => c.Name.Length > 0 && c.Name == target!.Name);
                Constraints.Add(Added(target!, draft));
                break;
            case DdlStepKind.CreateIndex:
                Indexes.Add(new IndexInfo(Table.Table.Owner, target!.Name, "NORMAL", false, "VALID", [.. IndexColumns(step.Sql)], null, false, true));
                break;
        }
    }

    /// <summary>A condition that names the renamed column is written anew: names quoted, no spaces (measured against Oracle 23).</summary>
    private static string? Rewritten(ConstraintInfo constraint, DdlTarget rename) => constraint.Condition is { } condition && constraint.Columns.Contains(rename.Name)
        ? Regex.Replace(condition, $"\"?\\b{Regex.Escape(rename.Name)}\\b\"?", $"\"{rename.To}\"").Replace(" ", "", StringComparison.Ordinal)
        : constraint.Condition;

    private ConstraintInfo Added(DdlTarget target, TableDraft draft)
    {
        var generated = target.Name.Length == 0;
        var name = generated ? $"SYS_C{_generated++}" : target.Name;
        if (target.Edited is { } edited)
        {
            var edit = draft.ChangedConstraints.Single(e => e.Original == edited);
            var before = Constraints.FirstOrDefault(c => c.Name == edited) is { } still ? still : _before[edited]; // a foreign key is dropped by now
            var columns = before.Columns.Select(c => (draft.Columns.FirstOrDefault(d => d.Column.Name == c && Constraints.Contains(before)) ?? draft.Columns.Single(d => d.Original == c)).Column.Name).ToList();
            return before with { Name = name, GeneratedName = generated, Columns = columns, Condition = edit.Condition ?? before.Condition, DeleteRule = edit.DeleteRule };
        }

        var added = draft.AddedConstraints[target.Added!.Value];
        if (added.Type == ConstraintType.PrimaryKey)
        {
            Table = Table with { PrimaryKey = added.Columns, Columns = [.. Table.Columns.Select(c => added.Columns.Contains(c.Name) ? c with { Nullable = false } : c)] };
        }

        return new ConstraintInfo(name, added.Type, added.Columns, added.Condition, added.References, added.ReferencedColumns ?? [], added.DeleteRule,
            true, true, added.As?.Deferrable ?? false, added.As?.InitiallyDeferred ?? false, generated);
    }

    private readonly Dictionary<string, ConstraintInfo> _before = constraints.ToDictionary(c => c.Name);

    private static ColumnInfo AsStored(ColumnInfo column) =>
        OracleTypes.Stored(column) with { Default = column.IsIdentity ? "\"SHOP\".\"ISEQ$$_1\".nextval" : column.Default };

    private static ColumnInfo Drafted(TableDraft draft, string name) => draft.Columns.Single(c => !c.Dropped && c.Column.Name == name).Column;

    private ConstraintInfo Named(string name) => Constraints.Single(c => c.Name == name);

    private int At(string name)
    {
        Assert.True(Table.IndexOf(name) >= 0, $"no column {name}");
        return Table.IndexOf(name);
    }

    private void Free(string name) => Assert.True(Table.IndexOf(name) < 0, $"column {name} is there already");

    private void Change(string name, Func<ColumnInfo, ColumnInfo> change)
    {
        var columns = Table.Columns.ToList();
        columns[At(name)] = change(columns[At(name)]);
        Table = Table with { Columns = columns };
    }

    private static IEnumerable<IndexColumn> IndexColumns(string sql) =>
        sql[(sql.LastIndexOf('(') + 1)..sql.LastIndexOf(')')].Split(", ").Select(c => new IndexColumn(c.Trim('"'), false, false));

    [GeneratedRegex("""MODIFY \("([^"]+)"|COMMENT ON COLUMN "[^"]+"\."[^"]+"\."([^"]+)" """)]
    private static partial Regex ColumnOf();
}
