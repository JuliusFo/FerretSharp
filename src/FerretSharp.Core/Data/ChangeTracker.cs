using FerretSharp.Core.Oracle;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// Where a change is (docs/architecture.md 1.6): <see cref="Pending"/> only in the tab, <see cref="Flushed"/> executed in the
/// workspace's transaction (rows locked, invisible to others until commit).
/// </summary>
public enum ChangeStage
{
    Pending,
    Flushed,
}

public enum OperationKind
{
    Insert,
    Update,
    Delete,
}

/// <summary>
/// Changes of one row. Existing rows are identified by their <see cref="Key"/>; new rows by <see cref="Id"/> until
/// they are inserted (then <see cref="Key"/> is the key Oracle gave them).
/// </summary>
public sealed class RowChange
{
    private readonly Dictionary<int, object?> _pending = [];
    private readonly Dictionary<int, object?> _flushed = [];

    // Whole values read later than the row (LOB editor): the reference for the concurrency check instead of the
    // preview the row was loaded with.
    private readonly Dictionary<int, object?> _loaded = [];

    // What the database holds in the workspace's transaction for a written row, as read after the write (review 3.75.0
    // write path, A1): defaults, identity values, triggers and padding decide that, not the values typed. Every column, also
    // those the grid cannot write back exactly (review 3.83.0, A4: a TIMESTAMP WITH TIME ZONE with a default stayed NULL);
    // null until read.
    private Dictionary<int, object?>? _stored;

    // The row as last read while it was only edited, and what an edited column held when it was edited (the reference of its write).
    private IReadOnlyList<object?>? _seen;
    private readonly Dictionary<int, object?> _editedOn = [];

    internal RowChange(RowKey key, IReadOnlyList<object?>? original)
    {
        Key = key;
        LoadedKey = key;
        Original = original;
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Row key; <see cref="RowKey.None"/> for a new row that is not inserted yet.</summary>
    public RowKey Key { get; internal set; }

    /// <summary>The key the row was loaded with; differs from <see cref="Key"/> after a written change of the primary key.</summary>
    internal RowKey LoadedKey { get; }

    /// <summary>Values as loaded; null for new rows.</summary>
    public IReadOnlyList<object?>? Original { get; }

    public bool IsNew => Original is null;

    /// <summary>A new row that has been inserted (flushed) in the workspace's transaction.</summary>
    public bool IsInserted { get; internal set; }

    /// <summary>Marked for deletion; null if not.</summary>
    public ChangeStage? Deleted { get; internal set; }

    /// <summary>Column indexes with a pending value.</summary>
    public IReadOnlyCollection<int> PendingColumns => _pending.Keys;

    /// <summary>Column indexes with a value written in the transaction.</summary>
    internal IEnumerable<int> FlushedColumns => [.. _flushed.Keys];

    public bool HasPending => !IsUnwanted && (Deleted == ChangeStage.Pending || _pending.Count > 0 || (IsNew && !IsInserted));

    /// <summary>
    /// A new row marked for deletion whose INSERT was taken back: not in the database and not wanted there. Only a redo of its INSERT
    /// brings it back, still marked; until then nothing of it is pending or shown (deep review 3.84.0 write path, A1: shown as deleted, the
    /// next commit inserted it).
    /// </summary>
    internal bool IsUnwanted => IsNew && !IsInserted && Deleted is not null;

    public bool HasFlushed => Deleted == ChangeStage.Flushed || _flushed.Count > 0 || IsInserted;

    /// <summary>What a write of the pending change would do; null if nothing is pending.</summary>
    public OperationKind? PendingKind =>
        !HasPending ? null
        : Deleted == ChangeStage.Pending ? OperationKind.Delete
        : IsNew && !IsInserted ? OperationKind.Insert
        : OperationKind.Update;

    /// <summary>Current value: pending, else as stored after a write, else flushed, else as last read.</summary>
    public object? ValueOf(int column) =>
        _pending.TryGetValue(column, out var pending) ? pending
        : _stored is not null && _stored.TryGetValue(column, out var stored) ? stored
        : _flushed.TryGetValue(column, out var flushed) ? flushed
        : (_seen ?? Original)?[column];

    /// <summary>
    /// What the database holds in the workspace's transaction (before the pending change), as far as the change goes by it: an edited
    /// column keeps what it held when it was edited, also after the row was read again – someone else's value there is a conflict.
    /// </summary>
    public object? ExpectedOf(int column) =>
        !IsWritten(column) && _editedOn.TryGetValue(column, out var edited) ? edited : HeldBy(column);

    /// <summary>The value the row shows without its pending one.</summary>
    internal object? HeldBy(int column) =>
        _stored is not null && _stored.TryGetValue(column, out var stored) ? stored
        : _flushed.TryGetValue(column, out var flushed) ? flushed
        : _loaded.TryGetValue(column, out var loaded) ? loaded
        : (_seen ?? Original)?[column];

    private bool IsWritten(int column) => _flushed.ContainsKey(column) || _stored?.ContainsKey(column) == true;

    /// <summary>
    /// The row read again while it is only edited (F5): the columns without a pending value show what it holds now, and later edits go by
    /// that (deep review 3.84.0 write path, A7: they showed the values of before, and typing one of them counted as no change).
    /// </summary>
    internal void SeeAgain(IReadOnlyList<object?> values)
    {
        foreach (var column in _pending.Keys)
        {
            _editedOn.TryAdd(column, ExpectedOf(column));
        }

        foreach (var column in _loaded.Keys.Where(c => !_pending.ContainsKey(c)).ToList())
        {
            _loaded.Remove(column);
        }

        _seen = values;
    }

    /// <summary>Columns no longer pending go by what the row shows; a written one keeps its reference for the undo.</summary>
    private void ForgetEditedOn()
    {
        foreach (var column in _editedOn.Keys.Where(c => !_pending.ContainsKey(c) && !_flushed.ContainsKey(c)).ToList())
        {
            _editedOn.Remove(column);
        }
    }

    /// <summary>The row as read after it was written (<see cref="ChangeTracker.Adopt"/>): what the database holds now.</summary>
    /// <remarks>
    /// A LOB comes as preview and length: the whole value known of it stays the reference while they fit – compared with a
    /// preview alone, a change behind it would count as none.
    /// </remarks>
    internal void Store(IReadOnlyList<object?> values)
    {
        var stored = new Dictionary<int, object?>();
        for (var i = 0; i < values.Count; i++)
        {
            stored[i] = values[i] is LobValue && ExpectedOf(i) is { } whole and (string or byte[]) && OracleTypeMapper.ValuesEqual(values[i], whole)
                ? whole
                : values[i];
        }

        _stored = stored;
    }

    /// <summary>The whole value of a column as read from the database in the workspace's transaction (LOB editor).</summary>
    /// <remarks>
    /// Written already, it is this transaction's value: it goes with the write (<see cref="Take"/>), else it stayed the reference
    /// after two writes were taken back, and the row conflicted with itself (R15 review). So does one that differs from what the row
    /// showed before the write of another column: a trigger filled it (code review of fix-lob-conflict-without-key).
    /// <para>
    /// Pending already, the column keeps what it was first edited on: the editor showed the pending text, not this value, so one somebody
    /// else wrote meanwhile stays a conflict (code review R24: it was replaced without asking).
    /// </para>
    /// </remarks>
    internal void SetLoaded(int column, object? value)
    {
        if (!IsNew && _pending.ContainsKey(column) && !IsWritten(column) && ExpectedOf(column) is var edited && !OracleTypeMapper.ValuesEqual(edited, value))
        {
            _editedOn.TryAdd(column, edited);
        }

        var before = _loaded.TryGetValue(column, out var loaded) ? loaded : (_seen ?? Original)?[column];
        var ofTheWrite = _flushed.ContainsKey(column) || (HasFlushed && !OracleTypeMapper.ValuesEqual(before, value));
        if (!ofTheWrite)
        {
            _loaded[column] = value;
        }

        if (ofTheWrite || _stored is not null)
        {
            (_stored ??= [])[column] = value;
        }
    }

    public ChangeStage? StageOf(int column) =>
        _pending.ContainsKey(column) ? ChangeStage.Pending
        : _flushed.ContainsKey(column) || IsInserted ? ChangeStage.Flushed
        : IsNew ? ChangeStage.Pending
        : null;

    /// <summary>
    /// The row of a data diff a new row brings back (<see cref="ChangeTracker.Restore"/>): by ROWID nothing else tells that it is
    /// here again – it gets another one.
    /// </summary>
    public RowKey? BringsBack { get; init; }

    /// <summary>The row is in the table, for this workspace at least: inserted, neither undone nor deleted nor rolled back since.</summary>
    public bool IsThere => IsInserted && Deleted != ChangeStage.Flushed && !_rolledBack;

    /// <summary>The row was deleted in the database and not rolled back since – also after the commit, which no longer tracks it.</summary>
    public bool IsGone => Deleted == ChangeStage.Flushed && !_rolledBack;

    private bool _rolledBack;

    internal void NoteRolledBack() => _rolledBack = true;

    // Columns whose NULL an INSERT writes, instead of leaving them out for the default (R11 A5): a deleted row set back to its
    // start point. A new row of the grid leaves NULLs out (decision of the user).
    private HashSet<int>? _writesNull;

    /// <summary>An INSERT of this row writes NULL into <paramref name="column"/> rather than leaving it to the default.</summary>
    internal void WriteNull(int column) => (_writesNull ??= []).Add(column);

    internal bool WritesNull(int column) => _writesNull?.Contains(column) == true;

    internal void Set(int column, object? value, bool equalsExpected)
    {
        if (equalsExpected && !(IsNew && !IsInserted))
        {
            _pending.Remove(column);
            ForgetEditedOn();
        }
        else
        {
            _pending[column] = value;
        }
    }

    internal void DiscardPending()
    {
        _pending.Clear();
        if (Deleted == ChangeStage.Pending)
        {
            Deleted = null;
        }

        ForgetEditedOn();
    }

    internal void DiscardPending(int column)
    {
        _pending.Remove(column);
        ForgetEditedOn();
    }

    /// <summary>The written values are no longer known to be in the database (<see cref="ChangeTracker.ForgetFlushed"/>).</summary>
    internal void ForgetFlushed()
    {
        _flushed.Clear();
        _stored = null;
    }

    /// <summary>Back to a pending state of the edit history (WP-30); flushed values stay as they are.</summary>
    internal void RestorePending(IReadOnlyDictionary<int, object?> pending, ChangeStage? deleted, IReadOnlyDictionary<int, object?> editedOn)
    {
        _pending.Clear();
        foreach (var (column, value) in pending)
        {
            _pending[column] = value;
        }

        Deleted = deleted;
        ForgetEditedOn();
        foreach (var (column, value) in editedOn)
        {
            _editedOn[column] = value;
        }
    }

    /// <summary>What the pending columns were edited on, for <see cref="RestorePending"/>; a written one goes by the write.</summary>
    internal IReadOnlyDictionary<int, object?> EditedOn() =>
        IsNew ? [] : _pending.Keys.Where(c => !IsWritten(c)).ToDictionary(c => c, ExpectedOf);

    /// <param name="written">
    /// The values an UPDATE or INSERT wrote; null for a delete (everything pending). A redo writes only its own columns – a
    /// newer value of one of them, or a pending delete, stays pending (R4a); so does a value typed while the write ran
    /// (review 3.31.0, A3).
    /// </param>
    /// <param name="asStored">A value as the database stores it in a column (CHAR padded, DATE without fractions).</param>
    internal void MarkFlushed(IReadOnlyDictionary<int, object?>? written, RowKey? newKey, Func<int, object?, object?> asStored)
    {
        foreach (var (column, value) in written ?? _pending)
        {
            // As stored, so the next write's concurrency check compares like with like (review 3.75.0 write path, A4).
            _flushed[column] = asStored(column, value);
            _stored?.Remove(column); // until the next read: a trigger may store something else
        }

        if (written is null)
        {
            _pending.Clear();
            if (Deleted == ChangeStage.Pending)
            {
                Deleted = ChangeStage.Flushed;
            }
        }
        else
        {
            foreach (var (column, value) in written)
            {
                if (_pending.TryGetValue(column, out var pending) && OracleTypeMapper.ValuesEqual(pending, value))
                {
                    _pending.Remove(column);
                }
            }
        }

        if (IsNew && !IsInserted)
        {
            IsInserted = true;
        }

        if (newKey is not null)
        {
            Key = newKey;
        }
    }

    internal IReadOnlyDictionary<int, object?> PendingValues => _pending;

    internal Snapshot Take() =>
        new(new Dictionary<int, object?>(_flushed), Deleted, IsInserted, Key, _stored is null ? null : new Dictionary<int, object?>(_stored));

    /// <summary>
    /// Undo of a flush: back to the state before it, with the flushed values pending again – unless the cell was
    /// edited since, then the newer pending value stays.
    /// </summary>
    internal void Restore(Snapshot before, IReadOnlyDictionary<int, object?> flushedValues, OperationKind kind)
    {
        _flushed.Clear();
        foreach (var (column, value) in before.Flushed)
        {
            _flushed[column] = value;
        }

        foreach (var (column, value) in flushedValues)
        {
            _pending.TryAdd(column, value);
        }

        // A delete marked after the write stays marked (R4a: undoing the write took it back silently).
        Deleted = kind == OperationKind.Delete || Deleted == ChangeStage.Pending ? ChangeStage.Pending : before.Deleted;
        IsInserted = before.IsInserted;
        Key = before.Key;
        _stored = before.Stored is null ? null : new Dictionary<int, object?>(before.Stored);
    }

    internal sealed record Snapshot(
        IReadOnlyDictionary<int, object?> Flushed, ChangeStage? Deleted, bool IsInserted, RowKey Key, IReadOnlyDictionary<int, object?>? Stored);
}

/// <summary>What one flush changed in a tracker; <see cref="ChangeTracker.UndoFlush"/> turns it back into pending changes.</summary>
public sealed class FlushBatch
{
    internal List<(RowChange Change, OperationKind Kind, RowChange.Snapshot Before, IReadOnlyDictionary<int, object?> Values)> Items { get; } = [];

    /// <summary>The rows written, in the order written (jump to a row from the change overview, WP-30).</summary>
    public IReadOnlyList<RowChange> Rows => Items.Select(i => i.Change).ToList();

    /// <summary>The transaction was rolled back and its changes dropped: a row it inserted is not there
    /// (<see cref="RowChange.IsThere"/>), one it deleted is not gone (<see cref="RowChange.IsGone"/>).</summary>
    public void NoteRolledBack()
    {
        foreach (var item in Items)
        {
            item.Change.NoteRolledBack();
        }
    }
}

/// <summary>A pending change as it will be written: the input for the DML.</summary>
/// <param name="Values">New values by column index (INSERT: all filled columns, UPDATE: changed columns).</param>
/// <param name="Expected">What the row must still hold in the database (concurrency check): an UPDATE's changed columns, by
/// ROWID and for a DELETE the whole row (R11 A2); empty for rows inserted in this transaction.</param>
public sealed record PendingOperation(
    RowChange Change,
    OperationKind Kind,
    RowKey Key,
    IReadOnlyDictionary<int, object?> Values,
    IReadOnlyDictionary<int, object?> Expected)
{
    /// <summary>
    /// An insert's pending values when it was taken, also the NULLs it leaves out (defaults apply): what it writes. A value
    /// typed while it runs stays pending (review 3.31.0, A3).
    /// </summary>
    public IReadOnlyDictionary<int, object?>? Covers { get; init; }

    /// <summary>The values this operation writes: an update's and an insert's; null for a delete.</summary>
    internal IReadOnlyDictionary<int, object?>? Written => Kind switch
    {
        OperationKind.Update => Values,
        OperationKind.Insert => Covers ?? Values,
        _ => null,
    };
}

/// <summary>Result of an edit; <see cref="Error"/> is shown at the cell.</summary>
public sealed record EditResult(RowChange? Change, string? Error)
{
    public bool IsValid => Error is null;
}

/// <summary>
/// Changes of one tab (docs/architecture.md 1.6): pending until written, then flushed until commit. Existing rows are tracked by
/// row key, so the changes survive reloading (F5, filters) and are laid over the fresh rows again. The pending edits keep a
/// history (WP-30): <see cref="UndoEdit"/>/<see cref="RedoEdit"/> step through it cell by cell; a write ends it.
/// </summary>
public sealed partial class ChangeTracker(TableDetails table, WriteGate? gate = null)
{
    /// <summary>
    /// Held while the workspace writes: edits by the user are refused with one text (review 3.76.0 structure, A6); what the
    /// write itself does (<see cref="MarkFlushed"/>, <see cref="UndoFlush"/>, <see cref="Adopt"/>, <see cref="Clear"/>,
    /// <see cref="ForgetFlushed"/>) stays open.
    /// </summary>
    public WriteGate Gate { get; } = gate ?? WriteGate.Open;

    private readonly RowIndex _rows = new();
    private readonly EditHistory _edits = new();

    /// <summary>
    /// The pending state of the rows of the writes taken back, as the undo left them and each redo since: a redo needs
    /// them exactly so (<see cref="IsPendingAsUndone"/>). Other rows of the tab may change meanwhile.
    /// </summary>
    private readonly Dictionary<RowChange, RowState> _asUndone = [];

    public TableDetails Table { get; } = table;

    /// <summary>New rows that are not inserted yet, in the order they were added.</summary>
    public IReadOnlyList<RowChange> NewRows => _rows.NewRows.Where(r => !r.IsInserted && !r.IsUnwanted).ToList();

    public IEnumerable<RowChange> Changes => _rows.All;

    public int PendingCount => Changes.Count(c => c.HasPending);

    /// <summary>The rows of <see cref="PendingCount"/> as they are now.</summary>
    public IReadOnlyList<PendingRowState> PendingRows() => [.. Changes.Where(c => c.HasPending).Select(c => new PendingRowState(new(c, new Dictionary<int, object?>(c.PendingValues), c.Deleted, NewRowIndex: -1)))]; // its place does not matter, and finding it searches the list

    public int FlushedCount => Changes.Count(c => c.HasFlushed);

    /// <summary>
    /// Rows whose pending changes the database does not hold yet for these columns (WP-58: a read of all values misses them):
    /// a pending value in one of them, a pending delete, a new row not inserted.
    /// </summary>
    public int PendingIn(IReadOnlyCollection<int> columns) => Changes.Count(c =>
        c.HasPending && (c.Deleted == ChangeStage.Pending || (c.IsNew && !c.IsInserted) || c.PendingColumns.Any(columns.Contains)));

    public bool HasChanges => _rows.HasAny;

    /// <summary>A pending edit can be taken back (tests).</summary>
    internal bool CanUndoEdit => _edits.CanUndo;

    /// <summary>An edit taken back can be applied again – until the next edit or write (tests).</summary>
    internal bool CanRedoEdit => _edits.CanRedo;

    public RowChange? Find(RowKey key) => _rows.Find(key);

    /// <summary>Whether <paramref name="change"/> is one of the tab's changes – also one kept aside; false after commit or rollback.</summary>
    public bool Tracks(RowChange change) => Changes.Contains(change);

    /// <summary>
    /// The key a row has now that had <paramref name="key"/> when it was shown: its changed primary key was written (or taken
    /// back); <paramref name="key"/> itself if no tracked row moved away from it. Kept past commit and rollback – the grid
    /// reloads after them, and the form must still find its row (review of `small-pk-edit`, 3).
    /// </summary>
    public RowKey KeyNow(RowKey key) => _rows.KeyNow(key);

    /// <summary>A moment to ask <see cref="KeySince"/> about: every key written later comes after it.</summary>
    public static long Now => RowIndex.Now;

    /// <summary>
    /// The key a row has now that had <paramref name="key"/> at <paramref name="moment"/> (<see cref="Now"/>); null if it was deleted
    /// since. Unlike <see cref="KeyNow"/> it follows only what was written after that: the key may have been another row's before, or be
    /// another's now (deep review 3.84.0 write path, A4: the LOB editor put its text into another row).
    /// </summary>
    public RowKey? KeySince(RowKey key, long moment) => KeysSince(moment)(key);

    /// <summary><see cref="KeySince"/> for many rows shown at the same moment.</summary>
    public Func<RowKey, RowKey?> KeysSince(long moment) => _rows.KeysSince(moment);

    /// <summary>Edit a cell of a loaded row.</summary>
    public EditResult SetValue(RowData row, int column, string text)
    {
        Gate.ThrowIfHeld();
        var info = Table.Columns[column];
        var existing = _rows.Find(row.Key);
        if (OracleTypeMapper.NotEditableReason(Table, info) is { } reason)
        {
            return new EditResult(null, reason);
        }

        if (OracleTypeMapper.IsLob(info))
        {
            return new EditResult(null, TextFormat.Format(DataText.EditInLobEditor, info.DisplayType));
        }

        if (!OracleTypeMapper.IsEditableValue(row.Values[column]))
        {
            return new EditResult(null, OracleTypeMapper.NotEditableValueReason(row.Values[column]));
        }

        if (existing?.Deleted is not null)
        {
            return new EditResult(null, DataText.RowMarkedForDeletion);
        }

        var parsed = OracleTypeMapper.Parse(info, text);
        if (!parsed.IsValid)
        {
            return new EditResult(null, parsed.Error);
        }

        var before = existing is null ? null : State(existing);
        var change = existing ?? new RowChange(row.Key, row.Values);
        change.Set(column, parsed.Value, EqualsExpected(change, column, parsed.Value));
        _rows.Keep(change);
        Remember([before ?? RowState.Untouched(change)]);
        return new EditResult(change, null);
    }

    /// <summary>Edit a cell of a new row that is not inserted yet.</summary>
    public EditResult SetValue(RowChange newRow, int column, string text)
    {
        Gate.ThrowIfHeld();
        if (!Tracks(newRow))
        {
            return new EditResult(null, DataText.RowGone);
        }

        if (newRow.Deleted is not null)
        {
            return new EditResult(null, DataText.RowMarkedForDeletion);
        }

        var info = Table.Columns[column];
        if (OracleTypeMapper.NotEditableReason(Table, info) is { } reason)
        {
            return new EditResult(null, reason);
        }

        // Empty stays allowed while filling a new row; a missing NOT NULL value is reported by Oracle on insert.
        var parsed = OracleTypeMapper.Parse(info, text);
        if (!parsed.IsValid && !string.IsNullOrEmpty(text))
        {
            return new EditResult(null, parsed.Error);
        }

        var before = State(newRow);
        newRow.Set(column, parsed.IsValid ? parsed.Value : null, equalsExpected: false);
        Remember([before]);
        return new EditResult(newRow, null);
    }

    /// <summary>
    /// NULL for a column of a new row, written as such: whoever confirmed "= NULL" gets no default instead (an agent's proposal, deep
    /// review 3.84.0 write path, A19). A field emptied in the grid is left to the default (decision of the user, R11 A5).
    /// </summary>
    public EditResult SetNull(RowChange newRow, int column)
    {
        var result = SetValue(newRow, column, "");
        if (result.IsValid)
        {
            newRow.WriteNull(column);
        }

        return result;
    }

    /// <summary>
    /// Sets the whole value of a LOB column of a loaded row (LOB editor, WP-10). <paramref name="loaded"/> is the whole
    /// value the editor read from the database: the concurrency check compares against it, not against the preview.
    /// </summary>
    public EditResult SetContent(RowData row, int column, object? loaded, object? value)
    {
        Gate.ThrowIfHeld();
        var info = Table.Columns[column];
        if (!OracleTypeMapper.IsLob(info))
        {
            return new EditResult(null, TextFormat.Format(DataText.NotALobColumn, info.Name));
        }

        if (OracleTypeMapper.NotEditableReason(Table, info) is { } reason)
        {
            return new EditResult(null, reason);
        }

        var existing = _rows.Find(row.Key);
        if (existing?.Deleted is not null)
        {
            return new EditResult(null, DataText.RowMarkedForDeletion);
        }

        var checkedValue = OracleTypeMapper.CheckContent(info, value);
        if (!checkedValue.IsValid)
        {
            return new EditResult(null, checkedValue.Error);
        }

        var before = existing is null ? null : State(existing);
        var change = existing ?? new RowChange(row.Key, row.Values);
        change.SetLoaded(column, loaded);
        change.Set(column, checkedValue.Value, EqualsExpected(change, column, checkedValue.Value));
        _rows.Keep(change);
        Remember([before ?? RowState.Untouched(change)]);
        return new EditResult(change, null);
    }

    /// <summary>Sets the whole value of a LOB column of a new row that is not inserted yet.</summary>
    public EditResult SetContent(RowChange newRow, int column, object? value)
    {
        Gate.ThrowIfHeld();
        if (!Tracks(newRow))
        {
            return new EditResult(null, DataText.RowGone); // committed or removed meanwhile: the value hung on nothing (A6)
        }

        if (newRow.Deleted is not null)
        {
            return new EditResult(null, DataText.RowMarkedForDeletion);
        }

        var info = Table.Columns[column];
        if (!OracleTypeMapper.IsLob(info))
        {
            return new EditResult(null, TextFormat.Format(DataText.NotALobColumn, info.Name));
        }

        if (OracleTypeMapper.NotEditableReason(Table, info) is { } reason)
        {
            return new EditResult(null, reason);
        }

        // Like SetValue on a new row: empty stays allowed, a missing NOT NULL value is reported by Oracle on insert.
        if (value is null or string { Length: 0 })
        {
            var cleared = State(newRow);
            newRow.Set(column, null, equalsExpected: false);
            Remember([cleared]);
            return new EditResult(newRow, null);
        }

        var checkedValue = OracleTypeMapper.CheckContent(info, value);
        if (!checkedValue.IsValid)
        {
            return new EditResult(null, checkedValue.Error);
        }

        var before = State(newRow);
        newRow.Set(column, checkedValue.Value, equalsExpected: false);
        Remember([before]);
        return new EditResult(newRow, null);
    }

    public RowChange AddRow()
    {
        Gate.ThrowIfHeld();
        var row = new RowChange(RowKey.None.Instance, null);
        _rows.AddNew(row);
        Remember([RowState.Untouched(row)]);
        return row;
    }

    /// <summary>Marks a loaded row for deletion (pending); a new row that was never inserted simply disappears.</summary>
    public void Delete(RowData row) => Delete([row]);

    /// <summary>Marks loaded rows for deletion (Del on several rows): one step in the edit history (WP-59).</summary>
    public void Delete(IReadOnlyList<RowData> rows)
    {
        Gate.ThrowIfHeld();
        var before = new List<RowState>(rows.Count);
        foreach (var row in rows.DistinctBy(r => r.Key))
        {
            var existing = _rows.Find(row.Key);
            var change = existing ?? new RowChange(row.Key, row.Values);
            before.Add(existing is null ? RowState.Untouched(change) : State(existing));
            change.DiscardPending();
            change.Deleted ??= ChangeStage.Pending;
            _rows.Keep(change);
        }

        Remember(before);
    }

    /// <summary>At most this many rows per command for many cells (WP-59): writing them is one UPDATE each over the VPN.</summary>
    public const int MaxFillRows = 10_000;

    /// <summary>
    /// Sets many cells of loaded rows at once (WP-59): one value, NULL, or the top row's values down. Each column is checked
    /// once – a value invalid for one of them sets nothing. Columns that cannot take the value are left as they are and
    /// named, so are rows marked for deletion and numbers too precise to edit here. One step in the edit history.
    /// </summary>
    /// <param name="rows">The rows top to bottom, as loaded (a fill down takes the first one's values, as shown).</param>
    public CellFillResult SetCells(IReadOnlyList<RowData> rows, IReadOnlyList<int> columns, CellFill fill)
    {
        Gate.ThrowIfHeld();
        if (FillRefusal(rows.Count, fill) is { } refusal)
        {
            return CellFillResult.Failed(refusal);
        }

        if (rows.Count == 0)
        {
            return new CellFillResult(0, [], 0, 0, null); // an empty table, or a read that found none of the rows any more
        }

        var values = new List<(int Column, object? Value)>(columns.Count);
        var skipped = new List<SkippedColumn>();
        foreach (var column in columns)
        {
            var info = Table.Columns[column];
            var (value, skip, error) = FillValueOf(rows[0], column, fill);
            if (error is not null)
            {
                return CellFillResult.Failed(columns.Count > 1 ? TextFormat.Format(DataText.FillInvalidInColumn, info.Name, error) : error);
            }

            if (skip is not null)
            {
                skipped.Add(new SkippedColumn(column, info.Name, skip));
            }
            else
            {
                values.Add((column, value));
            }
        }

        var before = new List<RowState>();
        var changed = new List<RowKey>();
        var seen = new HashSet<RowKey>();
        var (cells, deleted, tooPrecise) = (0, 0, 0);
        foreach (var row in values.Count == 0 ? [] : fill.Kind == CellFillKind.Down ? rows.Skip(1) : rows)
        {
            if (!seen.Add(row.Key))
            {
                continue;
            }

            var existing = _rows.Find(row.Key);
            if (existing?.Deleted is not null)
            {
                deleted++;
                continue;
            }

            var change = existing ?? new RowChange(row.Key, row.Values);
            var state = existing is null ? RowState.Untouched(change) : State(existing);
            var touched = false;
            foreach (var (column, value) in values)
            {
                if (!OracleTypeMapper.IsEditableValue(row.Values[column]))
                {
                    tooPrecise++;
                    continue;
                }

                change.Set(column, value, EqualsExpected(change, column, value));
                cells++;
                touched = true;
            }

            if (touched)
            {
                before.Add(state);
                changed.Add(row.Key);
                _rows.Keep(change);
            }
        }

        Remember(before);
        return new CellFillResult(cells, skipped, deleted, tooPrecise, null) { Changed = changed };
    }

    /// <summary>
    /// Why a command for many cells cannot run on so many rows (too many; a fill down of one); null if it can. The grid asks
    /// before it reads rows that are not loaded.
    /// </summary>
    public static string? FillRefusal(int rows, CellFill fill) =>
        rows > MaxFillRows ? TextFormat.Format(DataText.FillTooManyRows, MaxFillRows)
        : fill.Kind == CellFillKind.Down && rows < 2 ? DataText.FillDownNeedsTwoRows
        : null;

    /// <summary>
    /// Why a column of loaded rows cannot take a value of a command for many cells (WP-59: not editable, a LOB); null if it
    /// can. The cell menu asks it too, to grey out "Set value…".
    /// </summary>
    public static string? FillUnavailable(TableDetails table, ColumnInfo column) =>
        OracleTypeMapper.NotEditableReason(table, column)
        ?? (OracleTypeMapper.IsLob(column) ? TextFormat.Format(DataText.EditInLobEditor, column.DisplayType) : null);

    /// <summary>
    /// What a command for many cells puts into one column: the value, or why the column is left as it is (skip), or why
    /// nothing may be set at all (error: the typed value does not fit the column).
    /// </summary>
    private (object? Value, string? Skip, string? Error) FillValueOf(RowData top, int column, CellFill fill)
    {
        var info = Table.Columns[column];
        if (FillUnavailable(Table, info) is { } reason)
        {
            return (null, reason, null);
        }

        switch (fill.Kind)
        {
            case CellFillKind.Value:
                var parsed = OracleTypeMapper.Parse(info, fill.Text);
                return parsed.IsValid ? (parsed.Value, null, null) : (null, null, parsed.Error);
            case CellFillKind.Null:
                return info.Nullable ? (null, null, null) : (null, TextFormat.Format(OracleText.ValueRequired, info.Name), null);
            default:
                // As shown (A21): a pending value of the top row goes down.
                var value = Find(top.Key) is { } change ? change.ValueOf(column) : top.Values[column];
                if (!OracleTypeMapper.IsEditableValue(value))
                {
                    return (null, OracleTypeMapper.NotEditableValueReason(value), null);
                }

                return value is null && !info.Nullable ? (null, TextFormat.Format(OracleText.ValueRequired, info.Name), null) : (value, null, null);
        }
    }

    public void Delete(RowChange newRow)
    {
        Gate.ThrowIfHeld();
        if (newRow.IsNew && !newRow.IsInserted)
        {
            var before = State(newRow);
            _rows.RemoveNew(newRow);
            Remember([before]);
        }
    }

    /// <summary>Undoes the pending changes of one row (also a pending delete).</summary>
    public void Revert(RowKey key) => Revert([key]);

    /// <summary>Undoes the pending changes of rows (also pending deletes): one step in the edit history (WP-59).</summary>
    public void Revert(IReadOnlyList<RowKey> keys)
    {
        Gate.ThrowIfHeld();
        var before = new List<RowState>(keys.Count);
        foreach (var key in keys.Distinct())
        {
            if (_rows.Find(key) is { } change)
            {
                before.Add(State(change));
                change.DiscardPending();
                _rows.Release(change);
            }
        }

        Remember(before);
    }

    /// <summary>Undoes the pending value of one cell (change overview, WP-30); a pending delete stays.</summary>
    public void Revert(RowChange change, int column)
    {
        Gate.ThrowIfHeld();
        if (!change.PendingColumns.Contains(column))
        {
            return;
        }

        var before = State(change);
        change.DiscardPending(column);
        if (!change.IsNew || change.IsInserted)
        {
            _rows.Release(change);
        }

        Remember([before]);
    }

    private IReadOnlyList<(IReadOnlyList<int> From, IReadOnlyList<int> To)> _selfReferences = [];

    /// <summary>
    /// The table's foreign keys to itself (constraints): the writes then wait for the rows they point to
    /// (<see cref="SelfReferenceOrder"/>). Keys over columns the tracker does not know are left out.
    /// </summary>
    public void UseSelfReferences(IEnumerable<ForeignKeyInfo> foreignKeys) =>
        _selfReferences =
        [
            .. foreignKeys.Where(fk => fk.Source == FkSource.Declared && fk.From == fk.To)
                .Select(fk => ((IReadOnlyList<int>)[.. fk.FromColumns.Select(Table.IndexOf)], (IReadOnlyList<int>)[.. fk.ToColumns.Select(Table.IndexOf)]))
                .Where(fk => fk.Item1.Concat(fk.Item2).All(i => i >= 0)),
        ];

    /// <summary>Everything pending, in an order Oracle accepts: deletes, updates, then inserts – a table that references itself by its rows.</summary>
    public IReadOnlyList<PendingOperation> PendingOperations()
    {
        var operations = new List<PendingOperation>();
        foreach (var change in _rows.Keyed.Where(c => c.Deleted == ChangeStage.Pending))
        {
            operations.Add(DeleteOf(change));
        }

        foreach (var change in _rows.Keyed.Where(c => c.Deleted is null && c.PendingValues.Count > 0))
        {
            operations.Add(UpdateOf(change, change.PendingValues));
        }

        foreach (var change in _rows.NewRows.Where(c => !c.IsInserted && !c.IsUnwanted))
        {
            operations.Add(InsertOf(change));
        }

        return SelfReferenceOrder.Of(operations, _selfReferences);
    }

    /// <summary>
    /// A delete checks the whole row (R11 A2): it removes what the user saw, not what someone made of the row since – also not
    /// another row that took over the ROWID of one deleted meanwhile (Oracle reuses it).
    /// </summary>
    private PendingOperation DeleteOf(RowChange change) =>
        new(change, OperationKind.Delete, change.Key, new Dictionary<int, object?>(), WholeRow(change));

    /// <summary>
    /// An update checks the columns it changes; by ROWID the whole row (R11 A2): a ROWID taken over by another row would
    /// otherwise pass if only the changed columns happen to match. The changed ones are part of it whatever their type:
    /// <see cref="WholeRow"/> leaves LOBs out, and somebody else's text was replaced without asking.
    /// <para>
    /// The first write of a row in the transaction also checks what else is pending in it, for a pending delete the whole row: a redo
    /// writes only its own columns, but from then on the row is locked and what it holds counts as this transaction's own
    /// (<see cref="Adopt"/>, <see cref="WholeRow"/>) – somebody else's value there was replaced or deleted without asking by the next redo.
    /// </para>
    /// </summary>
    private PendingOperation UpdateOf(RowChange change, IReadOnlyDictionary<int, object?> values)
    {
        var compared = change.HasFlushed ? values.Keys : values.Keys.Union(change.PendingColumns);
        var expected = change.IsNew ? [] : compared.ToDictionary(c => c, change.ExpectedOf);
        if (change.Key is RowKey.RowId || change.Deleted == ChangeStage.Pending)
        {
            foreach (var (column, value) in WholeRow(change))
            {
                expected[column] = value;
            }
        }

        return new PendingOperation(change, OperationKind.Update, change.Key, new Dictionary<int, object?>(values), expected);
    }

    /// <summary>
    /// What the row held as the user saw it, in every column that reads back comparably (<see cref="Comparable"/>); empty for a
    /// row inserted or already written in this transaction – it is locked since, nobody else can have changed it (and a trigger's
    /// value not read back yet would look like someone else's change).
    /// </summary>
    private Dictionary<int, object?> WholeRow(RowChange change) => change.IsNew || change.HasFlushed
        ? new Dictionary<int, object?>()
        : Enumerable.Range(0, Table.Columns.Count)
            .Select(column => (column, expected: change.ExpectedOf(column)))
            .Where(c => Comparable(Table.Columns[c.column]) && OracleTypeMapper.IsEditableValue(c.expected))
            .ToDictionary(c => c.column, c => c.expected);

    /// <summary>
    /// A column the lock reads back as the grid loaded it: the grid's own types. LOBs (preview and length in the grid) and the
    /// types shown as text are left out (R11 A2).
    /// </summary>
    internal static bool Comparable(ColumnInfo column) => OracleTypeMapper.IsEditableType(column);

    /// <summary>
    /// Only the filled values are inserted, and the NULLs a restored row writes (R11 A5); the other NULLs are covered too
    /// (defaults apply to them).
    /// </summary>
    private static PendingOperation InsertOf(RowChange change) =>
        new(change, OperationKind.Insert, RowKey.None.Instance,
            change.PendingValues.Where(v => v.Value is not null || change.WritesNull(v.Key)).ToDictionary(v => v.Key, v => v.Value),
            new Dictionary<int, object?>())
        {
            Covers = new Dictionary<int, object?>(change.PendingValues),
        };

    /// <summary>
    /// The pending operations of the rows of a write taken back (redo, WP-30) – in the order of <see cref="PendingOperations()"/>,
    /// without other pending rows of the tab.
    /// </summary>
    public IReadOnlyList<PendingOperation> PendingOperations(FlushBatch batch)
    {
        // The write's own values, not all that is pending: a later write taken back with it may have pending values in the
        // same rows – they wait for their own redo (R4a).
        var operations = new List<PendingOperation>();
        foreach (var (change, _, _, _) in batch.Items.Where(i => i.Kind == OperationKind.Delete))
        {
            operations.Add(DeleteOf(change));
        }

        foreach (var (change, _, _, values) in batch.Items.Where(i => i.Kind == OperationKind.Update))
        {
            operations.Add(UpdateOf(change, values));
        }

        foreach (var (change, _, _, _) in batch.Items.Where(i => i.Kind == OperationKind.Insert))
        {
            operations.Add(InsertOf(change));
        }

        return SelfReferenceOrder.Of(operations, _selfReferences);
    }

    /// <summary>
    /// The changes of a write taken back are pending as the undo left them (WP-30): nothing edited, discarded or added in
    /// the tab since (or taken back again with Ctrl+Z) – only then can the write be applied again as it was. Compared for
    /// the whole tab, not per write (R4a): two writes of one row taken back together leave both their values pending,
    /// which matched neither.
    /// </summary>
    public bool IsPendingAsUndone(FlushBatch batch) => _asUndone.All(p => p.Value.Same(State(p.Key))) && batch.Items.All(item => item.Kind switch
    {
        OperationKind.Delete => item.Change.Deleted == ChangeStage.Pending && _rows.IsTracked(item.Change),
        OperationKind.Insert => !item.Change.IsInserted && _rows.NewRows.Contains(item.Change),
        _ => _rows.IsTracked(item.Change),
    });

    /// <summary>
    /// After a successful flush: pending becomes flushed; inserted rows get the key Oracle gave them, rows whose primary key
    /// was changed go on with the new one.
    /// </summary>
    /// <param name="newKeys">Key of each inserted row and each row whose key changed (from <see cref="PendingOperation.Change"/>).</param>
    /// <param name="stored">
    /// The rows the write read back (inserted rows, changed keys; <see cref="FlushResult.Stored"/>): what the database holds now.
    /// The other rows take it from the next read (<see cref="Adopt"/>).
    /// </param>
    /// <returns>What changed, for <see cref="UndoFlush"/> after the transaction went back to the flush's savepoint.</returns>
    public FlushBatch MarkFlushed(
        IReadOnlyList<PendingOperation> operations, IReadOnlyDictionary<Guid, RowKey> newKeys, IReadOnlyDictionary<Guid, RowData>? stored = null)
    {
        var batch = new FlushBatch();
        var moved = new List<(RowKey, RowKey)>();
        _rows.BeginMoves();
        foreach (var operation in operations)
        {
            var change = operation.Change;
            var written = operation.Written;
            var oldKey = change.Key;
            batch.Items.Add((change, operation.Kind, change.Take(), new Dictionary<int, object?>(written ?? change.PendingValues)));
            change.MarkFlushed(written, newKeys.GetValueOrDefault(change.Id), AsStored);
            _rows.NoteMove(change, operation.Kind == OperationKind.Insert ? null : oldKey, operation.Kind == OperationKind.Delete ? null : change.Key);
            if (operation.Kind == OperationKind.Insert)
            {
                _rows.RemoveNew(change);
                _rows.Place(change);
            }

            else if (!Equals(oldKey, change.Key))
            {
                _rows.Rekey(change, oldKey);
                moved.Add((oldKey, change.Key));
            }
        }

        foreach (var operation in operations)
        {
            if (stored?.GetValueOrDefault(operation.Change.Id) is { } row)
            {
                operation.Change.Store(row.Values);
            }
        }

        NoteWritten(operations.Select(o => (o.Change.Key, (IEnumerable<int>)o.Values.Keys)), moved);
        ForgetEdits();
        RefreshAsUndone(); // a redo: the next write taken back is pending as this one left it
        return batch;
    }

    /// <summary>
    /// Rows read in the workspace's transaction (the grid's reload after a write): a written row takes what the database holds
    /// as its values and as the reference for the next write (review 3.75.0 write path, A1) – an inserted row showed NULL where
    /// a default, an identity or a trigger had filled it, and an edit back to NULL was taken for "unchanged". Only rows with
    /// written changes: their rows are locked by this transaction, so nobody else changed them since. A row only edited keeps
    /// comparing with the values it was edited on, and shows the others as read (<see cref="RowChange.SeeAgain"/>) – not by ROWID, where
    /// another row may have taken it over and the whole row of before is the check (R11 A2), nor marked for deletion.
    /// </summary>
    public void Adopt(IEnumerable<RowData> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            if (_rows.Find(row.Key) is { HasFlushed: true, Deleted: null or ChangeStage.Pending } change)
            {
                change.Store(row.Values);
            }
            else if (_rows.Find(row.Key) is { IsNew: false, Deleted: null, Key: RowKey.PrimaryKey } edited)
            {
                edited.SeeAgain(row.Values);
            }
        }
    }

    /// <summary>
    /// Rows read again, for changes <see cref="Adopt"/> did not reach (not tracked at the time, their block not loaded): only edited ones
    /// show and compare with them (<see cref="RowChange.SeeAgain"/>).
    /// </summary>
    /// <param name="rows">Read after <see cref="WrittenAt"/>: right after an undo the grid still holds rows of the write taken back.</param>
    public void SeeAgain(IEnumerable<RowData> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            if (_rows.Find(row.Key) is { IsNew: false, HasFlushed: false, Deleted: null, Key: RowKey.PrimaryKey } edited)
            {
                edited.SeeAgain(row.Values);
            }
        }
    }

    /// <summary>The last moment (<see cref="Now"/>) a write, its undo or the end of the transaction changed what the tab's rows hold.</summary>
    public long WrittenAt { get; private set; } = -1;

    /// <summary>When a LOB cell was written last, and whether the tracker could know what it holds since.</summary>
    private readonly Dictionary<(RowKey Row, int Column), (long At, bool Known)> _lobsWritten = [];

    /// <param name="written">The rows under the key they have now, and the columns written or taken back.</param>
    /// <param name="moved">Rows whose key that changed: what is known of their LOBs goes along, all at once – two may swap their keys.</param>
    /// <param name="known">False if nobody can say what the cells hold now (<see cref="ForgetFlushed"/>).</param>
    private void NoteWritten(IEnumerable<(RowKey Row, IEnumerable<int> Columns)> written, IEnumerable<(RowKey From, RowKey To)>? moved = null, bool known = true)
    {
        WrittenAt = RowIndex.Next();
        var lobs = Enumerable.Range(0, Table.Columns.Count).Where(c => OracleTypeMapper.IsLob(Table.Columns[c])).ToList();
        if (lobs.Count == 0)
        {
            return;
        }

        var along = new List<((RowKey, int), (long, bool))>();
        foreach (var (from, to) in moved?.Where(m => !Equals(m.From, m.To)).ToList() ?? [])
        {
            along.AddRange(lobs.Where(c => _lobsWritten.ContainsKey((from, c))).Select(c => ((to, c), _lobsWritten[(from, c)])));
            lobs.ForEach(c => _lobsWritten.Remove((from, c)));
        }

        along.ForEach(a => _lobsWritten[a.Item1] = a.Item2);
        foreach (var (row, columns) in written)
        {
            foreach (var column in columns.Intersect(lobs))
            {
                _lobsWritten[(row, column)] = (WrittenAt, known);
            }
        }
    }

    /// <summary>
    /// What an editor open since <paramref name="moment"/> compares the LOB with, if this very cell was written meanwhile or its write was
    /// taken back: the whole value the tracker knows. False if it knows none (committed, rolled back) – never the grid's preview, behind
    /// which a change of the user, or somebody else's, would go unnoticed (code review R26, 1).
    /// </summary>
    /// <param name="reference">What the editor read before, and what counts now.</param>
    public bool TryFollowLob(RowKey key, int column, long moment, ref object? reference)
    {
        if (!_lobsWritten.TryGetValue((key, column), out var written) || written.At <= moment)
        {
            return true;
        }

        if (!written.Known || _rows.Find(key) is not { } change || change.ExpectedOf(column) is LobValue)
        {
            return false;
        }

        reference = change.ExpectedOf(column);
        return true;
    }

    /// <summary>A value as the database stores it in <paramref name="column"/> (CHAR padded, DATE without fractions).</summary>
    private object? AsStored(int column, object? value) => value is null ? null : WrittenKey.AsStored(Table.Columns[column], value);

    /// <summary>Whether <paramref name="value"/> is what the database holds already: typed "AB" in a CHAR(3) holding "AB␣" is.</summary>
    private bool EqualsExpected(RowChange change, int column, object? value) =>
        OracleTypeMapper.ValuesEqual(AsStored(column, value), change.HeldBy(column));

    /// <summary>The flush was rolled back (to its savepoint): its changes are pending again.</summary>
    public void UndoFlush(FlushBatch batch)
    {
        var moved = new List<(RowKey, RowKey)>();
        _rows.BeginMoves();
        // Back to front, each new row before the ones already back: they stand in the order they were added, also over several writes taken
        // back – turned around, a row was written before the one it points to (deep review 3.84.0 write path, A8).
        foreach (var (change, kind, before, values) in Enumerable.Reverse(batch.Items))
        {
            var writtenKey = change.Key;
            if (kind == OperationKind.Insert)
            {
                _rows.Vacate(change.Key, change);
            }

            change.Restore(before, values, kind);
            _rows.NoteMove(change, kind == OperationKind.Delete ? null : writtenKey, kind == OperationKind.Insert ? null : change.Key);
            if (kind == OperationKind.Insert)
            {
                _rows.InsertNew(0, change);
            }
            else if (!Equals(writtenKey, change.Key))
            {
                _rows.Rekey(change, writtenKey); // the changed primary key is pending again: the row has its old key back
                moved.Add((writtenKey, change.Key));
            }
            else
            {
                _rows.Keep(change);
            }
        }

        NoteWritten(batch.Items.Select(i => (i.Change.Key, (IEnumerable<int>)i.Values.Keys)), moved);
        ForgetEdits();
        foreach (var (change, _, _, _) in batch.Items)
        {
            _asUndone[change] = State(change);
        }

        RefreshAsUndone(); // a row also in a later write taken back just before
    }

    /// <summary>Drops pending changes; flushed ones stay (they are in the transaction).</summary>
    public void DiscardPending()
    {
        Gate.ThrowIfHeld();
        var before = Changes.Where(c => c.HasPending).Select(State).ToList();
        _rows.RemoveNew(r => !r.IsInserted);
        foreach (var change in _rows.Keyed.ToList())
        {
            change.DiscardPending();
            _rows.Release(change);
        }

        Remember(before);
    }

    /// <summary>
    /// Edits made as one, all or none: if <paramref name="edits"/> reports a problem (or throws), the rows go back to how they
    /// were and the edit history keeps no trace of them – discarding afterwards left a step that brought the half-made edits
    /// back with Ctrl+Z (review of WP-99 M3). Kept, each edit stays its own step.
    /// </summary>
    /// <returns>The problems <paramref name="edits"/> reported; empty if the edits were kept.</returns>
    public IReadOnlyList<string> AllOrNone(Func<ChangeTracker, IReadOnlyList<string>> edits)
    {
        Gate.ThrowIfHeld();
        ArgumentNullException.ThrowIfNull(edits);
        var before = Changes.Select(State).ToList();
        var history = _edits.Save();
        var kept = false;
        try
        {
            var problems = edits(this);
            kept = problems.Count == 0;
            return problems;
        }
        finally
        {
            if (!kept)
            {
                foreach (var added in Changes.Except(before.Select(s => s.Change)).ToList())
                {
                    Apply(RowState.Untouched(added));
                }

                foreach (var state in before.OrderBy(s => s.NewRowIndex))
                {
                    Apply(state);
                }

                _edits.Reset(history);
            }
        }
    }

    /// <summary>After commit or rollback: nothing is pending or flushed any more.</summary>
    /// <param name="rolledBack">The rows have the keys again they were loaded with (A4).</param>
    public void Clear(bool rolledBack = false)
    {
        // Committed, a cell holds what its write noted already.
        NoteWritten(
            rolledBack ? [.. _rows.Loaded.Where(c => !c.IsNew).Select(c => (c.LoadedKey, c.FlushedColumns))] : [],
            rolledBack ? _rows.Loaded.Where(c => !c.IsNew).Select(c => (c.Key, c.LoadedKey)) : null);
        if (rolledBack)
        {
            _rows.BeginMoves();
            foreach (var change in _rows.Loaded.ToList())
            {
                _rows.NoteMove(change, change.Deleted == ChangeStage.Flushed ? null : change.Key, change.IsNew ? null : change.LoadedKey);
                if (!change.IsNew)
                {
                    change.Key = change.LoadedKey;
                }
            }
        }

        _rows.Clear();
        ForgetEdits();
        _asUndone.Clear();
    }

    /// <summary>
    /// The transaction ended outside of the grid (WP-94: dynamic SQL in a PL/SQL block): whether its writes were committed
    /// or rolled back is not known, so they are no longer tracked – a reload shows what the database holds. Pending edits of
    /// rows that were only updated stay; their write compares with the values as loaded, so a row the ended transaction
    /// changed is a conflict, not overwritten unseen. Pending edits of a row that was inserted, deleted or given another
    /// primary key are dropped with it.
    /// </summary>
    /// <returns>Rows whose pending edits were dropped.</returns>
    public int ForgetFlushed()
    {
        var all = _rows.Loaded.ToList();
        NoteWritten([.. all.Select(c => (c.Key, c.FlushedColumns))], known: false);
        // A written change of the primary key goes as well (review WP-94, second pass B): which key the row has now is not
        // known, and its pending edits would hang on a key the reloaded row may not have.
        var kept = all.Where(c => c.HasPending && !c.IsInserted && c.Deleted != ChangeStage.Flushed && Equals(c.Key, c.LoadedKey)).ToList();
        var dropped = all.Count(c => c.HasPending) - kept.Count;
        foreach (var change in kept)
        {
            change.ForgetFlushed();
        }

        dropped += _rows.Reset(kept);
        _rows.RemoveNew(r => r.IsUnwanted);

        ForgetEdits();
        _asUndone.Clear();
        return dropped;
    }

    /// <summary>Takes back the last pending edit (Ctrl+Z in the grid).</summary>
    /// <returns>The rows it touched; empty if there was nothing to take back.</returns>
    public IReadOnlyList<RowChange> UndoEdit()
    {
        Gate.ThrowIfHeld();
        return Restore(_edits.Undo());
    }

    /// <summary>Applies the last edit taken back again (Ctrl+Y in the grid).</summary>
    /// <returns>The rows it touched; empty if there was nothing to apply again.</returns>
    public IReadOnlyList<RowChange> RedoEdit()
    {
        Gate.ThrowIfHeld();
        return Restore(_edits.Redo());
    }

    private IReadOnlyList<RowChange> Restore(IReadOnlyList<RowState> states)
    {
        // Several rows (discard of the whole tab): new rows go back to their places in order.
        foreach (var state in states.OrderBy(s => s.NewRowIndex))
        {
            Apply(state);
        }

        return states.Select(s => s.Change).ToList();
    }

    private void Apply(RowState state)
    {
        var change = state.Change;
        change.RestorePending(state.Pending, state.Deleted, state.EditedOn);
        if (change.IsNew && !change.IsInserted)
        {
            _rows.RemoveNew(change);
            if (state.NewRowIndex >= 0)
            {
                _rows.InsertNew(state.NewRowIndex, change);
            }
        }
        else
        {
            _rows.Keep(change);
        }
    }

    private RowState State(RowChange change) =>
        new(change, new Dictionary<int, object?>(change.PendingValues), change.Deleted, _rows.NewRowIndex(change)) { EditedOn = change.EditedOn() };

    /// <summary>One edit done: its step goes on the history (if it changed anything) and ends redo.</summary>
    private void Remember(IReadOnlyList<RowState> before) => _edits.Remember(before, State);

    /// <summary>A write, its undo, commit or rollback: the pending state the history describes is gone.</summary>
    private void ForgetEdits() => _edits.Clear();

    /// <summary>
    /// Only the rows of <paramref name="undone"/> – the writes of the tab still taken back – wait as undone (R11 A12): a row
    /// redone since and edited again no longer blocks the redo of another write.
    /// </summary>
    public void KeepAsUndone(IEnumerable<FlushBatch> undone)
    {
        var rows = undone.SelectMany(b => b.Items).Select(i => i.Change).ToHashSet();
        foreach (var change in _asUndone.Keys.Where(c => !rows.Contains(c)).ToList())
        {
            _asUndone.Remove(change);
        }

        _rows.RemoveNew(r => r.IsUnwanted && !_asUndone.ContainsKey(r)); // no redo brings it back any more
    }

    private void RefreshAsUndone()
    {
        foreach (var change in _asUndone.Keys.ToList())
        {
            _asUndone[change] = State(change);
        }
    }
}
