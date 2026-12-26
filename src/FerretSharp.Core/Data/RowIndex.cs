using System.Runtime.InteropServices;

namespace FerretSharp.Core.Data;

/// <summary>
/// Where the changes of a <see cref="ChangeTracker"/> are found (review 3.76.0 structure, A12): loaded rows by their key, new
/// rows in the order they were added. The values, operations, history and restore stay in the tracker.
/// <para>
/// The key of a row can change inside the tracker (an INSERT, a written change of the primary key): a key is taken only through
/// <see cref="Place"/>, <see cref="Rekey"/> and <see cref="Keep"/>, and given up only through <see cref="Vacate"/> and
/// <see cref="Release"/>. A written change whose key another written row takes over (a deleted row's key, inserted again or
/// changed to) is kept aside and stays counted; it comes back under its key when that write is taken back (review of
/// `small-pk-edit`, 5) – and a change kept aside never takes the key back by itself (review 3.76.0 structure, B1).
/// </para>
/// Every change is in <see cref="All"/> exactly once.
/// </summary>
internal sealed class RowIndex
{
    private readonly Dictionary<RowKey, RowChange> _byKey = [];
    private readonly List<RowChange> _newRows = [];

    /// <summary>Written changes whose key another written row took.</summary>
    private readonly List<RowChange> _displaced = [];

    /// <summary>Keys rows moved away from by a written change of their primary key, with the change that moved (<see cref="KeyNow"/>).</summary>
    private readonly Dictionary<RowKey, RowChange> _movedFrom = [];

    /// <summary>
    /// Where rows went with each write, undo and rollback, oldest first; no key: the row was not there (deleted, not inserted yet). What
    /// one of them moved has one moment – two rows that swap their keys do so at once.
    /// </summary>
    private readonly List<(long Moment, Guid Change, RowKey? From, RowKey? To)> _moves = [];

    /// <summary>Moves kept: past them, what was shown before is no longer followed (<see cref="KeysSince"/> says "not there").</summary>
    internal const int MaxMoves = 10_000;

    private long _forgottenUpTo = -1;

    private static long _now;

    /// <summary>A moment for <see cref="KeysSince"/>; for all tables, so that one tab's never means another's.</summary>
    public static long Now => Interlocked.Read(ref _now);

    /// <summary>A new moment, after every one handed out before.</summary>
    public static long Next() => Interlocked.Increment(ref _now);

    /// <summary>Every change: loaded rows by key, those kept aside, new rows not inserted yet.</summary>
    public IEnumerable<RowChange> All => _byKey.Values.Concat(_displaced).Concat(_newRows.Where(r => !r.IsInserted));

    /// <summary>The changes tracked under their key (not those kept aside, not new rows).</summary>
    public IEnumerable<RowChange> Keyed => _byKey.Values;

    /// <summary>The changes of loaded rows, also those kept aside.</summary>
    public IEnumerable<RowChange> Loaded => _byKey.Values.Concat(_displaced);

    /// <summary>New rows in the order they were added.</summary>
    public IReadOnlyList<RowChange> NewRows => _newRows;

    public bool HasAny => _byKey.Count > 0 || _newRows.Count > 0;

    public RowChange? Find(RowKey key) => _byKey.GetValueOrDefault(key);

    /// <summary>Whether <paramref name="change"/> is the one tracked under its key.</summary>
    public bool IsTracked(RowChange change) => _byKey.TryGetValue(change.Key, out var tracked) && ReferenceEquals(tracked, change);

    /// <summary>
    /// The key a row has now that had <paramref name="key"/> when it was shown: its changed primary key was written (or taken
    /// back); <paramref name="key"/> itself if no tracked row moved away from it. Kept past commit and rollback.
    /// </summary>
    public RowKey KeyNow(RowKey key) =>
        !_byKey.ContainsKey(key) && _movedFrom.TryGetValue(key, out var change) ? change.Key : key;

    /// <summary>
    /// For the keys rows had at <paramref name="moment"/>: the key such a row has now; null if it was deleted since, or the moment lies
    /// before what is remembered (<see cref="MaxMoves"/>). Made once for many rows – looking through the moves for each took seconds after
    /// thousands of them (second code review R24, N1).
    /// </summary>
    public Func<RowKey, RowKey?> KeysSince(long moment)
    {
        if (moment < _forgottenUpTo)
        {
            return _ => null;
        }

        var from = new Dictionary<RowKey, List<int>>();
        var back = new Dictionary<Guid, List<int>>(); // a row that was not there came again
        for (var i = _moves.Count - 1; i >= 0 && _moves[i].Moment > moment; i--)
        {
            var move = _moves[i];
            var places = move.From is { } key
                ? CollectionsMarshal.GetValueRefOrAddDefault(from, key, out _) ??= []
                : CollectionsMarshal.GetValueRefOrAddDefault(back, move.Change, out _) ??= [];
            places.Insert(0, i);
        }

        return from.Count == 0 ? key => key : Now;

        RowKey? Now(RowKey key)
        {
            RowKey? now = key;
            Guid gone = default;
            var (last, at) = (-1, moment);
            while ((now is null ? back.GetValueOrDefault(gone) : from.GetValueOrDefault(now))
                is { } places && places.FirstOrDefault(i => i > last && _moves[i].Moment > at, -1) is >= 0 and var next)
            {
                (last, at) = (next, _moves[next].Moment); // once per write: its moves happen together
                (now, gone) = (_moves[next].To, _moves[next].Change);
            }

            return now;
        }
    }

    /// <summary>A write, its undo or a rollback begins: what <see cref="NoteMove"/> takes until the next one happened together.</summary>
    public void BeginMoves()
    {
        if (_moves.Count > MaxMoves)
        {
            _forgottenUpTo = _moves[^1].Moment;
            _moves.Clear();
        }

        _moment = Interlocked.Increment(ref _now);
    }

    private long _moment;

    /// <summary>The row of <paramref name="change"/> went from one key to another; null where it is not in the table.</summary>
    public void NoteMove(RowChange change, RowKey? from, RowKey? to)
    {
        if (!Equals(from, to))
        {
            _moves.Add((_moment, change.Id, from, to));
        }
    }

    public int NewRowIndex(RowChange change) => _newRows.IndexOf(change);

    public void AddNew(RowChange change) => _newRows.Add(change);

    public void InsertNew(int index, RowChange change) => _newRows.Insert(Math.Min(index, _newRows.Count), change);

    public void RemoveNew(RowChange change) => _newRows.Remove(change);

    public void RemoveNew(Predicate<RowChange> match) => _newRows.RemoveAll(match);

    /// <summary>The row's primary key changed (written, or taken back): it is tracked under the key it has now.</summary>
    public void Rekey(RowChange change, RowKey previous)
    {
        Vacate(previous, change);
        _movedFrom[previous] = change;
        _movedFrom.Remove(change.Key); // a row has this key now: nothing moved away from it any more
        if (change.HasPending || change.HasFlushed)
        {
            Place(change);
        }
    }

    /// <summary>Tracks a written change under its key; a written change of another row there is kept aside.</summary>
    public void Place(RowChange change)
    {
        if (_byKey.TryGetValue(change.Key, out var other) && !ReferenceEquals(other, change) && other.HasFlushed)
        {
            _displaced.Add(other);
        }

        _byKey[change.Key] = change;
        _movedFrom.Remove(change.Key); // a row has this key now – also a new row (review of `small-pk-edit`, 11)
    }

    /// <summary><paramref name="change"/> leaves <paramref name="key"/>: a change kept aside under that key comes back.</summary>
    public void Vacate(RowKey key, RowChange change)
    {
        if (!_byKey.TryGetValue(key, out var tracked) || !ReferenceEquals(tracked, change))
        {
            return;
        }

        _byKey.Remove(key);
        if (_displaced.FindLast(d => Equals(d.Key, key)) is { } back)
        {
            _displaced.Remove(back);
            _byKey[key] = back;
        }
    }

    /// <summary>A loaded row's change after an edit or a write taken back: tracked while it has something, else let go.</summary>
    public void Keep(RowChange change)
    {
        if (_displaced.Contains(change))
        {
            // A written change kept aside: the key belongs to the row that took it over (review 3.76.0 structure, B1).
            return;
        }

        if (change.HasPending || change.HasFlushed)
        {
            _byKey[change.Key] = change;
        }
        else
        {
            _byKey.Remove(change.Key);
        }
    }

    /// <summary>A loaded row's change after its pending edits went: let go if nothing is left.</summary>
    public void Release(RowChange change)
    {
        if (!change.HasPending && !change.HasFlushed)
        {
            _byKey.Remove(change.Key);
        }
    }

    /// <summary>After commit or rollback: nothing is tracked any more; where rows moved stays known (<see cref="KeyNow"/>).</summary>
    public void Clear()
    {
        _byKey.Clear();
        _displaced.Clear();
        _newRows.Clear();
    }

    /// <summary>
    /// The transaction ended outside of the grid: only <paramref name="kept"/> (edits of loaded rows) stay tracked, new rows not
    /// inserted yet too.
    /// </summary>
    /// <returns>How many of <paramref name="kept"/> found their key taken by another row and went.</returns>
    public int Reset(IEnumerable<RowChange> kept)
    {
        _byKey.Clear();
        _displaced.Clear();
        _newRows.RemoveAll(r => r.IsInserted);
        var lost = 0;
        foreach (var change in kept)
        {
            if (!_byKey.TryAdd(change.Key, change))
            {
                lost++; // a written change kept aside under a key another row has now
            }
        }

        return lost;
    }
}
