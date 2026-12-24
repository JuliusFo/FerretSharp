using FerretSharp.Core.Relations;
using FerretSharp.Core.Schema;

namespace FerretSharp.Core.Data;

/// <summary>
/// The pending operations of a table that references itself, in an order its foreign key takes (review 3.83.0 copy-export-restore,
/// A19): a row is inserted before the rows that point to it, and deleted after them. Rows set back to a start point come in the
/// order of their keys; an update to a manager not inserted yet ended the whole write with ORA-02291.
/// </summary>
internal static class SelfReferenceOrder
{
    /// <summary>
    /// <paramref name="operations"/> as they are, except that each waits for the ones its foreign keys need first. Rows that
    /// need each other in a circle stay in the given order: Oracle has the last word on them.
    /// </summary>
    /// <param name="references">The table's foreign keys to itself: the referencing and the referenced columns, by index.</param>
    public static IReadOnlyList<PendingOperation> Of(
        IReadOnlyList<PendingOperation> operations, IReadOnlyList<(IReadOnlyList<int> From, IReadOnlyList<int> To)> references)
    {
        if (references.Count == 0 || operations.Count < 2)
        {
            return operations;
        }

        var followers = new List<int>[operations.Count];
        var waiting = new int[operations.Count];
        void First(int first, int then)
        {
            if (first != then)
            {
                (followers[first] ??= []).Add(then);
                waiting[then]++;
            }
        }

        foreach (var (from, to) in references)
        {
            // The rows that come, by the key others point to; the rows that go, by the same.
            var coming = new Dictionary<string, int>(StringComparer.Ordinal);
            var going = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < operations.Count; i++)
            {
                var operation = operations[i];
                if (operation.Kind != OperationKind.Delete && Key(operation, to, after: true) is { } added && Key(operation, to, after: false) != added)
                {
                    coming[added] = i;
                }

                if (operation.Kind != OperationKind.Insert && Key(operation, to, after: false) is { } gone && Key(operation, to, after: true) != gone)
                {
                    going[gone] = i;
                }
            }

            for (var i = 0; i < operations.Count; i++)
            {
                var operation = operations[i];
                if (operation.Kind != OperationKind.Delete && Key(operation, from, after: true) is { } parent && coming.TryGetValue(parent, out var insert))
                {
                    First(insert, i);
                }

                if (operation.Kind != OperationKind.Insert && Key(operation, from, after: false) is { } former && going.TryGetValue(former, out var delete)
                    && Key(operation, from, after: true) != former)
                {
                    First(i, delete);
                }
            }
        }

        // Always the first in the given order that waits for nothing: what needs no other order keeps its own.
        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < operations.Count; i++)
        {
            if (waiting[i] == 0)
            {
                ready.Enqueue(i, i);
            }
        }

        var ordered = new List<PendingOperation>(operations.Count);
        var placed = new bool[operations.Count];
        while (ready.TryDequeue(out var next, out _))
        {
            ordered.Add(operations[next]);
            placed[next] = true;
            foreach (var follower in followers[next] ?? [])
            {
                if (--waiting[follower] == 0)
                {
                    ready.Enqueue(follower, follower);
                }
            }
        }

        ordered.AddRange(operations.Where((_, i) => !placed[i]));
        return ordered;
    }

    /// <summary>The values of <paramref name="columns"/> after or before the operation; null with a NULL among them (it references nothing) or without a row.</summary>
    private static string? Key(PendingOperation operation, IReadOnlyList<int> columns, bool after)
    {
        if (after ? operation.Kind == OperationKind.Delete : operation.Kind == OperationKind.Insert)
        {
            return null;
        }

        var values = columns.Select(c => after && operation.Values.TryGetValue(c, out var written) ? written : operation.Change.ExpectedOf(c)).ToList();
        return values.Any(v => v is null) ? null : RowTraversal.KeyText([.. values.Select(v => v!)], trim: true);
    }
}
