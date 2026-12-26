using FerretSharp.Core.IO;

namespace FerretSharp.Core.Connections;

/// <summary>When each connection was last used; kept separate from connections.json so connecting never rewrites profiles.</summary>
public sealed class RecentConnections(string filePath, TimeProvider? timeProvider = null)
{
    public const int MaxEntries = 100;

    public const int CurrentVersion = 1;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<Guid, DateTimeOffset> _lastUsed = [];

    private readonly StateFile<Document> _file = new(filePath, CurrentVersion);

    public IReadOnlyDictionary<Guid, DateTimeOffset> LastUsed => _lastUsed;

    /// <summary>Most recently used first, limited to ids that still exist.</summary>
    public IReadOnlyList<ConnectionProfile> MostRecent(IEnumerable<ConnectionProfile> profiles, int count) =>
        profiles
            .Where(p => _lastUsed.ContainsKey(p.Id))
            .OrderByDescending(p => _lastUsed[p.Id])
            .Take(count)
            .ToList();

    /// <summary>
    /// A broken or missing file just means "no history"; one of a newer FerretSharp too, but it is not overwritten (R5b: the
    /// version was not checked).
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _lastUsed = await ReadAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<Guid, DateTimeOffset>> ReadAsync(CancellationToken cancellationToken) =>
        // Entries missing, null or twice (edited by hand, review 3.31.0 A6): what is readable counts.
        ((await _file.ReadAsync(cancellationToken))?.Entries ?? []).OfType<Entry>()
            .GroupBy(e => e.Id)
            .ToDictionary(g => g.Key, g => g.Max(e => e.LastUsed));

    public async Task MarkUsedAsync(Guid profileId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_file.IsUnread)
            {
                _lastUsed = _lastUsed.Concat(await ReadAsync(cancellationToken)).GroupBy(e => e.Key, e => e.Value).ToDictionary(g => g.Key, g => g.Max());
            }

            var updated = new Dictionary<Guid, DateTimeOffset>(_lastUsed) { [profileId] = _time.GetUtcNow() };
            var entries = updated
                .OrderByDescending(kv => kv.Value)
                .Take(MaxEntries)
                .Select(kv => new Entry(kv.Key, kv.Value))
                .ToList();

            _lastUsed = entries.ToDictionary(e => e.Id, e => e.LastUsed);
            await _file.WriteAsync(new Document(CurrentVersion, entries), cancellationToken); // a convenience: not written, it counts until quitting
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record Entry(Guid Id, DateTimeOffset LastUsed);

    private sealed record Document(int Version, IReadOnlyList<Entry?>? Entries);
}
