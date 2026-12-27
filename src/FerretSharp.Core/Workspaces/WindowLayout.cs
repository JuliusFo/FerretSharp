using FerretSharp.Core.IO;

namespace FerretSharp.Core.Workspaces;

/// <summary>A window's normal bounds as Windows counts them, in physical pixels, and the scale of its monitor (96 = 100 %).</summary>
public sealed record PixelBounds(int Left, int Top, int Width, int Height, int Dpi)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUsable => Width is >= 100 and <= 100_000 && Height is >= 100 and <= 100_000 && Dpi is >= 48 and <= 960
        && Left is >= -100_000 and <= 100_000 && Top is >= -100_000 and <= 100_000;
}

/// <summary>Where a window was: its normal bounds in device-independent pixels, and whether it was maximized.</summary>
/// <param name="Pixels">
/// The same in physical pixels, for monitors with different scales (deep review 3.84.0 app-host, AH3). Added without a new version: an
/// older FerretSharp ignores it.
/// </param>
public sealed record WindowPlace(double Left, double Top, double Width, double Height, bool Maximized = false, PixelBounds? Pixels = null)
{
    /// <summary>Larger than any desktop of monitors (hand edit, review WP-112): such a place is not used.</summary>
    public const double Limit = 100_000;

    /// <summary>A size no window can have (hand edit): such a place is not used.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUsable =>
        Width is >= 100 and <= Limit && Height is >= 100 and <= Limit && Math.Abs(Left) <= Limit && Math.Abs(Top) <= Limit;
}

/// <summary>A window other than the main one: its place and the connections it showed last.</summary>
public sealed record WindowSlot(Guid Id, WindowPlace? Place, IReadOnlyList<Guid> Connections);

/// <summary>
/// Where the windows were and which connections the other windows showed (WP-112, decision of the user 2026-12-10):
/// FerretSharp starts with the main window only, at its last place; connecting a connection that was last in another
/// window opens that window again at its place. A connection counts as in a window until it is open in another one – a
/// disconnected one keeps its window. A broken or missing file means "nothing remembered"; one of a newer FerretSharp is
/// kept as it is, changes stay in memory (like <c>work-clones.json</c>).
/// </summary>
public sealed class WindowLayout(string filePath)
{
    public const int CurrentVersion = 1;

    private readonly FileGate _gate = new();
    private Document _document = new(CurrentVersion, null, []);
    private readonly StateFile<Document> _file = new(filePath, CurrentVersion);

    /// <summary>Where the main window was last; null if not remembered.</summary>
    public WindowPlace? Main => _document.Main is { IsUsable: true } place ? place : null;

    /// <summary>The other windows remembered, each with at least one connection.</summary>
    public IReadOnlyList<WindowSlot> Windows => _document.Windows;

    /// <summary>
    /// Where the last tab's window of its own was when it closed (WP-115, decision of the user 2026-12-10): the next one opens
    /// there. One place for all of them; the tabs themselves come back in their bars after a restart.
    /// </summary>
    public WindowPlace? Satellite => _document.Satellite is { IsUsable: true } place ? place : null;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.ReadAsync(async () =>
        {
            await ReadAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var document = await _file.ReadAsync(cancellationToken);
        if (_file.IsUnread)
        {
            return; // still held: what changed meanwhile stays in memory
        }
        // Hand edits: a window without an id or connections is dropped, a connection in two windows counts in the first.
        var seen = new HashSet<Guid>();
        List<WindowSlot> windows =
        [
            .. (document?.Windows ?? []).OfType<WindowSlot>()
                .Where(w => w.Id != Guid.Empty)
                .DistinctBy(w => w.Id)
                .Select(w => w with
                {
                    Place = w.Place is { IsUsable: true } ? w.Place : null,
                    Connections = [.. (w.Connections ?? []).Where(c => c != Guid.Empty && seen.Add(c))],
                })
                .Where(w => w.Connections.Count > 0),
        ];
        _document = new Document(CurrentVersion, document?.Main, windows, document?.Satellite);
    }

    /// <summary>The other window <paramref name="connectionId"/> was in last; null if it was in the main window or none.</summary>
    public WindowSlot? WindowOf(Guid connectionId) => _document.Windows.FirstOrDefault(w => w.Connections.Contains(connectionId));

    /// <summary>
    /// Remembers the windows as they are now: the main window's place, the other open windows with their places and
    /// connections. A connection open in the main window or another window leaves the window it was in before; one no
    /// longer open stays where it was, also in a window that is closed now. A window left without connections is forgotten.
    /// </summary>
    /// <param name="inMain">The connections open in the main window.</param>
    /// <param name="known">
    /// The connections that exist: a deleted one is forgotten, and a window left without connections with it (review
    /// WP-112); null keeps all (the connections could not be read).
    /// </param>
    /// <returns>False if the file could not be written: the layout counts all the same, until quitting.</returns>
    public async Task<bool> SaveAsync(WindowPlace? main, IReadOnlyList<WindowSlot> open, IReadOnlyCollection<Guid> inMain,
        IReadOnlySet<Guid>? known, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(inMain);
        return await _gate.SaveAsync(async () =>
        {
            await ReadIfUnreadAsync(cancellationToken);
            _document = Merged(_document, main, open, inMain, known);
            return await _file.WriteAsync(_document, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Remembers where a tab's window of its own was when it closed (WP-115); false if the file could not be written.</summary>
    public async Task<bool> SaveSatelliteAsync(WindowPlace place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(place);
        return await _gate.SaveAsync(async () =>
        {
            await ReadIfUnreadAsync(cancellationToken);
            _document = _document with { Satellite = place };
            return await _file.WriteAsync(_document, cancellationToken);
        }, cancellationToken);
    }

    private async Task ReadIfUnreadAsync(CancellationToken cancellationToken)
    {
        if (_file.IsUnread)
        {
            await ReadAsync(cancellationToken);
        }
    }

    private static Document Merged(Document before, WindowPlace? main, IReadOnlyList<WindowSlot> open, IReadOnlyCollection<Guid> inMain, IReadOnlySet<Guid>? known)
    {
        var openNow = inMain.Concat(open.SelectMany(w => w.Connections)).ToHashSet();
        var openIds = open.Select(w => w.Id).ToHashSet();
        List<WindowSlot> windows =
        [
            // An open window keeps the connections it had that are open nowhere (disconnected there), after its own.
            .. open.Select(w => w with
            {
                Connections =
                [
                    .. w.Connections.Distinct(),
                    .. (before.Windows.FirstOrDefault(b => b.Id == w.Id)?.Connections ?? []).Where(c => !openNow.Contains(c)),
                ],
            }),
            .. before.Windows.Where(b => !openIds.Contains(b.Id))
                .Select(b => b with { Connections = [.. b.Connections.Where(c => !openNow.Contains(c))] }),
        ];
        if (known is not null)
        {
            windows = [.. windows.Select(w => w with { Connections = [.. w.Connections.Where(known.Contains)] })];
        }

        return new Document(CurrentVersion, main ?? before.Main, [.. windows.Where(w => w.Connections.Count > 0)], before.Satellite);
    }

    /// <param name="Satellite">Added in WP-115 without a new version: an older FerretSharp ignores it.</param>
    private sealed record Document(int Version, WindowPlace? Main, IReadOnlyList<WindowSlot> Windows, WindowPlace? Satellite = null);
}
