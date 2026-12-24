using FerretSharp.Core.Ddl;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Design;

// The table as it is once the steps before a constraint or index ran (review 3.83.0 table-design, B2): columns renamed, what
// goes with dropped columns and constraints gone. New constraints name the drafted columns – held against the table's old
// names, an index on a renamed column was not found (ORA-01408 at the end of the run) and a twin key not refused (ORA-02261).
public static partial class TableDesign
{
    private sealed partial class Writer
    {
        /// <summary>The constraints that stay, by the drafted names of their columns.</summary>
        private List<ConstraintInfo> _constraints = [];

        /// <summary>The indexes that stay, by the drafted names; those this plan creates are added.</summary>
        private List<IndexInfo> _indexes = [];

        /// <summary>Virtual columns that stay, with the columns of the table they are computed from (names before the run).</summary>
        private List<(string Column, IReadOnlySet<string> From)> _computed = [];

        /// <summary>The columns of the draft's new primary key: NOT NULL with it.</summary>
        private IReadOnlySet<string> _newKeyColumns = new HashSet<string>();

        /// <summary>Column names of the table that no column has after the run.</summary>
        private IReadOnlySet<string> _formerNames = new HashSet<string>();

        private void Project(TableDraft draft)
        {
            var names = draft.Columns.Where(c => c is { IsNew: false, Dropped: false }).ToDictionary(c => c.Original!, c => c.Column.Name, StringComparer.Ordinal);
            var dropped = draft.Columns.Where(c => c is { IsNew: false, Dropped: true }).Select(c => c.Original!).ToHashSet(StringComparer.Ordinal);
            string Now(string column) => names.GetValueOrDefault(column, column);
            IReadOnlyList<string> AllNow(IEnumerable<string> columns) => columns.Select(Now).ToList();

            _constraints = context.Constraints
                .Where(c => !_dropped.Contains(c.Name) && !(c.Columns.Count == 1 && dropped.Contains(c.Columns[0])))
                .Select(c => c with { Columns = AllNow(c.Columns), ReferencedColumns = c.References == Table ? AllNow(c.ReferencedColumns) : c.ReferencedColumns })
                .ToList();
            _indexes = context.Indexes
                .Where(i => !IndexColumns(i).Any(dropped.Contains))
                .Select(i => i with { Columns = i.Columns.Select(c => c.IsExpression ? c : c with { Name = Now(c.Name) }).ToList() })
                .ToList();
            _computed = current.Columns.Where(c => c.IsVirtual && !dropped.Contains(c.Name))
                .Select(c => (c.Name, ColumnReferences.In(c.Default, current.Columns.Select(o => o.Name)))).ToList();
            _identity = current.Columns.FirstOrDefault(c => c.IsIdentity && !dropped.Contains(c.Name))?.Name;
            _newKeyColumns = draft.AddedConstraints.Where(c => c.Type == ConstraintType.PrimaryKey).SelectMany(c => c.Columns).ToHashSet(StringComparer.Ordinal);
            var after = draft.Columns.Where(c => !c.Dropped).Select(c => c.Column.Name).ToHashSet(StringComparer.Ordinal);
            _formerNames = current.Columns.Select(c => c.Name).Where(c => !after.Contains(c)).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>The columns of the table an index is on, those inside its expressions too: it goes when one of them is dropped.</summary>
        private IReadOnlySet<string> IndexColumns(IndexInfo index) =>
            index.Columns.SelectMany<IndexColumn, string>(c => c.IsExpression ? ColumnReferences.In(c.Name, current.Columns.Select(o => o.Name)) : [c.Name])
                .ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// An index that computes with the column, or has it descending (function-based to Oracle): the column's type cannot be
        /// changed under it (ORA-30556, measured against Oracle 23); its name, default and NOT NULL can.
        /// </summary>
        private IndexInfo? FunctionIndexOn(string column) =>
            context.Indexes.FirstOrDefault(i => _indexes.Any(stays => stays.Name == i.Name) && i.Columns.Any(c =>
                c.IsExpression ? ColumnReferences.In(c.Name, [column]).Count > 0 : c.Descending && c.Name == column));

        /// <summary>The foreign keys that reference the table when the drops run – not its own that the draft drops too.</summary>
        private IEnumerable<ForeignKeyInfo> Referencing() => context.Incoming.Where(fk => fk.From != Table || !_dropped.Contains(fk.Name));

        /// <summary>
        /// The column is NOT NULL only through constraints the draft drops: the primary key, a check the user named (measured
        /// against Oracle 23). Where nothing explains it, it stays as it is.
        /// </summary>
        private bool LosesNotNull(ColumnInfo before)
        {
            if (before.Nullable || before.DefaultOnNull)
            {
                return false;
            }

            var reasons = context.Constraints.Where(c => c.NotNullColumn == before.Name
                || (c.Type == ConstraintType.PrimaryKey && c.Columns.Contains(before.Name, StringComparer.Ordinal))).ToList();
            return reasons.Count > 0 && reasons.All(c => _dropped.Contains(c.Name));
        }
    }
}
